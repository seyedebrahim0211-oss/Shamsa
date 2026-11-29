using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StudioUi = Shamsa.Desktop.ControlCenter.StudioUi;

namespace Shamsa.Desktop.Personalize;

/// <summary>
/// Particle model of the live weather wallpaper (deterministic: seeded random, fixed time steps), independent of WPF so it
/// can be tested. Coordinates are in DIPs of the wallpaper surface.
/// </summary>
public sealed class WeatherScene
{
    public struct Particle { public double X, Y, Vx, Vy, Size, Alpha, Phase; }

    private readonly Random _rng;
    public string Kind { get; private set; } = "clear";
    public double Width { get; private set; } = 1920;
    public double Height { get; private set; } = 1080;
    public double Intensity { get; private set; } = 0.6;
    public List<Particle> Drops { get; } = new();
    public List<Particle> Clouds { get; } = new();
    /// <summary>Lightning brightness 0..1 (storms only).</summary>
    public double Flash { get; private set; }
    private double _time, _nextFlash = 4;

    public WeatherScene(int seed = 1234) => _rng = new Random(seed);

    /// <summary>WMO weather code (Open-Meteo) → clear | clouds | fog | rain | snow | storm.</summary>
    public static string KindFor(int code) => code switch
    {
        0 or 1 => "clear",
        2 or 3 => "clouds",
        45 or 48 => "fog",
        51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => "rain",
        71 or 73 or 75 or 77 or 85 or 86 => "snow",
        95 or 96 or 99 => "storm",
        _ => "clear",
    };

    public static string Label(string kind) => kind switch
    {
        "clouds" => "ابری", "fog" => "مه", "rain" => "باران", "snow" => "برف", "storm" => "رعد و برق", _ => "صاف",
    };

    /// <summary>Number of drops/flakes for a kind at an intensity (0.1..1) on a surface of the given size.</summary>
    public static int DropCount(string kind, double intensity, double width, double height)
    {
        double area = Math.Clamp(width * height / (1920.0 * 1080.0), 0.3, 4);
        double baseCount = kind switch { "rain" => 260, "storm" => 380, "snow" => 170, _ => 0 };
        return (int)Math.Round(baseCount * Math.Clamp(intensity, 0.1, 1) * area);
    }

    public static int CloudCount(string kind, double intensity) => kind switch
    {
        "clouds" => 5 + (int)(intensity * 5), "rain" or "storm" => 6 + (int)(intensity * 4), "snow" => 4 + (int)(intensity * 3),
        "fog" => 4, _ => 2,
    };

    public void Reset(string kind, double width, double height, double intensity)
    {
        Kind = kind; Width = Math.Max(100, width); Height = Math.Max(100, height); Intensity = Math.Clamp(intensity, 0.1, 1);
        Drops.Clear(); Clouds.Clear(); Flash = 0;
        for (int i = 0; i < DropCount(kind, Intensity, Width, Height); i++) Drops.Add(NewDrop(randomY: true));
        for (int i = 0; i < CloudCount(kind, Intensity); i++)
        {
            double size = Width * (0.22 + _rng.NextDouble() * 0.25);
            Clouds.Add(new Particle
            {
                X = _rng.NextDouble() * (Width + size) - size / 2, Y = Height * (kind == "fog" ? 0.25 + _rng.NextDouble() * 0.6 : _rng.NextDouble() * 0.35) - size * 0.15,
                Vx = 6 + _rng.NextDouble() * 10, Size = size,
                Alpha = kind switch { "clear" => 0.10, "fog" => 0.28, "clouds" => 0.30, _ => 0.38 } * (0.7 + _rng.NextDouble() * 0.5),
                Phase = _rng.NextDouble() * Math.PI * 2
            });
        }
    }

