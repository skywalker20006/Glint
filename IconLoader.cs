using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Glint;

/// <summary>Loads shell icons on a dedicated STA thread so the UI never waits on them.</summary>
internal static class IconLoader
{
    const int SIIGBF_ICONONLY = 0x4;

    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();
    static readonly BlockingCollection<ResultItem> Queue = new();

    static IconLoader()
    {
        var t = new Thread(Worker) { IsBackground = true, Name = "Glint.Icons" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    public static void Load(ResultItem item)
    {
        if (item.IconKey == null || item.Icon != null) return;
        if (Cache.TryGetValue(CacheKey(item), out var cached)) item.Icon = cached;
        else Queue.Add(item);
    }

    static void Worker()
    {
        foreach (var item in Queue.GetConsumingEnumerable())
        {
            string key = item.IconKey!;
            if (!Cache.TryGetValue(CacheKey(item), out var img))
            {
                if (Cache.Count > 3000) Cache.Clear();
                try { img = key.StartsWith("emoji:") ? EmojiImages.Render(key[6..]) : LoadIcon(key, item.IconIsFile, item.IconSize, item.TrimToContent); }
                catch { img = null; }
                Cache[CacheKey(item)] = img;
            }
            item.Icon = img;
        }
    }

    static string CacheKey(ResultItem item) =>
        (item.IconSize == 64 ? item.IconKey! : item.IconKey + "@" + item.IconSize) + (item.TrimToContent ? "|trim" : "");

    static ImageSource? LoadIcon(string parsingName, bool iconOnly, int size, bool trim)
    {
        Guid iid = typeof(Native.IShellItemImageFactory).GUID;
        if (Native.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null)
            return null;
        try
        {
            if (factory.GetImage(new Native.SIZE { cx = size, cy = size }, iconOnly ? SIIGBF_ICONONLY : 0, out var hbm) != 0 || hbm == IntPtr.Zero)
                return null;
            try { return FromHBitmap(hbm, trim); }
            finally { Native.DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    static ImageSource? FromHBitmap(IntPtr hbm, bool trim)
    {
        if (Native.GetObject(hbm, Marshal.SizeOf<Native.BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = bm.bmHeight;
        if (w <= 0 || h <= 0) return null;

        var bits = new byte[w * h * 4];
        var bi = new Native.BITMAPINFOHEADER
        {
            biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32,
        };
        var dc = Native.CreateCompatibleDC(IntPtr.Zero);
        try { if (Native.GetDIBits(dc, hbm, 0, (uint)h, bits, ref bi, 0) == 0) return null; }
        finally { Native.DeleteDC(dc); }

        // Shell bitmaps are premultiplied BGRA; some legacy icons have no alpha channel at all.
        bool hasAlpha = false;
        for (int i = 3; i < bits.Length; i += 4)
            if (bits[i] != 0) { hasAlpha = true; break; }

        if (trim && hasAlpha) (bits, w, h) = Trim(bits, w, h);
        var src = BitmapSource.Create(w, h, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, bits, w * 4);
        src.Freeze();
        return src;
    }

    /// <summary>How much of its square a trimmed icon fills: the rest is an even margin all round.</summary>
    const double TrimmedFill = 0.86;

    /// <summary>
    /// Finds the visible part of the icon (ignoring faint shadows), and centres it in a new square where its longer
    /// side fills <see cref="TrimmedFill"/>. Done once per icon as it loads.
    /// </summary>
    static (byte[] bits, int w, int h) Trim(byte[] bits, int w, int h)
    {
        const int MinAlpha = 40; // softer than this is a drop shadow or glow, not the icon itself
        int left = w, top = h, right = -1, bottom = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (bits[(y * w + x) * 4 + 3] >= MinAlpha)
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
        if (right < 0) return (bits, w, h); // nothing visible: leave it alone

        int cw = right - left + 1, ch = bottom - top + 1;
        int side = Math.Max((int)Math.Ceiling(Math.Max(cw, ch) / TrimmedFill), 1);
        int ox = (side - cw) / 2, oy = (side - ch) / 2;
        var output = new byte[side * side * 4];
        for (int y = 0; y < ch; y++)
            Buffer.BlockCopy(bits, ((top + y) * w + left) * 4, output, ((oy + y) * side + ox) * 4, cw * 4);
        return (output, side, side);
    }
}
