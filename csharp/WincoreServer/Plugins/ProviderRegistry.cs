using System.Runtime.InteropServices;
using Wincore.ServerSdk;
using WincoreServer.Protocol;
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
    /// Asks the attached provider that owns an element's top-level window for an element
    /// id, for commands that already hold a UI Automation answer to fall back on.
    /// <paramref name="windowOf"/> (a UIA walk) runs only when some provider is attached.
    /// A provider whose <see cref="ITreeProvider.IsAttached"/> or
    /// <see cref="ITreeProvider.OwnsWindow"/> throws (a dead bridge, a plugin bug) is
    /// logged and skipped, so the next provider is still asked. The first owner's answer
    /// is final: null, a failure (logged), or an id outside its own prefixes (logged; later
    /// commands could not route it back) all mean "no answer". A stale element or a closed
    /// window still surfaces as the usual error.
    /// </summary>
    /// <returns>The owning provider and its element id, or null when no provider owns the
    /// window, it has no answer, or it failed.</returns>
    internal (ITreeProvider Provider, string ElementId)? AskWindowOwner(
        Func<(IntPtr Hwnd, string Title)> windowOf, string operation,
        Func<ITreeProvider, IntPtr, string, string?> ask)
    {
        if (!HasAttached) return null;
        var (hwnd, title) = windowOf();
        if (hwnd == IntPtr.Zero) return null;

        foreach (var provider in _providers)
        {
            if (!Guarded(provider, "OwnsWindow", () => provider.IsAttached && provider.OwnsWindow(hwnd, title), false))
            {
                continue;
            }

            var id = Guarded<string?>(provider, operation, () => ask(provider, hwnd, title), null);
            if (id == null) return null;
            if (provider.OwnsElementId(id)) return (provider, id);

            LogFailure(provider.Name, operation, $"returned '{id}', which is not one of its element ids");
            return null;
        }
        return null;
    }

    public void Dispose()
    {
        foreach (var p in _providers)
        {
            try { p.Dispose(); } catch { }
        }
        _providers.Clear();
    }

    /// <summary>
    /// True when at least one registered provider is attached. A provider whose
    /// <see cref="ITreeProvider.IsAttached"/> throws counts as not attached.
    /// </summary>
    private bool HasAttached => _providers.Any(p => Guarded(p, "IsAttached", () => p.IsAttached, false));

    private static T Guarded<T>(ITreeProvider provider, string operation, Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception ex) when (!IsUiaGone(ex))
        {
            LogFailure(provider.Name, operation, $"{ex.GetType().Name}: {ex.Message}");
            return fallback;
        }
    }

    /// <summary>
    /// Only a stale UIA element or a closed window passes through a provider call. Any
    /// other exception, including a plugin's own <see cref="KeyNotFoundException"/> (say,
    /// a cache miss), is a provider failure and falls back to UI Automation.
    /// </summary>
    private static bool IsUiaGone(Exception ex) =>
        ex is NoSuchWindowException or COMException { HResult: UiaErrors.ElementNotAvailable };

    private static void LogFailure(string provider, string operation, string detail) =>
        Console.Error.WriteLine($"[plugins] '{provider}' {operation} failed, using UI Automation instead: {detail}");
}
