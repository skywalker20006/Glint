using System.Runtime.InteropServices;
using System.Text;

namespace Glint;

/// <summary>
/// Keeps the Windows taskbar out of sight while the dock is on, and puts it back exactly as it was.
/// It turns on the taskbar's own "Automatically hide the taskbar" setting (so windows get the space back),
/// then hides the taskbar windows so the hidden taskbar doesn't slide up when the mouse touches the edge.
/// The taskbar's earlier auto-hide setting is saved first, so it can be restored even after a crash.
/// </summary>
internal static class Taskbar
{
    const int ABM_GETSTATE = 4, ABM_SETSTATE = 10, ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;
    const int SW_HIDE = 0, SW_SHOWNA = 8;

    /// <summary>True while Glint is keeping the taskbar hidden.</summary>
    public static bool Hidden { get; private set; }

    public static void Hide()
    {
        IntPtr main = FindWindow("Shell_TrayWnd", null);
        if (main == IntPtr.Zero) return; // Explorer isn't running; nothing to hide
        var s = Settings.Data;
        if (s.TaskbarAutoHideBefore == null)
        {
            s.TaskbarAutoHideBefore = (GetState(main) & ABS_AUTOHIDE) != 0;
            Settings.Save();
        }
        SetAutoHide(main, true);
        Hidden = true;
        foreach (IntPtr bar in TrayWindows()) ShowWindow(bar, SW_HIDE);
    }

    /// <summary>Shows the taskbar again and puts its auto-hide setting back. Safe to call when nothing was changed.</summary>
    public static void Restore()
    {
        bool before = Settings.Data.TaskbarAutoHideBefore is { } wasAutoHide && wasAutoHide;
        bool changed = Hidden || Settings.Data.TaskbarAutoHideBefore != null;
        Hidden = false;
        if (!changed) return;
        foreach (IntPtr bar in TrayWindows()) ShowWindow(bar, SW_SHOWNA);
        IntPtr main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero && Settings.Data.TaskbarAutoHideBefore != null) SetAutoHide(main, before);
        Settings.Data.TaskbarAutoHideBefore = null;
        Settings.Save();
    }

    /// <summary>After Explorer restarts, its new taskbar appears: hide that one too.</summary>
    public static void Reapply()
    {
        if (Hidden) Hide();
    }

    /// <summary>Called when any window is shown: if it's a taskbar Explorer brought back, hide it again.</summary>
    public static void OnWindowShown(IntPtr hwnd)
    {
        if (!Hidden) return;
        string cls = ClassName(hwnd);
        if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") ShowWindow(hwnd, SW_HIDE);
    }

    /// <summary>The main taskbar and the ones on other monitors.</summary>
    static List<IntPtr> TrayWindows()
    {
        var list = new List<IntPtr>();
        IntPtr main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) list.Add(main);
        IntPtr next = IntPtr.Zero;
        while ((next = FindWindowEx(IntPtr.Zero, next, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(next);
        return list;
    }

    static int GetState(IntPtr tray)
    {
        var data = new AppBar.APPBARDATA { cbSize = Marshal.SizeOf<AppBar.APPBARDATA>(), hWnd = tray };
        return (int)AppBar.SHAppBarMessage(ABM_GETSTATE, ref data);
    }

    static void SetAutoHide(IntPtr tray, bool on)
    {
        var data = new AppBar.APPBARDATA
        {
            cbSize = Marshal.SizeOf<AppBar.APPBARDATA>(), hWnd = tray,
            lParam = (IntPtr)((on ? ABS_AUTOHIDE : 0) | ABS_ALWAYSONTOP),
        };
        AppBar.SHAppBarMessage(ABM_SETSTATE, ref data);
    }

    static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(64);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hwnd, int cmd);
}

/// <summary>The shell's "app bar" API, shared by the dock and the taskbar code.</summary>
internal static class AppBar
{
    public const int ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    public const int ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;
    public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uCallbackMessage;
        public int uEdge;
        public Native.RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    public static extern IntPtr SHAppBarMessage(int msg, ref APPBARDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegisterWindowMessage(string name);
}
