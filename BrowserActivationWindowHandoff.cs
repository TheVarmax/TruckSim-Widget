using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace ETSOverlay;

// Single-dialog lifetime on the UI dispatcher. Restrict the list to this Widget's explicit windows;
// never inspect or reposition the browser, Explorer, the game, or other processes.
internal sealed class BrowserActivationWindowHandoff : IDisposable
{
    private readonly TopmostSuppression<Window> _topmost;
    private readonly DispatcherTimer _refresh;

    internal BrowserActivationWindowHandoff(Dispatcher dispatcher, Func<IEnumerable<Window>> currentWindows)
    {
        _topmost = new(currentWindows, window => window.IsVisible && window.WindowState != WindowState.Minimized,
            window => window.Topmost, SetTopmost);
        _refresh = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            // HUD and header layers can show in response to game telemetry while the dialog is modal.
            Interval = TimeSpan.FromMilliseconds(200)
        };
        _refresh.Tick += Refresh;
        try
        {
            _topmost.Refresh();
            _refresh.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Refresh(object? sender, EventArgs e) => _topmost.Refresh();

    private static void SetTopmost(Window window, bool topmost)
    {
        // WPF changes the Win32 z-order with SWP_NOACTIVATE. Preserve any existing value binding.
        // In particular, never Show, Hide, Activate, minimize, or change ownership here.
        window.SetCurrentValue(Window.TopmostProperty, topmost);
    }

    public void Dispose()
    {
        _refresh.Stop();
        _refresh.Tick -= Refresh;
        _topmost.Dispose();
    }
}

internal sealed class TopmostSuppression<T>(
    Func<IEnumerable<T>> currentWindows, Func<T, bool> isVisible,
    Func<T, bool> isTopmost, Action<T, bool> setTopmost) : IDisposable where T : class
{
    private readonly HashSet<T> _changed = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    internal void Refresh()
    {
        if (_disposed) return;
        foreach (var window in currentWindows().ToArray())
        {
            if (!isVisible(window) || !isTopmost(window)) continue;
            // Capture only what we actually change. Unpinned and hidden windows are left as-is.
            _changed.Add(window);
            setTopmost(window, false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var window in currentWindows().ToArray())
            if (_changed.Contains(window) && !isTopmost(window))
                setTopmost(window, true);
        // A layer that closed is no longer in currentWindows and is never touched again.
        _changed.Clear();
    }
}
