using System.Xml;

namespace Wincore.ServerSdk;

/// <summary>
/// A source of UI elements outside the real UI Automation tree, such as an agent
/// injected into the target process that reads the UI framework's own object model.
///
/// The host routes a command to a provider by element-id prefix (an id this
/// provider minted, e.g. <c>myprov:1234:56</c>) or, for a fresh find / page source /
/// xpath rooted at a window, by <see cref="OwnsWindow"/>. Every method works purely
/// in terms of opaque element-id strings that this provider itself minted and
/// caches — the host never inspects a provider element.
///
/// Implementations own their connection + element cache and must be thread-safe for
/// the host's single request-loop thread (calls are serialized).
///
/// Capabilities added after SDK 1.0 carry a default body, so older plugins keep loading —
/// see the optional capabilities section. Most throw "not supported". Those where the
/// host already holds a UI Automation answer (<see cref="ElementAtPoint"/>,
/// <see cref="GetFocusedElement"/>) instead return null, which means "no answer: keep
/// the UI Automation element". Window operations (maximize / move / close …) are
/// deliberately absent: the host always performs them through UI Automation.
/// </summary>
public interface ITreeProvider : IDisposable
{
    /// <summary>Stable short name for logs, e.g. "myprov".</summary>
    string Name { get; }

    /// <summary>
    /// Element-id prefixes this provider mints and answers for, e.g.
    /// <c>["myprov:"]</c>. Used by the host to
    /// route a command carrying an existing element id.
    /// </summary>
    IReadOnlyList<string> ElementIdPrefixes { get; }

    /// <summary>True if <paramref name="elementId"/> starts with one of <see cref="ElementIdPrefixes"/>.</summary>
    bool OwnsElementId(string elementId);

    /// <summary>True once the underlying agent/bridge is connected for this session.</summary>
    bool IsAttached { get; }

    // ── window routing ──────────────────────────────────────────────────────────

    /// <summary>
    /// True when a find / page source / xpath rooted at the given top-level window
    /// should be served from this provider's tree rather than real UIA. Only ever
    /// consulted while <see cref="IsAttached"/>.
    /// </summary>
    bool OwnsWindow(IntPtr hwnd, string windowTitle);

    /// <summary>
    /// Resolves (and caches) this provider's own root element id for a window it
    /// <see cref="OwnsWindow"/>s, or null if it cannot.
    /// </summary>
    string? GetWindowRootId(IntPtr hwnd, string windowTitle);

    /// <summary>
    /// When true, a standard <c>findElement</c> from a plain window root auto-descends
    /// into this provider's tree (for windows whose children live only in the
    /// provider's tree). When false the provider is opt-in only — standard find stays
    /// on real UIA and this tree is reached through the plugin's own dedicated commands.
    /// </summary>
    bool AutoRouteStandardFind { get; }

    /// <summary>
    /// When true, <c>getPageSource</c> for an owned window is built from this
    /// provider's tree instead of UIA (for windows UIA sees as an opaque pane).
    /// </summary>
    bool AutoSwapsPageSource { get; }

    // ── find ────────────────────────────────────────────────────────────────────

    string? FindFirst(string rootElementId, ConditionDto condition, string scope);
    IReadOnlyList<string> FindAll(string rootElementId, ConditionDto condition, string scope);

    /// <summary>Evaluates a full XPath against this provider's subtree. Returns a
    /// single element id (or null) when <paramref name="multiple"/> is false, else a
    /// <c>string[]</c> of ids in document order.</summary>
    object? EvaluateXPath(string rootElementId, string expression, bool multiple);

    // ── element getters ─────────────────────────────────────────────────────────

    /// <summary>
    /// Value of a UIA-named property for a provider element. The provider owns the
    /// mapping to whatever its runtime exposes (e.g. deriving ExpandCollapseState /
    /// HasKeyboardFocus from the framework's own state flags) and any freshness
    /// re-fetch a given property needs.
    /// </summary>
    object? GetProperty(string elementId, string propertyName);

    string GetText(string elementId);
    string GetTagName(string elementId);

    /// <summary>Bounding rectangle as an object shaped <c>{ x, y, width, height }</c>.</summary>
    object GetRect(string elementId);

    string GetToggleState(string elementId);
    bool IsSelected(string elementId);
    bool IsAlive(string elementId);

    // ── interaction ─────────────────────────────────────────────────────────────

    void Invoke(string elementId);
    void SetValue(string elementId, string value);
#pragma warning disable CA1716 // published plugin contract, cannot rename
    void Select(string elementId);
#pragma warning restore CA1716
    void RequestFocus(string elementId);
    void Expand(string elementId);

