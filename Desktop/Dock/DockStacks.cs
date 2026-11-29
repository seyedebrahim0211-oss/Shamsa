using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Shamsa.Services;

namespace Shamsa.Desktop.Dock;

/// <summary>
/// Dock stacks: a pinned folder opens as a fan (a few files, arched above the dock like a hand of cards) or a glass
/// grid of its newest files, instead of an Explorer window. Click opens a file, right click shows it in Explorer.
/// </summary>
internal static class DockStacks
{
    public sealed record Entry(string Path, string Name, DateTime Modified, bool IsFolder);

    /// <summary>The folder's files and sub-folders, newest first (or by name), hidden/system items skipped.</summary>
    public static List<Entry> List(string folder, int max, string sort = "newest")
    {
        var list = new List<Entry>();
        try
        {
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists) return list;
            foreach (var fsi in dir.EnumerateFileSystemInfos())
            {
                try
                {
                    if ((fsi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (fsi.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new Entry(fsi.FullName, fsi is FileInfo fi && fi.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                        ? System.IO.Path.GetFileNameWithoutExtension(fi.Name) : fsi.Name, fsi.LastWriteTime, fsi is DirectoryInfo));
                }
                catch { }
            }
        }
        catch (Exception ex) { AppLog.Warn("Dock stack list: " + ex.Message); }
        IEnumerable<Entry> ordered = sort == "name"
            ? list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            : list.OrderByDescending(e => e.Modified);
        return ordered.Take(Math.Max(1, max)).ToList();
    }

    /// <summary>"fan" for up to 8 items in auto mode, otherwise "grid".</summary>
    public static string LayoutFor(string setting, int count) => setting switch
    {
        "fan" => count <= 12 ? "fan" : "grid",
        "grid" => "grid",
        _ => count <= 8 ? "fan" : "grid",
    };

    /// <summary>Angle (degrees) of card <paramref name="i"/> of <paramref name="n"/> in a fan: a gentle arc, the top card most tilted.</summary>
    public static double FanAngle(int i, int n) => n <= 1 ? 0 : -2.5 * i;

    /// <summary>Shows the stack popup above <paramref name="anchor"/>; returns the popup (closed on click-away).</summary>
    public static Popup Show(DesktopSettings s, string folder, string label, UIElement anchor, PlacementMode placement, Action? closed = null)
    {
        var entries = List(folder, s.Dock.StackItems, s.Dock.StackSort);
        string layout = LayoutFor(s.Dock.StackLayout, entries.Count);
        var popup = new Popup
        {
            AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.None,
            PlacementTarget = anchor, Placement = placement, FlowDirection = FlowDirection.RightToLeft
        };
        popup.Closed += (_, _) => closed?.Invoke();
        void OpenPath(string path, bool select)
        {
            popup.IsOpen = false;
            try
            {
                if (select) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { AppLog.Warn("Dock stack open: " + ex.Message); }
        }

        FrameworkElement content = layout == "fan" && entries.Count > 0 ? Fan(s, entries, OpenPath) : Grid(s, entries, OpenPath);
        var footer = new DockPanel { Margin = new Thickness(4, 8, 4, 0) };
        var open = new TextBlock
        {
            Text = "باز کردن در اکسپلورر ›", Foreground = DesktopTheme.AccentBrush(s), FontSize = 12.5, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center
        };
        open.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true; popup.IsOpen = false;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); } catch { }
        };
        DockPanel.SetDock(open, System.Windows.Controls.Dock.Left);
        footer.Children.Add(open);
        footer.Children.Add(new TextBlock { Text = label, Foreground = DesktopTheme.TextBrush, FontWeight = FontWeights.SemiBold, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });

