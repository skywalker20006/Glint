using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Glint;

/// <summary>
/// The Downloads stack, by the Recycle Bin: click it for your latest downloads (with thumbnails for pictures),
/// click one to open it, or right-click one to show it in File Explorer. The folder is only read when the stack
/// is opened, so it costs nothing while closed.
/// </summary>
public partial class Dock
{
    const string DownloadsKey = "stack:downloads";
    const int StackItems = 12;

    // Half-finished downloads from browsers: not worth showing until they're done.
    static readonly string[] PartialDownloads = { ".crdownload", ".part", ".partial", ".download", ".tmp", ".opdownload" };

    /// <summary>The Downloads folder, wherever it has been moved to.</summary>
    static string DownloadsFolder()
    {
        try
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr path) == 0)
            {
                try { return Marshal.PtrToStringUni(path) ?? ""; }
                finally { Marshal.FreeCoTaskMem(path); }
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>The newest finished downloads, newest first.</summary>
    static List<FileSystemInfo> LatestDownloads(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFileSystemInfos()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Where(f => !PartialDownloads.Contains(f.Extension.ToLowerInvariant()))
                // A download keeps the server's "modified" date, so the newer of created and modified is when it arrived.
                .OrderByDescending(Arrived)
                .Take(StackItems)
                .ToList();
        }
        catch { return new(); }
    }

    static DateTime Arrived(FileSystemInfo f) => f.CreationTimeUtc > f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc;

    void ShowDownloads(Tile t)
    {
        string folder = DownloadsFolder();
        var files = LatestDownloads(folder);
        var muted = new SolidColorBrush(Color.FromArgb(0x99, 0x80, 0x80, 0x88));

        var popup = new Popup
        {
            AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade,
            PlacementTarget = t.View, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (popupSize, targetSize, _) => new[] { new CustomPopupPlacement(_edge switch
            {
                // Beside or above the stack, centred on it, away from the screen edge.
                "Left" => new Point(targetSize.Width, (targetSize.Height - popupSize.Height) / 2),
                "Right" => new Point(-popupSize.Width, (targetSize.Height - popupSize.Height) / 2),
                _ => new Point((targetSize.Width - popupSize.Width) / 2, -popupSize.Height),
            }, PopupPrimaryAxis.None) },
        };

        var list = new StackPanel();
        var panel = new Border
        {
            Width = 320, Margin = new Thickness(14), Padding = new Thickness(6, 8, 6, 6), CornerRadius = new CornerRadius(12),
            Background = _menuBack, BorderBrush = _menuLine, BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.3 },
            Child = list,
        };
        popup.Child = panel;

        // Header: the title, and a link to the whole folder.
        var header = new DockPanel { Margin = new Thickness(8, 0, 6, 6) };
        var open = new TextBlock { Text = "Open folder", Foreground = _menuText, Opacity = 0.7, FontSize = 12, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        open.MouseLeftButtonUp += (_, _) =>
        {
            popup.IsOpen = false;
            DockModel.Start(folder);
        };
        DockPanel.SetDock(open, System.Windows.Controls.Dock.Right);
        header.Children.Add(open);
        header.Children.Add(new TextBlock { Text = "Downloads", Foreground = _menuText, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        list.Children.Add(header);

        if (files.Count == 0)
            list.Children.Add(new TextBlock { Text = "Nothing downloaded yet.", Foreground = muted, Margin = new Thickness(8, 4, 8, 6) });

        foreach (var f in files)
        {
            string path = f.FullName;
            var row = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = path };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var item = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 4, 8, 4), Child = row };
            item.MouseEnter += (_, _) => item.Background = _menuHover;
            item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (_, _) =>
            {
                popup.IsOpen = false;
                DockModel.Start(path);
            };
            item.MouseRightButtonUp += (_, e) =>
            {
                popup.IsOpen = false;
                DockModel.Reveal(path);
                e.Handled = true;
            };

            // A thumbnail for pictures and videos, the file type's icon otherwise.
            var icon = new ResultItem { IconKey = path, IconIsFile = false, IconSize = 64 };
            var image = new Image { Width = 30, Height = 30, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 10, 0) };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            image.SetBinding(Image.SourceProperty, new Binding(nameof(ResultItem.Icon)) { Source = icon });
            IconLoader.Load(icon);
            row.Children.Add(image);

            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(words, 1);
            words.Children.Add(new TextBlock { Text = f.Name, Foreground = _menuText, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 });
            string size = f is FileInfo file ? Size(file.Length) + " · " : "Folder · ";
            words.Children.Add(new TextBlock { Text = size + Ago(Arrived(f)), Foreground = muted, FontSize = 11 });
            row.Children.Add(words);
            list.Children.Add(item);
        }

        _menuOpen = true; // keeps the dock out while the stack is open
        Label.Visibility = Visibility.Collapsed;
        popup.Closed += (_, _) => PopupClosed();
        popup.IsOpen = true;
    }

    static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0") + " KB",
        < 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024)).ToString("0.#") + " MB",
        _ => (bytes / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB",
    };

    static string Ago(DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} h ago";
        if (age < TimeSpan.FromDays(2)) return "yesterday";
        return utc.ToLocalTime().ToString("d MMM");
    }

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
