using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Threading;

namespace Glint;

/// <summary>An app kept in the dock.</summary>
public sealed class DockPin
{
    public string Name { get; set; } = "";
    /// <summary>What opening it runs: a shell:AppsFolder item, a shortcut (.lnk) in Glint's data folder, or a program (.exe).</summary>
    public string Launch { get; set; } = "";
    /// <summary>The program it runs, when known: matches its open windows to it.</summary>
    public string? Exe { get; set; }
    /// <summary>Its Windows app ID, when known: matches Store apps and web apps to their windows.</summary>
    public string? Aumid { get; set; }
    /// <summary>A folder or file rather than an app. These sit on the right of the dock, by the Downloads stack.</summary>
    public bool IsItem { get; set; }
}

/// <summary>One icon in the dock: a pinned app, or a running app that isn't pinned.</summary>
internal sealed class DockEntry
{
    public DockPin? Pin;
    public string Name = "";
    public string? Exe, Aumid;
    public string? IconKey;
    public bool IconIsFile;
    /// <summary>Its open windows, in the order they opened (for cycling through them).</summary>
    public readonly List<IntPtr> Windows = new();
    /// <summary>The same windows, most recently used first.</summary>
    public readonly List<IntPtr> Recent = new();

    public string Key => Pin != null ? "pin:" + Pin.Launch : "run:" + (Aumid ?? Exe ?? Name);
    public bool Running => Windows.Count > 0;
}

/// <summary>The apps kept in the dock, saved in Settings.</summary>
internal static class DockPins
{
    /// <summary>Raised on the UI thread whenever an app is added, removed or moved.</summary>
    public static event Action? Changed;

    static string ShortcutDir => Path.Combine(Settings.Dir, "Dock");

    public static List<DockPin> All
    {
        get
        {
            if (Settings.Data.DockPins == null)
            {
                Settings.Data.DockPins = ImportTaskbar();
                Settings.Save();
            }
            // Kept as apps first, then folders and files: the order they show in, so moving one is simple.
            var pins = Settings.Data.DockPins;
            if (pins.SkipWhile(p => !p.IsItem).Any(p => !p.IsItem))
            {
                var sorted = pins.Where(p => !p.IsItem).Concat(pins.Where(p => p.IsItem)).ToList();
                pins.Clear();
                pins.AddRange(sorted);
            }
            return pins;
        }
    }

    public static bool Contains(DockPin pin) => All.Any(p => Same(p, pin));

    public static void Add(DockPin pin)
    {
        if (Contains(pin)) return;
        var list = All;
        // An app goes at the end of the apps, before any folders and files.
        int firstItem = list.FindIndex(p => p.IsItem);
        if (pin.IsItem || firstItem < 0) list.Add(pin);
        else list.Insert(firstItem, pin);
        Save();
    }

    public static void Remove(DockPin pin)
    {
        All.RemoveAll(p => Same(p, pin));
        // A shortcut copied into Glint's folder for this pin isn't needed any more.
        try
        {
            if (pin.Launch.StartsWith(ShortcutDir, StringComparison.OrdinalIgnoreCase) && File.Exists(pin.Launch))
                File.Delete(pin.Launch);
        }
        catch { }
        Save();
    }

    /// <summary>Moves a pin to <paramref name="index"/> among its own kind: apps among apps, folders and files among those.</summary>
    public static void Move(DockPin pin, int index)
    {
        var list = All;
        int from = list.FindIndex(p => Same(p, pin));
        if (from < 0) return;
        var item = list[from];
        list.RemoveAt(from);
        int apps = list.Count(p => !p.IsItem);
        int at = item.IsItem ? apps + Math.Clamp(index, 0, list.Count - apps) : Math.Clamp(index, 0, apps);
        list.Insert(at, item);
        Save();
    }

    static void Save()
    {
        Settings.Save();
        Changed?.Invoke();
    }

    static bool Same(DockPin a, DockPin b) =>
        a.Launch.Equals(b.Launch, StringComparison.OrdinalIgnoreCase) ||
        (a.Aumid != null && a.Aumid.Equals(b.Aumid, StringComparison.OrdinalIgnoreCase)) ||
        (a.Exe != null && a.Aumid == null && b.Aumid == null && a.Exe.Equals(b.Exe, StringComparison.OrdinalIgnoreCase));

    /// <summary>A pin for an app from Glint Search (an entry of the shell's AppsFolder).</summary>
    public static DockPin FromAppsFolder(string name, string appsFolderPath, string? exe) => new()
    {
        Name = name, Launch = @"shell:AppsFolder\" + appsFolderPath, Exe = exe, Aumid = appsFolderPath,
    };

