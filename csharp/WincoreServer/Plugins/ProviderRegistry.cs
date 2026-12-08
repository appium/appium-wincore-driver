using Wincore.ServerSdk;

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
    /// Asks the attached provider that owns a top-level window for an element id, for
    /// commands that already hold a UI Automation answer to fall back on. A provider
    /// failure (a dead bridge still reporting attached, a plugin bug) is logged and read
    /// as "no answer" rather than failing the command.
    /// </summary>
    /// <returns>The provider's element id, or null when no provider owns the window,
    /// it has no answer, or it failed.</returns>
    public string? AskWindowOwner(IntPtr hwnd, string windowTitle, string operation,
        Func<ITreeProvider, string?> ask, out ITreeProvider? owner)
    {
        owner = null;
        try
        {
            if (!TryResolveWindow(hwnd, windowTitle, out var provider)) return null;
            owner = provider;
            return ask(provider);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine(
                $"[plugins] '{owner?.Name ?? "?"}' {operation} failed, using UI Automation instead: {ex.GetType().Name}: {ex.Message}");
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