    // ── optional capabilities ───────────────────────────────────────────────────
    //
    // Default-implemented as unsupported, so a plugin built against an older SDK
    // keeps loading and a provider overrides only what its runtime can do. The host
    // surfaces the NotSupportedException to the client as PatternNotSupported.

    /// <summary>
    /// Collapses an expanded element. When unsupported, the driver's caller falls
    /// back to a keyboard toggle (ALT+Down).
    /// </summary>
    void Collapse(string elementId) => throw Unsupported(nameof(Collapse));

    /// <summary>Scrolls the element into view within its scrollable container.</summary>
    void ScrollIntoView(string elementId) => throw Unsupported(nameof(ScrollIntoView));

    /// <summary>Adds the element to its container's selection (multi-select).</summary>
    void AddToSelection(string elementId) => throw Unsupported(nameof(AddToSelection));

    /// <summary>Removes the element from its container's selection.</summary>
    void RemoveFromSelection(string elementId) => throw Unsupported(nameof(RemoveFromSelection));

    /// <summary>True when the element is a container that allows multiple selected items.</summary>
    bool IsMultipleSelect(string elementId) => throw Unsupported(nameof(IsMultipleSelect));

    /// <summary>
    /// Ids of the currently selected items of a selection container. Ids must be
    /// minted by this provider (the host hands them back to the client as-is).
    /// </summary>
    IReadOnlyList<string> GetSelectedElements(string elementId) => throw Unsupported(nameof(GetSelectedElements));

    /// <summary>Sets the value of a range control (slider, spinner, progress bar).</summary>
    void SetRangeValue(string elementId, double value) => throw Unsupported(nameof(SetRangeValue));

    /// <summary>
    /// Finds the entry of a list-like container (combo box, list, tree) whose text is
    /// exactly <paramref name="name"/> (case-sensitive), including entries the container
    /// has not created or loaded yet, and makes it ready to select (realized / scrolled
    /// into view). Only list, data, tree or menu items count as entries. Backs
    /// <c>windows: selectFromCombobox</c>; when unsupported, or when it returns null,
    /// the driver searches the container's current descendants instead.
    /// </summary>
    /// <returns>The entry's id (minted by this provider), or null when there is no such entry.</returns>
    string? FindItemInContainer(string containerId, string name) => throw Unsupported(nameof(FindItemInContainer));

    /// <summary>
    /// The deepest element of this provider's tree at a screen point, for a top-level
    /// window this provider <see cref="OwnsWindow"/>s. The host always reports the UI
    /// Automation element at the point as well; this adds the provider's view of the same
    /// spot. Only consulted while <see cref="IsAttached"/>. Called on the host's single
    /// request thread with no timeout, so return promptly: a call that blocks stalls every
    /// other command in the session.
    /// The default returns null, so a provider that does not implement it yet simply
    /// contributes no element.
    /// </summary>
    /// <param name="hwnd">The top-level window under the point.</param>
    /// <param name="windowTitle">That window's title, as passed to <see cref="OwnsWindow"/>.</param>
    /// <param name="x">Screen x in physical pixels (the host is per-monitor DPI aware).</param>
    /// <param name="y">Screen y in physical pixels.</param>
    /// <returns>The element's id (minted by this provider), or null when there is none.</returns>
    string? ElementAtPoint(IntPtr hwnd, string windowTitle, int x, int y) => null;

    /// <summary>
    /// The element of this provider's tree that has keyboard focus, for the top-level window
    /// holding the UI Automation focused element, when this provider <see cref="OwnsWindow"/>s it.
    /// Backs the host's active element: a non-null id is returned to the client instead of
    /// the UI Automation focused element, which for a provider-owned
    /// window is usually just the opaque host pane. Called on the host's single request
    /// thread with no timeout, and clients poll the active element often, so return
    /// promptly (null when the runtime does not answer quickly). Only consulted while
    /// <see cref="IsAttached"/>. The default returns null, so the host keeps answering
    /// with the UI Automation focused element until a provider implements it.
    /// </summary>
    /// <param name="hwnd">The top-level window holding the UI Automation focused element.</param>
    /// <param name="windowTitle">That window's title, as passed to <see cref="OwnsWindow"/>.</param>
    /// <returns>The focused element's id (minted by this provider), or null to fall back to UI Automation.</returns>
    string? GetFocusedElement(IntPtr hwnd, string windowTitle) => null;

    private NotSupportedException Unsupported(string operation) =>
        new($"The '{Name}' tree provider does not support {operation}.");

    // ── page source ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Appends this provider's subtree under <paramref name="rootElementId"/> to
    /// <paramref name="doc"/>, as a child of <paramref name="parent"/> (or as the
    /// document element when parent is null). Tag names must be the same
    /// language-neutral vocabulary an XPath node test uses.
    /// </summary>
    void BuildPageSourceXml(string rootElementId, XmlDocument doc, XmlElement? parent);
}