        var panel = new DockPanel();
        DockPanel.SetDock(footer, System.Windows.Controls.Dock.Bottom);
        panel.Children.Add(footer);
        panel.Children.Add(content);
        FrameworkElement root;
        if (layout == "fan")
            root = new Border { Child = panel, Margin = new Thickness(12), Padding = new Thickness(6) };
        else
            root = new Border
            {
                Child = panel, Margin = new Thickness(12), Padding = new Thickness(12),
                Background = DesktopTheme.GlassBrush(s, 1.35), BorderBrush = DesktopTheme.BorderBrush(s), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Math.Max(10, s.Theme.CornerRadius)),
                Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Opacity = 0.45 }
            };
        System.Windows.Documents.TextElement.SetFontFamily(root, DesktopTheme.Font);
        popup.Child = root;
        root.Opacity = 0;
        var scale = new ScaleTransform(0.92, 0.92);
        root.RenderTransform = scale; root.RenderTransformOrigin = new Point(0.5, 1);
        popup.Opened += (_, _) =>
        {
            bool calm = GameMode.GameModeModule.Paused("dock");
            var d = TimeSpan.FromMilliseconds(calm ? 0 : 170);
            root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, d));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
        };
        popup.IsOpen = true;
        return popup;
    }

    private static ImageSource? Icon(Entry e, int px) => ShellThumbnailService.TryGetShellImage(e.Path, px);

    private static FrameworkElement Grid(DesktopSettings s, List<Entry> entries, Action<string, bool> open)
    {
        if (entries.Count == 0)
            return new TextBlock { Text = "این پوشه خالی است", Foreground = DesktopTheme.MutedBrush, Margin = new Thickness(24, 16, 24, 8), FontSize = 13 };
        int cols = entries.Count <= 4 ? entries.Count : entries.Count <= 9 ? 3 : entries.Count <= 16 ? 4 : 5;
        var grid = new UniformGrid { Columns = cols };
        foreach (var e in entries)
        {
            var img = new Image { Source = Icon(e, 64), Width = 52, Height = 52, Margin = new Thickness(0, 4, 0, 4) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var name = new TextBlock
            {
                Text = e.Name, Foreground = DesktopTheme.TextBrush, FontSize = 11.5, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 32, Width = 84
            };
            var cell = new StackPanel { Width = 92, Margin = new Thickness(2) };
            cell.Children.Add(img); cell.Children.Add(name);
            grid.Children.Add(Clickable(cell, e, open, new CornerRadius(8)));
        }
        return grid;
    }

    private static FrameworkElement Fan(DesktopSettings s, List<Entry> entries, Action<string, bool> open)
    {
        // A column of rows growing upwards from the dock: icon + name pill, each slightly rotated around the dock.
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var ordered = entries.AsEnumerable().Reverse().ToList(); // newest closest to the dock
        int n = ordered.Count;
        for (int k = 0; k < n; k++)
        {
            var e = ordered[k];
            int fromDock = n - 1 - k;
            var img = new Image { Source = Icon(e, 64), Width = 46, Height = 46 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var pill = new Border
            {
                Background = DesktopTheme.GlassBrush(s, 1.4), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 3, 9, 4),
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240,
                Child = new TextBlock { Text = e.Name, Foreground = DesktopTheme.TextBrush, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, FlowDirection = FlowDirection.LeftToRight };
            row.Children.Add(pill); row.Children.Add(img);
            var cell = Clickable(row, e, open, new CornerRadius(12));
            cell.Margin = new Thickness(0, 2, fromDock * 4.0, 2);
            cell.RenderTransformOrigin = new Point(1, 0.5);
            cell.RenderTransform = new RotateTransform(FanAngle(fromDock, n));
            stack.Children.Add(cell);
        }
        return stack;
    }

    private static Border Clickable(FrameworkElement content, Entry e, Action<string, bool> open, CornerRadius radius)
    {
        var b = new Border { Child = content, Background = Brushes.Transparent, CornerRadius = radius, Padding = new Thickness(4), Cursor = Cursors.Hand };
        b.ToolTip = new ToolTip { Content = e.Name + "\n" + DesktopTheme.Digits(e.Modified.ToString("yyyy/MM/dd HH:mm"), true), FlowDirection = FlowDirection.RightToLeft };
        b.MouseEnter += (_, _) => b.Background = DesktopTheme.HoverBrush;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; open(e.Path, false); };
        b.MouseRightButtonUp += (_, ev) => { ev.Handled = true; open(e.Path, true); };
        return b;
    }
}
