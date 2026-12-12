# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```bash
npm run build          # Compile TypeScript to build/
npm run watch          # Watch mode compilation
npm run lint           # oxlint validation
npm run format         # oxfmt formatting (format:check in CI)
npm run test           # Unit tests (node:test, compiled from test/ to build/test/)
npm run test:e2e       # E2E tests (requires Windows + Appium setup)
npm run test:perf      # Perf benchmark (requires Windows + Appium server)
```

Tests are TypeScript compiled by `tsc` (`npm run build`); run a single compiled test file:

```bash
npm run build && node --enable-source-maps --experimental-test-module-mocks --test build/test/path/to/file.test.js
```

Unit tests use `node:test` + `node:assert/strict`; module mocks via `mock.module()` (needs the flag above), so the code
under test must be loaded with a dynamic `await import()` after the mocks are registered. Shared helpers: `test/helpers/`.

## Architecture

This is an **Appium driver** for Windows desktop UI automation, exposed via the standard Appium WebDriver API (Selenium-style). An MCP server for AI-agent use previously lived here (`lib/mcp/`) but has moved to its own repo, [wincore-mcp](https://github.com/verisoft-ai/wincore-mcp) — it talks to this driver purely over the WebDriver protocol against a running Appium server, so it has no dependency on this codebase's internals.

### Core driver flow

`lib/driver.ts` — `AppiumWincoreDriver` extends `BaseDriver`. On `createSession()`, it spawns **`WincoreServer.exe`** (`lib/server/client.ts`) — a persistent .NET process that remains open for the session lifetime. Its source lives in this repo at `csharp/WincoreServer/` (command handlers under `Commands/`); `native/win-x64/WincoreServer.exe` is just the build output, not a vendored/external binary. All UI Automation operations are sent to this process as newline-delimited JSON requests over stdin/stdout (`lib/server/protocol.ts`: `{id, method, params}` → `{id, result|error, duration_ms}`), resolved by request id. `WincoreServer.exe` handles far more than tree navigation — process lifecycle (`startProcess`/`stopProcess`/window move/resize), clipboard, screenshots, file ops, and PowerShell execution (`executePowerShellScript`) all dispatch through it too; there is no persistent PowerShell session on the Node side. The one channel that bypasses this process entirely is raw input synthesis: `lib/winapi/user32.ts` loads `user32.dll`/`kernel32.dll` directly via the `koffi` FFI library and calls `SendInput`/`SetCursorPos`/etc. straight from Node.

### Server plugins (tree providers)

`WincoreServer.exe` loads external .NET plugins at startup from directories on the
`WINCORE_SERVER_PLUGINS` environment variable (`;`-separated; typically set by an installed
Appium plugin before the server spawns). Each plugin folder has a
`plugin.json` manifest + assembly implementing `IServerPlugin` (`csharp/WincoreServerSdk/`,
the published plugin contract): it contributes JSON-RPC command handlers and one
`ITreeProvider` — a source of elements outside the real UIA tree, addressed by an element-id
prefix the provider declares. Element-scoped commands are routed centrally: each is registered
in `CommandDispatcher.AddElementRoutes` with a UIA handler (receives the resolved element) and
a provider handler (`ElementRoute`, `Server/ElementRoute.cs`); handlers never check ids
themselves. A null provider handler marks a command UIA-only (window operations, session
root). New `ITreeProvider` capabilities get a default body so older plugins keep loading:
"not supported", or null where the command can fall back to UIA (`ElementAtPoint`,
`GetFocusedElement`, asked via `ProviderRegistry.AskWindowOwner`, which also turns a
provider failure into that fallback). Find / XPath / page source route by window too
(`TryResolveWindow(hwnd)`) and stay bespoke in their handlers. Loader + registry live in `csharp/WincoreServer/Plugins/`.

The core server ships **no** built-in providers, and the driver must stay plugin-agnostic:
no code, comments, or docs here reference a specific plugin. Anything a plugin needs goes
through the `WincoreServerSdk` contract.

### Element finding

Appium locator strategies (XPath, accessibility id, class name, etc.) are converted into `ConditionDto` JSON objects (`lib/server/protocol.ts`, built via `lib/server/conditions.ts`) and sent to `WincoreServer.exe`, which reconstructs real `UIA3` `Condition` objects natively in .NET and runs `FindFirst`/`FindAll` against the live tree. The `-windows uiautomation` strategy (also the target of `css selector`, via `lib/css/`, and of `windows: cacheRequest` `treeFilter`) is parsed by `lib/uia-selector/parser.ts` (`parseUiaSelector`) straight into a `ConditionDto`: the selector syntax mimics System.Windows.Automation as written in PowerShell/C# (`[PropertyCondition]::new([AutomationElement]::NameProperty, 'OK')`, `[AndCondition]::new(...)`), but nothing is executed — it is tokenised with the regex builders in `lib/uia-selector/regex.ts`; property/enum names live in `lib/uia-selector/types.ts`. XPath is evaluated in the runtime that owns the tree via the `evaluateXPath` RPC: `WincoreServer.exe` materialises the UIA subtree (bridged apps: their reflected / AccessibleContext subtree) into an `XmlDocument` and runs the whole expression through XPath2.Net (XPath 2.0), returning element-table ids in document order. `lib/xpath/` is a ~50-line client shim — see `csharp/WincoreServer/Commands/XPathCommands.cs` + `XPathEvaluator.cs`. As a fallback for legacy controls with no UIA children (old ActiveX/hand-rolled Win32 grids), `lib/commands/native.ts` walks the raw `IAccessible` (MSAA) tree instead — dispatched over the same JSON protocol.

### Input simulation

Low-level mouse and keyboard events use native Windows API bindings in `lib/winapi/user32.ts` via the `koffi` FFI library. Higher-level action sequences (W3C Actions) are handled in `lib/commands/actions.ts` which translates WebDriver action chains into `user32` calls with optional easing/delay curves.

### Driver Commands

All driver commands live in `lib/commands/` and are mixed into the driver class via `lib/commands/index.ts`. Key files:

- `actions.ts` — mouse, keyboard, wheel via W3C ActionSequence
- `element.ts` — element finding and attribute retrieval
- `app.ts` — app launch/close/window management
- `extension.ts` — `executeScript()` platform-specific commands
- `native.ts` — MSAA fallback tree walk for legacy controls with no UIA children
- `server-session.ts` — session-level root element / server lifecycle
- `screen-recorder.ts` — FFmpeg-based recording

### Architecture model

`architecture/*.c4` is the source of truth for the component boundaries of `lib`. CI runs
`npm run arch:check` ([`@appium/archward`](https://www.npmjs.com/package/@appium/archward)).

- Before adding or moving code, find the owning component (`metadata.paths`) and respect its allowed dependencies. New files must be covered by a component's `paths`.
- Fix a failing check by changing the code. Do not add edges to the model or entries to `baseline.json` to make it pass, unless the new dependency is intended; then update the `.c4` files in the same change and explain why in the PR description.
- Expected exception: a new command module that takes the driver class (`AppiumWincoreDriver`) as the type of `this` and is mixed in through `commands/index.ts` creates a type-only cycle with `driver.ts`. Baseline it (`npm run arch:baseline`) with the reason the neighbouring entries use. Any other new cycle is a real problem to fix in the code.
- Remove `baseline.json` entries when you fix the violation they cover (`npm run arch:baseline` rewrites it; run `npm run format` afterwards).
- Keep component descriptions and the paths they own in sync with the code.
- `npm run arch:preview` opens the diagrams. Agents can query the model directly: `npx likec4 mcp architecture`.

### ESM

The package is ESM (`"type": "module"`, NodeNext resolution). Relative imports in `lib/` need explicit `.js` extensions, `appium/driver.js` / `appium/support.js` need the extension too, and CJS-only deps such as `koffi` must be default-imported. Use `import.meta.dirname`/`import.meta.filename` instead of `__dirname`/`__filename`. The entry point is `lib/index.ts`.

## Key capabilities

- `platformName`: `"Windows"`, `automationName`: `"Wincore"`
- Supported locator strategies: `xpath`, `accessibility id`, `id`, `name`, `class name`, `tag name`, `-windows uiautomation`
- Custom `executeScript()` commands documented in `docs/reference/execute-methods.md` (docs site: `npm run dev:docs`)
- Prerun/postrun PowerShell scripts via session capabilities
