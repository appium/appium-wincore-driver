using Wincore.ServerSdk;
using WincoreServer.Server;

namespace WincoreServer.Plugins;

/// <summary>
/// Per-session set of <see cref="ITreeProvider"/>s contributed by loaded plugins.
/// Command handlers route through here instead of hard-coding element-id checks.
/// </summary>
public sealed class ProviderRegistry : IDisposable
{
    private readonly List<ITreeProvider> _providers = new();

    public IReadOnlyList<ITreeProvider> All => _providers;

    public void Register(ITreeProvider provider) => _providers.Add(provider);

    /// <summary>
    /// The provider that minted <paramref name="elementId"/> (by id prefix), if any.
    /// </summary>
    public bool TryResolve(string? elementId, out ITreeProvider provider)
    {
        provider = null!;
        if (string.IsNullOrEmpty(elementId)) return false;
        foreach (var p in _providers)
        {
            if (p.OwnsElementId(elementId!))
            {
                provider = p;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// An attached provider that owns the given top-level window — for a fresh
    /// find / page source / xpath rooted at that window rather than an element id.
    /// </summary>
    public bool TryResolveWindow(IntPtr hwnd, string windowTitle, out ITreeProvider provider)
    {
        provider = null!;
        foreach (var p in _providers)
        {
            if (p.IsAttached && p.OwnsWindow(hwnd, windowTitle))
            {
                provider = p;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// True when at least one registered provider is attached. Commands that only consult
    /// providers by window check this first, to skip the UIA walk to the top-level window
    /// in the common session with no provider attached.
    /// </summary>
    public bool HasAttached => _providers.Any(p => p.IsAttached);

    /// <summary>
    /// Asks the attached provider that owns a top-level window for an element id, for
    /// commands that already hold a UI Automation answer to fall back on. A failure of the
    /// provider's answer (a dead bridge still reporting attached, a plugin bug) is logged
    /// and read as "no answer" rather than failing the command; a stale element or closed
    /// window still surfaces as the usual error.
    /// </summary>
    /// <returns>The owning provider and its element id, or null when no provider owns the
    /// window, it has no answer, or it failed.</returns>
    public (ITreeProvider Provider, string ElementId)? AskWindowOwner(IntPtr hwnd, string windowTitle,
        string operation, Func<ITreeProvider, string?> ask)
    {
        if (!TryResolveWindow(hwnd, windowTitle, out var provider)) return null;
        try
        {
            return ask(provider) is { } id ? (provider, id) : null;
        }
        catch (Exception ex) when (!JsonRpcServer.IsGone(ex))
        {
            Console.Error.WriteLine(
                $"[plugins] '{provider.Name}' {operation} failed, using UI Automation instead: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var p in _providers)
        {
            try { p.Dispose(); } catch { }
        }
        _providers.Clear();
    }
}
