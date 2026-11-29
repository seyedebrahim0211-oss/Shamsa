using System.Windows.Media;

namespace Shamsa.Desktop.AutoTheme;

/// <summary>
/// Gradual day/night theme: a "daylight" factor 0 (night) … 1 (day) that rises through dawn and falls through dusk,
/// centred on sunrise and sunset, and colour blending in steps small enough to look smooth but few enough to save rarely.
/// </summary>
public static class GradualTheme
{
    /// <summary>0..1: smooth S-curve across <paramref name="transition"/> centred on sunrise and on sunset.</summary>
    public static double DayFactor(DateTime now, DateTime sunrise, DateTime sunset, TimeSpan transition)
    {
        if (transition <= TimeSpan.Zero || sunset <= sunrise) return now >= sunrise && now < sunset ? 1 : 0;
        double half = transition.TotalMinutes / 2;
        double rise = Smooth((now - sunrise).TotalMinutes / half);   // -1..1 around sunrise
        double set = Smooth((sunset - now).TotalMinutes / half);     // -1..1 around sunset
        return Math.Clamp(Math.Min(rise, set), 0, 1);
    }

    // -1 → 0, 0 → 0.5, 1 → 1, smoothstep in between
    private static double Smooth(double x)
    {
        double t = Math.Clamp((x + 1) / 2, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Rounds the factor to 1/<paramref name="steps"/> so the theme changes (and desktop.json is saved) only every few minutes.</summary>
    public static double Quantize(double factor, int steps = 20) => Math.Round(Math.Clamp(factor, 0, 1) * steps) / steps;

    /// <summary>Linear RGB blend of two #RRGGBB colours (t = 0 → <paramref name="night"/>, 1 → <paramref name="day"/>).</summary>
    public static string Blend(string night, string day, double t)
    {
        var a = DesktopTheme.ParseColor(night, Color.FromRgb(0x0B, 0x13, 0x24));
        var b = DesktopTheme.ParseColor(day, Color.FromRgb(0x47, 0x55, 0x69));
        t = Math.Clamp(t, 0, 1);
        byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return $"#{L(a.R, b.R):X2}{L(a.G, b.G):X2}{L(a.B, b.B):X2}";
    }

    /// <summary>Sunrise/sunset for the schedule: the city's sun (Sun mode) or the fixed light/dark times.</summary>
    public static (DateTime Rise, DateTime Set) SunFor(DesktopSettings s, DateTime now)
    {
        var a = s.AutoTheme;
        if (string.Equals(a.Mode, "Sun", StringComparison.OrdinalIgnoreCase) &&
            SunCalculator.Compute(now.Date, s.Widgets.Latitude, s.Widgets.Longitude) is { } v)
            return (v.Sunrise, v.Sunset);
        var light = AutoThemeModule.ParseTime(a.LightAt, new TimeSpan(7, 0, 0));
        var dark = AutoThemeModule.ParseTime(a.DarkAt, new TimeSpan(19, 0, 0));
        return (now.Date + light, now.Date + dark);
    }
}