    /// <summary>A pin for a running app that isn't pinned yet.</summary>
    public static DockPin FromEntry(DockEntry e) => new()
    {
        Name = e.Name,
        Launch = e.Aumid != null && AppIndex.Has(e.Aumid) ? @"shell:AppsFolder\" + e.Aumid : e.Exe ?? "",
        Exe = e.Exe,
        Aumid = e.Aumid,
    };

    /// <summary>A pin for a program, shortcut, folder or file dropped on the dock. Shortcuts are copied, so moving the original doesn't break it.</summary>
    public static DockPin? FromFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".exe")
        {
            string name = "";
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? ""; } catch { }
            return new DockPin { Name = name.Length > 0 ? name : Path.GetFileNameWithoutExtension(path), Launch = path, Exe = path };
        }
        if (ext != ".lnk")
        {
            // Any other file, or a folder: kept as is, and opened with whatever Windows opens it with.
            bool folder = Directory.Exists(path);
            if (!folder && !File.Exists(path)) return null;
            string name = folder ? new DirectoryInfo(path).Name : Path.GetFileName(path);
            return new DockPin { Name = name.Length > 0 ? name : path, Launch = path, IsItem = true };
        }
        var (target, aumid) = Shortcut.Read(path);
        string copy = CopyShortcut(path) ?? path;
        return new DockPin { Name = Path.GetFileNameWithoutExtension(path), Launch = copy, Exe = target, Aumid = aumid };
    }

    static string? CopyShortcut(string path)
    {
        try
        {
            Directory.CreateDirectory(ShortcutDir);
            string name = Path.GetFileNameWithoutExtension(path);
            string dest = Path.Combine(ShortcutDir, name + ".lnk");
            for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(ShortcutDir, $"{name} ({i}).lnk");
            File.Copy(path, dest);
            return dest;
        }
        catch { return null; }
    }

    /// <summary>The first time the dock is turned on it starts with the apps pinned to the Windows taskbar.</summary>
    static List<DockPin> ImportTaskbar()
    {
        var pins = new List<DockPin>();
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            if (!Directory.Exists(dir)) return pins;
            // Pinned in this order, near enough: the taskbar itself keeps the exact order in a private format.
            foreach (var file in new DirectoryInfo(dir).GetFiles("*.lnk").OrderBy(f => f.CreationTimeUtc))
            {
                var pin = FromFile(file.FullName);
                if (pin != null && !pins.Any(p => Same(p, pin))) pins.Add(pin);
            }
        }
        catch { }
        return pins;
    }
}

/// <summary>
/// What the dock shows: the pinned apps, then running apps that aren't pinned, each with its open windows.
/// Windows are tracked with Windows' own event hooks (a window opening, closing, hiding or moving to another
/// desktop), so nothing is polled; a burst of events causes one quick re-scan.
/// </summary>
internal sealed class DockModel : IDisposable
{
    const uint EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003;
    const uint EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    const uint WINEVENT_SKIPOWNPROCESS = 2;

    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    readonly WinEventProc _proc; // kept in a field so the garbage collector can't free it while Windows calls it
    readonly List<IntPtr> _hooks = new();
    readonly Dictionary<IntPtr, (string? exe, string? aumid, int pid)> _info = new();
    readonly Dictionary<IntPtr, long> _firstSeen = new();
    readonly List<string> _runningOrder = new();
    HashSet<IntPtr> _known = new();
    long _seq;

    public List<DockEntry> Entries { get; private set; } = new();

    /// <summary>Raised on the UI thread after each re-scan.</summary>
    public event Action? Changed;