    private Particle NewDrop(bool randomY)
    {
        bool snow = Kind == "snow";
        double y = randomY ? _rng.NextDouble() * Height : -20 - _rng.NextDouble() * 60;
        return snow
            ? new Particle { X = _rng.NextDouble() * Width, Y = y, Vx = -8 + _rng.NextDouble() * 16, Vy = 30 + _rng.NextDouble() * 45, Size = 1.6 + _rng.NextDouble() * 3.2, Alpha = 0.55 + _rng.NextDouble() * 0.4, Phase = _rng.NextDouble() * Math.PI * 2 }
            : new Particle { X = _rng.NextDouble() * (Width + 200) - 100, Y = y, Vx = Kind == "storm" ? -180 : -70, Vy = 900 + _rng.NextDouble() * 500, Size = 14 + _rng.NextDouble() * 18, Alpha = 0.18 + _rng.NextDouble() * 0.25 };
    }

    /// <summary>Advances the scene by <paramref name="dt"/> seconds.</summary>
    public void Step(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.25);
        _time += dt;
        for (int i = 0; i < Drops.Count; i++)
        {
            var p = Drops[i];
            if (Kind == "snow") p.X += (p.Vx + Math.Sin(_time * 1.3 + p.Phase) * 14) * dt; else p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            if (p.Y > Height + 30 || p.X < -120 || p.X > Width + 120) p = NewDrop(randomY: false);
            Drops[i] = p;
        }
        for (int i = 0; i < Clouds.Count; i++)
        {
            var c = Clouds[i];
            c.X += c.Vx * dt;
            if (c.X - c.Size / 2 > Width) c.X = -c.Size / 2;
            Clouds[i] = c;
        }
        if (Kind == "storm")
        {
            Flash = Math.Max(0, Flash - dt * 2.5);
            if (_time >= _nextFlash) { Flash = 0.55 + _rng.NextDouble() * 0.3; _nextFlash = _time + 5 + _rng.NextDouble() * 9; }
        }
    }
}

/// <summary>Draws a <see cref="WeatherScene"/> at ~30 fps over the wallpaper image.</summary>
internal sealed class WeatherOverlay : FrameworkElement
{
    private readonly WeatherScene _scene = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private DateTime _last = DateTime.UtcNow;
    private string _kind = "clear";
    private double _intensity = 0.6;
    private static readonly Pen RainPen = MakePen();
    private static readonly SolidColorBrush[] Flakes = Enumerable.Range(0, 11).Select(i => { var b = new SolidColorBrush(Color.FromArgb((byte)(i * 25), 255, 255, 255)); b.Freeze(); return b; }).ToArray();

