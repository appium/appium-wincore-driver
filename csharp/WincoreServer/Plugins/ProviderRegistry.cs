using Wincore.ServerSdk;
using WincoreServer.Uia3;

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
    /// True when at least one registered provider is attached. A provider whose
    /// <see cref="ITreeProvider.IsAttached"/> throws counts as not attached.
    /// </summary>
    public bool HasAttached => _providers.Any(p => Guarded(p, "IsAttached", () => p.IsAttached, false));

    /// <summary>
    /// Asks the attached provider that owns an element's top-level window for an element
    /// id, for commands that already hold a UI Automation answer to fall back on.
    /// <paramref name="windowOf"/> (a UIA walk) runs only when some provider is attached.
    /// A provider failure, in <see cref="ITreeProvider.IsAttached"/>,
    /// <see cref="ITreeProvider.OwnsWindow"/> or the answer itself (a dead bridge, a plugin
    /// bug), is logged and read as "no answer"; so is an id outside the provider's own
    /// prefixes, which later commands could not route back to it. A stale element or a
    /// closed window still surfaces as the usual error.
    /// </summary>
    /// <returns>The owning provider and its element id, or null when no provider owns the
    /// window, it has no answer, or it failed.</returns>
    public (ITreeProvider Provider, string ElementId)? AskWindowOwner(
        Func<(IntPtr Hwnd, string Title)> windowOf, string operation,
        Func<ITreeProvider, IntPtr, string, string?> ask)
    {
        if (!HasAttached) return null;
        var (hwnd, title) = windowOf();
        if (hwnd == IntPtr.Zero) return null;

        ITreeProvider? current = null;
        var step = "OwnsWindow";
        try
        {
            foreach (var provider in _providers)
            {
                current = provider;
                step = "OwnsWindow";
                if (!provider.IsAttached || !provider.OwnsWindow(hwnd, title)) continue;

                step = operation;
                if (ask(provider, hwnd, title) is not { } id) return null;
                if (provider.OwnsElementId(id)) return (provider, id);

                LogFailure(provider.Name, operation, $"returned '{id}', which is not one of its element ids");
                return null;
            }
            return null;
        }
        catch (Exception ex) when (!UiaErrors.IsGone(ex))
        {
            LogFailure(current?.Name ?? "?", step, $"{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static T Guarded<T>(ITreeProvider provider, string operation, Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception ex) when (!UiaErrors.IsGone(ex))
        {
            LogFailure(provider.Name, operation, $"{ex.GetType().Name}: {ex.Message}");
            return fallback;
        }
    }

    private static void LogFailure(string provider, string operation, string detail) =>
        Console.Error.WriteLine($"[plugins] '{provider}' {operation} failed, using UI Automation instead: {detail}");

    public void Dispose()
    {
        foreach (var p in _providers)
        {
            try { p.Dispose(); } catch { }
        }
        _providers.Clear();
    }
}
