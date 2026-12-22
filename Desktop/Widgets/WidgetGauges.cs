using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Shamsa.Desktop.TopBar;

using Path = System.Windows.Shapes.Path;

namespace Shamsa.Desktop.Widgets;

/// <summary>Drawn widgets: analog clock, system rings and Persian year progress. All rest in game mode.</summary>
internal static class WidgetGauges
{
    // ------------------------------------------------------------------ analog clock

    public static FrameworkElement Analog(DesktopSettings s)
    {
        var face = new Canvas { Width = 200, Height = 200, FlowDirection = FlowDirection.LeftToRight };
        for (int i = 0; i < 60; i++)
        {
            bool hour = i % 5 == 0;
            face.Children.Add(new Line
            {
                X1 = 100, X2 = 100, Y1 = 6, Y2 = hour ? 17 : 10, StrokeThickness = hour ? 3 : 1.2,
                Stroke = hour ? DesktopTheme.TextBrush : DesktopTheme.MutedBrush, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = new RotateTransform(i * 6, 100, 100), Opacity = hour ? 1 : .6
            });
        }
        foreach (int h in new[] { 12, 3, 6, 9 })
        {
            double a = h * Math.PI / 6;
            var number = WidgetViews.Text(WidgetViews.D(h.ToString()), 19, FontWeights.SemiBold);
            number.Width = 40; number.TextAlignment = TextAlignment.Center;
            Canvas.SetLeft(number, 100 + Math.Sin(a) * 66 - 20); Canvas.SetTop(number, 100 - Math.Cos(a) * 66 - 15);
            face.Children.Add(number);
        }
        var date = WidgetViews.Text("", 11.5, brush: DesktopTheme.MutedBrush);
        date.Width = 100; date.TextAlignment = TextAlignment.Center; date.FlowDirection = FlowDirection.RightToLeft;
        Canvas.SetLeft(date, 50); Canvas.SetTop(date, 122);
        face.Children.Add(date);
        RotateTransform Hand(double length, double tail, double thickness, Brush brush)
        {
            var turn = new RotateTransform(0, 100, 100);
            face.Children.Add(new Line { X1 = 100, X2 = 100, Y1 = 100 + tail, Y2 = 100 - length, StrokeThickness = thickness, Stroke = brush,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = turn });
            return turn;
        }
        var hourHand = Hand(48, 8, 6, DesktopTheme.TextBrush);
        var minuteHand = Hand(72, 10, 4, DesktopTheme.TextBrush);
        var secondHand = Hand(80, 16, 1.6, DesktopTheme.AccentBrush(s));
        var pin = new Ellipse { Width = 11, Height = 11, Fill = DesktopTheme.AccentBrush(s) };
        Canvas.SetLeft(pin, 94.5); Canvas.SetTop(pin, 94.5);
        face.Children.Add(pin);
        void Tick()
        {
            var now = CityClock.Now(s.Widgets);
            secondHand.Angle = now.Second * 6;
            minuteHand.Angle = now.Minute * 6 + now.Second * .1;
            hourHand.Angle = now.Hour % 12 * 30 + now.Minute * .5;
            date.Text = PersianDate.Short(now, true);
        }
        var box = new Viewbox { Child = face, Stretch = Stretch.Uniform };
        Every(box, 1, Tick);
        return box;
    }

    // ------------------------------------------------------------------ system rings