    public DockModel()
    {
        _proc = OnWinEvent;
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Refresh();
        };
        _hooks.Add(SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE, IntPtr.Zero, _proc, 0, 0, WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, _proc, 0, 0, WINEVENT_SKIPOWNPROCESS));
        DockPins.Changed += Refresh;
        OwnWindowsChanged += ScheduleRefresh;
        AppIndex.Loaded += OnAppsLoaded;
        Refresh();
    }

    public void Dispose()
    {
        _debounce.Stop();
        foreach (var h in _hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
        _hooks.Clear();
        DockPins.Changed -= Refresh;
        OwnWindowsChanged -= ScheduleRefresh;
        AppIndex.Loaded -= OnAppsLoaded;
    }

    // App names and Store app icons come from the app list, which loads in the background at startup.
    void OnAppsLoaded() => _debounce.Dispatcher.BeginInvoke(ScheduleRefresh);

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return; // only whole windows
        if (ev == EVENT_OBJECT_DESTROY)
        {
            if (_known.Contains(hwnd)) ScheduleRefresh();
            return;
        }
        if (GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd) return; // child windows and controls
        if (ev == EVENT_OBJECT_SHOW) Taskbar.OnWindowShown(hwnd);
        if (ev == EVENT_OBJECT_HIDE && !_known.Contains(hwnd)) return;
        ScheduleRefresh();
    }

    void ScheduleRefresh()
    {
        if (!_debounce.IsEnabled) _debounce.Start();
    }

    public void Refresh()
    {
        var windows = ListWindows();
        var entries = DockPins.All.Select(p => new DockEntry
        {
            Pin = p, Name = p.Name, Exe = p.Exe, Aumid = p.Aumid,
            IconKey = p.Launch.Length == 0 ? p.Exe : p.Launch,
            IconIsFile = !p.Launch.StartsWith("shell:", StringComparison.OrdinalIgnoreCase),
        }).ToList();
        var running = new Dictionary<string, DockEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in windows)
        {
            DockEntry? entry =
                entries.FirstOrDefault(e => w.Aumid != null && w.Aumid.Equals(e.Aumid, StringComparison.OrdinalIgnoreCase)) ??
                entries.FirstOrDefault(e => SameProgram(e, w.Exe, w.Aumid));
            if (entry == null)
            {
                string key = w.Aumid ?? w.Exe ?? "pid:" + w.Pid;
                if (!running.TryGetValue(key, out entry))
                {
                    bool storeIcon = w.Aumid != null && AppIndex.Has(w.Aumid);
                    entry = new DockEntry
                    {
                        Name = w.Pid == Environment.ProcessId ? "Glint"
                            : AppIndex.NameFor(w.Aumid, w.Exe) ?? OpenWindows.AppInfo(w.Pid).app,
                        Exe = w.Exe, Aumid = w.Aumid,
                        IconKey = storeIcon ? @"shell:AppsFolder\" + w.Aumid : w.Exe,
                        IconIsFile = !storeIcon,
                    };
                    running[key] = entry;
                }
            }
            entry.Recent.Add(w.Handle);
        }

        foreach (var e in entries.Concat(running.Values))
            e.Windows.AddRange(e.Recent.OrderBy(h => _firstSeen.GetValueOrDefault(h)));

        // Running apps keep the place they first appeared in, rather than jumping around as focus changes.
        foreach (var key in running.Keys) if (!_runningOrder.Contains(key, StringComparer.OrdinalIgnoreCase)) _runningOrder.Add(key);
        _runningOrder.RemoveAll(k => !running.ContainsKey(k));
        entries.AddRange(_runningOrder.Select(k => running[k]));

        Entries = entries;
        Changed?.Invoke();
    }

    /// <summary>
    /// Same program, unless both have their own app IDs and they differ: web apps installed from Chrome or Edge
    /// all run chrome.exe / msedge.exe but are separate apps.
    /// </summary>
    static bool SameProgram(DockEntry e, string? exe, string? aumid)
    {
        if (exe == null || e.Exe == null || !exe.Equals(e.Exe, StringComparison.OrdinalIgnoreCase)) return false;
        return !(RealAumid(e.Aumid) && RealAumid(aumid));
    }

    // AppsFolder entries for classic apps without an app ID look like "{folder-guid}\app.exe": not a real ID.
    static bool RealAumid(string? id) => id != null && !id.Contains('\\');

    /// <summary>
    /// Raised when one of Glint's own taskbar windows (Settings) opens or closes. The window event hooks skip
    /// Glint's own process, so its constant pop-ups and glass moves never wake the dock; this covers the rest.
    /// </summary>
    public static event Action? OwnWindowsChanged;

    public static void NotifyOwnWindowsChanged() => OwnWindowsChanged?.Invoke();

    static bool OwnTaskbarWindow(IntPtr hwnd) =>
        System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>()
            .Any(w => w.ShowInTaskbar && new System.Windows.Interop.WindowInteropHelper(w).Handle == hwnd) == true;

    sealed record Win(IntPtr Handle, int Pid, string? Exe, string? Aumid);

    /// <summary>Windows a person would switch to, most recently used first (the same ones Alt+Tab shows).</summary>
    List<Win> ListWindows()
    {
        var list = new List<Win>();
        int self = Environment.ProcessId;
        var seen = new HashSet<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            long ex = GetWindowLongPtr(hwnd, -20 /* GWL_EXSTYLE */).ToInt64();
            if ((ex & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (GetWindowTextLength(hwnd) == 0) return true;
            GetWindowThreadProcessId(hwnd, out int pid);
            // Glint's own windows: only the ones that would be on the taskbar (Settings), never the dock, Skyline,
            // the glass behind them or the pop-ups.
            if (pid == self && !OwnTaskbarWindow(hwnd)) return true;
            string cls = ClassName(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            bool frame = cls == "ApplicationFrameWindow";
            if (frame || !_info.TryGetValue(hwnd, out var info) || info.pid != pid)
            {
                int appPid = pid;
                // Store apps live inside ApplicationFrameHost; the real app is a child window from another process.
                if (frame)
                {
                    EnumChildWindows(hwnd, (child, _) =>
                    {
                        GetWindowThreadProcessId(child, out int childPid);
                        if (childPid != pid) { appPid = childPid; return false; }
                        return true;
                    }, IntPtr.Zero);
                }
                string? aumid = WindowAumid(hwnd) ?? ProcessAumid(appPid);
                // File Explorer windows don't carry the app ID that File Explorer's shortcut (and Start) use.
                if (aumid == null && cls == "CabinetWClass") aumid = "Microsoft.Windows.Explorer";
                info = (OpenWindows.ExePath(appPid), aumid, pid);
                _info[hwnd] = info;
            }
            if (!_firstSeen.ContainsKey(hwnd)) _firstSeen[hwnd] = ++_seq;
            seen.Add(hwnd);
            list.Add(new Win(hwnd, pid, info.exe, info.aumid));
            return true;
        }, IntPtr.Zero);

        // Forget windows that have closed.
        foreach (var gone in _info.Keys.Where(h => !seen.Contains(h)).ToList()) _info.Remove(gone);
        foreach (var gone in _firstSeen.Keys.Where(h => !seen.Contains(h)).ToList()) _firstSeen.Remove(gone);
        _known = seen;
        return list;
    }

    // ---------- actions ----------

    /// <summary>
    /// A click: opens the app if it isn't running; otherwise brings its last window forward, minimises it if it's
    /// already in front, or with several windows steps to the next one.
    /// </summary>
    public static bool Activate(DockEntry e)
    {
        if (!e.Running)
        {
            Launch(e);
            return true; // just launched: the dock bounces the icon
        }
        IntPtr fg = GetForegroundWindow();
        int idx = e.Windows.IndexOf(fg);
        if (idx < 0) OpenWindows.Activate(e.Recent[0]);
        else if (e.Windows.Count == 1) ShowWindow(fg, 6 /* SW_MINIMIZE */);
        else OpenWindows.Activate(e.Windows[(idx + 1) % e.Windows.Count]);
        return false;
    }

    /// <summary>Opens the app (a new window, if it's already running).</summary>
    public static void Launch(DockEntry e)
    {
        string? target = e.Pin?.Launch;
        if (target != null && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !File.Exists(target) && !Directory.Exists(target))
            target = e.Pin?.Exe; // the shortcut has gone: run the program itself
        target ??= e.Aumid != null && AppIndex.Has(e.Aumid) ? @"shell:AppsFolder\" + e.Aumid : e.Exe;
        if (string.IsNullOrEmpty(target)) return;
        Start(target);
    }

    public static void Start(string target)
    {
        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(target);
                Process.Start(psi);
            }
            else
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
        }
        catch { /* the app may have been uninstalled */ }
    }

    public static void Reveal(string path)
    {
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
    }

    /// <summary>Asks a window to close, the same as clicking its X (so it can ask to save first).</summary>
    public static void Close(IntPtr hwnd) => PostMessage(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);

    public static string Title(IntPtr hwnd)
    {
        int len = GetWindowTextLength(hwnd);
        var sb = new StringBuilder(len + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // ---------- app IDs ----------

    static readonly PROPERTYKEY AumidKey = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    /// <summary>The app ID a window carries (set by Store apps, browsers' web apps, and many others).</summary>
    static string? WindowAumid(IntPtr hwnd)
    {
        Guid iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store == null) return null;
        try { return ReadString(store, AumidKey); }
        finally { Marshal.ReleaseComObject(store); }
    }

    /// <summary>A packaged app's ID, from its process.</summary>
    static string? ProcessAumid(int pid)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            uint len = 512;
            var sb = new StringBuilder((int)len);
            return GetApplicationUserModelId(h, ref len, sb) == 0 ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    internal static string? ReadString(IPropertyStore store, PROPERTYKEY key)
    {
        if (store.GetValue(ref key, out var pv) != 0) return null;
        try
        {
            if (pv.vt != 31 /* VT_LPWSTR */ || pv.p == IntPtr.Zero) return null;
            string value = Marshal.PtrToStringUni(pv.p) ?? "";
            return value.Length > 0 ? value : null;
        }
        finally { PropVariantClear(ref pv); }
    }

    static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // ---------- interop ----------

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr p;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);
    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
}

/// <summary>Reads a Windows shortcut (.lnk): the program it runs and its app ID.</summary>
internal static class Shortcut
{
    public static (string? target, string? aumid) Read(string path)
    {
        object? link = null;
        try
        {
            link = new CShellLink();
            ((IPersistFile)link).Load(path, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            string? target = sb.Length > 0 && sb.ToString().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? sb.ToString() : null;
            string? aumid = link is DockModel.IPropertyStore store
                ? DockModel.ReadString(store, new DockModel.PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 })
                : null;
            return (target, aumid);
        }
        catch { return (null, null); }
        finally { if (link != null) Marshal.ReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class CShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
    }
}