    public WeatherOverlay()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            _scene.Step((now - _last).TotalSeconds);
            _last = now;
            InvalidateVisual();
        };
        Loaded += (_, _) => { _last = DateTime.UtcNow; _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
        SizeChanged += (_, _) => _scene.Reset(_kind, ActualWidth, ActualHeight, _intensity);
    }

    public string Kind => _kind;

    public void SetWeather(string kind, double intensity)
    {
        if (kind == _kind && Math.Abs(intensity - _intensity) < 0.01) return;
        _kind = kind; _intensity = intensity;
        _scene.Reset(kind, Math.Max(ActualWidth, 100), Math.Max(ActualHeight, 100), intensity);
    }

    public void Pause(bool paused) { if (paused) _timer.Stop(); else if (IsLoaded) { _last = DateTime.UtcNow; _timer.Start(); } }

    private static Pen MakePen() { var p = new Pen(new SolidColorBrush(Color.FromArgb(150, 220, 230, 245)), 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        // the scene may have been seeded before layout (SetWeather on a fresh element): spread it over the real size
        if (Math.Abs(_scene.Width - Math.Max(100, w)) > 1 || Math.Abs(_scene.Height - Math.Max(100, h)) > 1) _scene.Reset(_kind, w, h, _intensity);
        // a soft tint for the mood of the weather
        Color mood = _kind switch
        {
            "rain" => Color.FromArgb(46, 20, 34, 52), "storm" => Color.FromArgb(70, 12, 16, 30), "snow" => Color.FromArgb(30, 220, 232, 245),
            "fog" => Color.FromArgb(40, 200, 205, 210), "clouds" => Color.FromArgb(26, 40, 48, 60), _ => Colors.Transparent
        };
        if (mood.A > 0) dc.DrawRectangle(new SolidColorBrush(mood), null, new Rect(0, 0, w, h));
        foreach (var c in _scene.Clouds)
        {
            byte a = (byte)Math.Clamp(c.Alpha * 255, 0, 255);
            var tone = _kind is "rain" or "storm" ? Color.FromArgb(a, 120, 128, 140) : Color.FromArgb(a, 245, 247, 250);
            var brush = new RadialGradientBrush(tone, Color.FromArgb(0, tone.R, tone.G, tone.B));
            dc.DrawEllipse(brush, null, new Point(c.X, c.Y), c.Size / 2, c.Size * (_kind == "fog" ? 0.12 : 0.22));
        }
        if (_kind == "snow")
        {
            foreach (var p in _scene.Drops)
                dc.DrawEllipse(Flakes[(int)Math.Clamp(p.Alpha * 10, 0, 10)], null, new Point(p.X, p.Y), p.Size / 2, p.Size / 2);
        }
        else if (_kind is "rain" or "storm")
        {
            foreach (var p in _scene.Drops)
            {
                double len = p.Size / Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy);
                dc.DrawLine(RainPen, new Point(p.X, p.Y), new Point(p.X - p.Vx * len, p.Y - p.Vy * len));
            }
        }
        if (_scene.Flash > 0.01) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(_scene.Flash * 150), 235, 240, 255)), null, new Rect(0, 0, w, h));
    }

    // ------------------------------------------------------------------ studio page

    public static UIElement BuildStudioPage(DesktopSettings s, Action changed)
    {
        var page = new StackPanel();
        var w = s.WeatherWallpaper;
        var card = StudioUi.Card(page, "پس‌زمینهٔ زنده با آب‌وهوا", "ابر، باران، برف، مه یا رعد و برق، هماهنگ با هوای واقعی شهر شما، آرام روی تصویر زمینه حرکت می‌کند — پشت آیکون‌ها و گروه‌ها.");
        var body = StudioUi.Body(card);
        body.Children.Add(StudioUi.Toggle("آب‌وهوای متحرک روی تصویر زمینه", "هر ۲۵ دقیقه هوای " + s.Widgets.City + " از Open-Meteo گرفته می‌شود (فقط مختصات شهر فرستاده می‌شود).", w.Enabled, v => w.Enabled = v, changed));
        body.Children.Add(StudioUi.Labeled("شدت", StudioUi.Combo(new[] { ("30", "کم"), ("60", "متوسط"), ("90", "زیاد") },
            w.Intensity <= 40 ? "30" : w.Intensity <= 70 ? "60" : "90", v => w.Intensity = int.Parse(v), changed)));
        body.Children.Add(StudioUi.Labeled("هوا", StudioUi.Combo(new[] { ("", "مطابق هوای واقعی"), ("clouds", "همیشه ابری"), ("rain", "همیشه باران"), ("snow", "همیشه برف"), ("storm", "همیشه رعد و برق"), ("fog", "همیشه مه"), ("clear", "صاف") },
            w.Force, v => w.Force = v, changed)));
        body.Children.Add(StudioUi.Muted("فقط وقتی کار می‌کند که تصویر زمینه یک عکس با حالت «پر کردن» باشد و رایانه به برق وصل باشد. در بازی و ویدیوی تمام‌صفحه خودکار متوقف می‌شود (حالت بازی)."));
        body.Children.Add(StudioUi.Muted("وضعیت فعلی: " + (LivingWallpaper.WeatherStatus ?? "هنوز اجرا نشده")));
        return page;
    }
}
