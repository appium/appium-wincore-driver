---
title: Server Plugins
---

This page is intended for developers who want to extend the driver. A server plugin can provide
elements for applications whose user interface is not exposed through UI Automation.

`WincoreServer.exe` loads external .NET plugins at startup. A plugin adds
JSON-RPC command handlers and one tree provider: a source of elements that
live outside the real UIA tree.

## Loading

The server reads plugin directories from the `WINCORE_SERVER_PLUGINS`
environment variable (`;`-separated). Typically an Appium plugin sets it
before the driver spawns the server.

Each plugin directory contains:

- `plugin.json` — the manifest
- an assembly implementing `IServerPlugin`

The contract is published as the `WincoreServerSdk` NuGet package (source:
`csharp/WincoreServerSdk/`). The loader and registry live in
`csharp/WincoreServer/Plugins/`.

## Tree providers

An `ITreeProvider` owns elements addressed by an element-id prefix (for
example `myprovider:`).

Element-scoped commands are routed centrally. Each command is registered
in `CommandDispatcher.AddElementRoutes` with:

- a UIA handler, which receives the resolved UIA element, and
- a provider handler (`ElementRoute`), which receives the provider element.

Handlers never inspect ids themselves. A command with no provider handler
is UIA-only — window operations and the session root, for example.

Find, XPath and page source are routed per window
(`TryResolveWindow(hwnd)`) and stay bespoke in their handlers.

`FindItemInContainer` is optional. It backs
[`windows: selectFromCombobox`](../reference/execute-methods.md#windows-selectfromcombobox),
and can return entries a container has not created yet. When a provider
does not implement it, or returns null, the driver searches the container's
current descendants instead.

`ElementAtPoint` and `GetFocusedElement` are optional too. They let a
provider answer for a window UI Automation only sees as an opaque pane:

- `ElementAtPoint(hwnd, windowTitle, x, y)` backs
  [`windows: elementAtPoint`](../reference/execute-methods.md#windows-elementatpoint).
  The provider is found through the UI Automation element at the point,
  and its element is added as `providerElement`. When UI Automation has
  no element there, or it vanishes at once, the provider is not asked.
  Coordinates are physical screen pixels.
- `GetFocusedElement(hwnd, windowTitle)` backs the WebDriver active
  element (`findElementFocused`). A non-null id is returned instead of
  the UI Automation focused element.

The server asks only an attached provider whose `OwnsWindow` matches the
element's top-level window. That is the window's real root, so an owned
dialog is asked about as itself, not as its owner frame. Return null to
leave the UI Automation answer in place. Return only ids your provider
minted: the server logs any other id and ignores it. If `IsAttached`,
`OwnsWindow` or the method throws, the server logs the error and uses
the UI Automation answer. A stale UI Automation element or closed window
is the exception: the client gets the usual error.

Both methods run on the server's single request thread with no
timeout. A call that blocks, for example on a frozen app or a stalled
pipe, stalls every other command in the session, including deleting
it. Clients poll the active element often, so `GetFocusedElement` must
return promptly: return null rather than wait on a slow runtime.

## Compatibility

New `ITreeProvider` capabilities get a default implementation, so
plugins built against an older SDK keep loading. Most throw "not
supported"; `ElementAtPoint` and `GetFocusedElement` return null, which
means "no answer" and keeps the UI Automation result.

The reverse does not hold. A plugin built against SDK 1.4.0 that
overrides `ElementAtPoint` or `GetFocusedElement` needs a server that
ships SDK 1.4.0 or later. The loader checks only the major version, so
on an older server the plugin either fails to bind the newer SDK
assembly or loads with its overrides never called. The only sign is a
generic load-failure line in the server log.
