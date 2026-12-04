using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;

namespace Glint;

/// <summary>
/// "Look at me": when an app flashes for attention (a new message, a finished download, a dialog waiting), the
/// taskbar would flash its button. The dock bounces its icon twice instead, and turns its dots orange until that
/// window is opened. If the dock is tucked away, it peeks out for a moment so the bounce can be seen.
/// Windows tells the dock through its shell hook (the same messages the taskbar gets), so nothing is polled.
/// </summary>
public partial class Dock
{
    const int HSHELL_WINDOWACTIVATED = 4, HSHELL_HIGHBIT = 0x8000, HSHELL_FLASH = 6 | HSHELL_HIGHBIT,
              HSHELL_RUDEAPPACTIVATED = HSHELL_WINDOWACTIVATED | HSHELL_HIGHBIT, HSHELL_WINDOWDESTROYED = 2;
    const double PeekTime = 2.6;

    int _shellHookMessage;
    readonly HashSet<IntPtr> _attention = new();
    double _peekUntil;
    readonly DispatcherTimer _peekTimer = new() { Interval = TimeSpan.FromSeconds(PeekTime + 0.1) };
    static readonly SolidColorBrush AttentionBrush = MakeAttentionBrush();

    static SolidColorBrush MakeAttentionBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A)); // the macOS orange
        brush.Freeze();
        return brush;
    }

    /// <summary>True for a moment after an app asks for attention, so a tucked-away dock shows its bounce.</summary>
    bool Peeking => _clock.Elapsed.TotalSeconds < _peekUntil;

    void StartAttention()
    {
        _shellHookMessage = AppBar.RegisterWindowMessage("SHELLHOOK");
        RegisterShellHookWindow(_hwnd);
        _peekTimer.Tick += (_, _) =>
        {
            _peekTimer.Stop();
            UpdateHide(); // the peek is over: tuck away again if the dock should be hidden
        };
    }

    void StopAttention()
    {
        _peekTimer.Stop();
        if (_hwnd != IntPtr.Zero) DeregisterShellHookWindow(_hwnd);
    }

    /// <summary>Handles the shell's messages. Returns true if it was one.</summary>
    bool OnShellHook(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != _shellHookMessage || _shellHookMessage == 0) return false;
        int code = wParam.ToInt32();
        IntPtr hwnd = lParam;
        switch (code)
        {
            case HSHELL_FLASH:
                Dispatcher.BeginInvoke(() => Attention(hwnd, retry: true));
                break;
            case HSHELL_WINDOWACTIVATED or HSHELL_RUDEAPPACTIVATED or HSHELL_WINDOWDESTROYED:
                if (_attention.Remove(hwnd)) Dispatcher.BeginInvoke(UpdateAttentionDots);
                break;
        }
        return true;
    }

    void Attention(IntPtr hwnd, bool retry)
    {
        if (_closed || _attention.Contains(hwnd)) return; // apps flash many times; bounce once per request
        var tile = _tiles.FirstOrDefault(t => t.Entry?.Windows.Contains(hwnd) == true);
        if (tile == null)
        {
            // A window that has only just opened may not be in the dock yet: look again once it is.
            if (retry)
                new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Normal, (t, _) =>
                {
                    ((DispatcherTimer)t!).Stop();
                    Attention(hwnd, retry: false);
                }, Dispatcher);
            return;
        }
        _attention.Add(hwnd);
        UpdateAttentionDots();
        if (_hide > 0 || _hideTarget > 0)
        {
            _peekUntil = _clock.Elapsed.TotalSeconds + PeekTime;
            UpdateHide();
            _peekTimer.Stop();
            _peekTimer.Start();
        }
        Bounce(tile.Key);
    }

    /// <summary>Orange dots on apps waiting for you; the usual colour on the rest.</summary>
    void UpdateAttentionDots()
    {
        _attention.RemoveWhere(h => !_tiles.Any(t => t.Entry?.Windows.Contains(h) == true)); // closed meanwhile
        foreach (var t in _tiles)
        {
            bool waiting = t.Entry?.Windows.Any(_attention.Contains) == true;
            foreach (var dot in t.Dots) dot.Fill = waiting ? AttentionBrush : _dotBrush;
        }
    }

    [DllImport("user32.dll")] static extern bool RegisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool DeregisterShellHookWindow(IntPtr hwnd);
}