    public static FrameworkElement System(DesktopSettings s)
    {
        var state = new TopBarState();
        var row = new global::System.Windows.Controls.Primitives.UniformGrid { Columns = 3, VerticalAlignment = VerticalAlignment.Center };
        var cpu = new Ring("پردازنده", DesktopTheme.AccentBrush(s));
        var ram = new Ring("حافظه", new SolidColorBrush(Color.FromRgb(0xC4, 0xB5, 0xFD)));
        var disk = new Ring("دیسک ویندوز", new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x72)));
        foreach (var ring in new[] { cpu, ram, disk }) row.Children.Add(ring);
        DateTime diskRead = DateTime.MinValue;
        void Refresh()
        {
            cpu.Set(state.CpuPercent, null);
            ram.Set(state.RamPercent, state.RamTotalGb > 0 ? $"{state.RamUsedGb:0.#} از {state.RamTotalGb:0} گیگ" : null);
            if (DateTime.UtcNow - diskRead < TimeSpan.FromMinutes(1)) return;
            diskRead = DateTime.UtcNow;
            try
            {
                var drive = new DriveInfo(global::System.IO.Path.GetPathRoot(Environment.SystemDirectory)!);
                disk.Set(100.0 * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize, $"{drive.AvailableFreeSpace / 1073741824.0:0} گیگ آزاد");
            }
            catch (IOException) { disk.Set(-1, null); }
        }
        bool running = false;
        void Sync(bool _ = false)
        {
            bool run = row.IsLoaded && !GameMode.GameModeModule.Paused("widgets");
            if (run == running) return;
            running = run;
            if (run) { state.Changed += Refresh; state.Start(false); Refresh(); }
            else { state.Changed -= Refresh; state.Stop(); }
        }
        void OnGameMode(bool _) => row.Dispatcher.BeginInvoke(() => Sync());
        row.Loaded += (_, _) => { GameMode.GameModeModule.Changed -= OnGameMode; GameMode.GameModeModule.Changed += OnGameMode; Sync(); };
        row.Unloaded += (_, _) => { GameMode.GameModeModule.Changed -= OnGameMode; Sync(); };
        return row;
    }

    /// <summary>A percentage ring with its value in the middle.</summary>
    private sealed class Ring : StackPanel
    {
        private const double Size = 72, Stroke = 7;
        private readonly Path _arc;
        private readonly TextBlock _value = WidgetViews.Text("…", 15, FontWeights.Bold);
        private readonly TextBlock _detail = WidgetViews.Text("", 10.5, brush: DesktopTheme.MutedBrush);

        public Ring(string name, Brush brush)
        {
            HorizontalAlignment = HorizontalAlignment.Center;
            var circle = new Grid { Width = Size, Height = Size, FlowDirection = FlowDirection.LeftToRight };
            circle.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), StrokeThickness = Stroke });
            _arc = new Path { Stroke = brush, StrokeThickness = Stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            circle.Children.Add(_arc);
            _value.HorizontalAlignment = HorizontalAlignment.Center; _value.VerticalAlignment = VerticalAlignment.Center;
            circle.Children.Add(_value);
            Children.Add(circle);
            var title = WidgetViews.Text(name, 12, FontWeights.SemiBold);
            title.TextAlignment = _detail.TextAlignment = TextAlignment.Center;
            title.Margin = new Thickness(0, 5, 0, 0);
            Children.Add(title); Children.Add(_detail);
        }

        public void Set(double percent, string? detail)
        {
            _detail.Text = WidgetViews.D(detail ?? "");
            _value.Text = percent < 0 ? "—" : WidgetViews.D($"{percent:0}٪");
            _arc.Data = percent <= 0 ? null : Arc(Math.Min(percent, 99.9) / 100);
        }

        private static Geometry Arc(double part)
        {
            double r = (Size - Stroke) / 2, c = Size / 2, a = part * 2 * Math.PI;
            var figure = new PathFigure { StartPoint = new Point(c, c - r) };
            figure.Segments.Add(new ArcSegment(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, part > .5, SweepDirection.Clockwise, true));
            var geometry = new PathGeometry(new[] { figure });
            geometry.Freeze();
            return geometry;
        }
    }

    // ------------------------------------------------------------------ Persian day / month / year progress

    /// <summary>Elapsed share (0..1) of the Persian day, month and year.</summary>
    internal static (double Day, double Month, double Year) Progress(DateTime now)
    {
        var (year, month, _) = PersianDate.Parts(now.Date);
        var cal = PersianDate.Calendar;
        double Share(DateTime from, double days) => Math.Clamp((now - from).TotalDays / days, 0, 1);
        return (now.TimeOfDay.TotalDays,
                Share(cal.ToDateTime(year, month, 1, 0, 0, 0, 0), cal.GetDaysInMonth(year, month)),
                Share(cal.ToDateTime(year, 1, 1, 0, 0, 0, 0), cal.GetDaysInYear(year)));
    }

    public static FrameworkElement YearProgress(DesktopSettings s)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        void Tick()
        {
            stack.Children.Clear();
            var now = CityClock.Now(s.Widgets);
            var (day, month, year) = Progress(now);
            var (y, m, _) = PersianDate.Parts(now.Date);
            foreach (var (name, part) in new[] { ("امروز", day), (PersianDate.Months[m - 1], month), ("سال " + y, year) })
            {
                var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var percent = WidgetViews.Text(WidgetViews.D($"{part * 100:0}٪"), 12.5, FontWeights.SemiBold);
                DockPanel.SetDock(percent, global::System.Windows.Controls.Dock.Right);
                line.Children.Add(percent);
                line.Children.Add(WidgetViews.Text(WidgetViews.D(name), 13));
                stack.Children.Add(line);
                var bar = new Grid { Height = 8 };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(part, .001), GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - part, .001), GridUnitType.Star) });
                var back = new Border { CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) };
                Grid.SetColumnSpan(back, 2);
                bar.Children.Add(back);
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = DesktopTheme.AccentBrush(s) });
                stack.Children.Add(bar);
            }
        }
        Every(stack, 60, Tick);
        return stack;
    }

    private static void Every(FrameworkElement owner, double seconds, Action tick)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => tick();
        GameMode.GameModeModule.BindTimer(owner, timer, onResume: tick);
        tick();
    }
}
