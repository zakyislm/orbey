using System.Windows.Media;

namespace Winch.Core.Settings;

public static class ThemeHelper
{
    public static Color ParseHexColor(string? hex, Color? fallback = null)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                string normalized = hex.Trim();
                if (!normalized.StartsWith('#')) normalized = "#" + normalized;
                if (normalized.Length == 7 && ColorConverter.ConvertFromString(normalized) is Color c)
                {
                    return c;
                }
            }
            catch
            {
                // Fallback below
            }
        }
        return fallback ?? Color.FromRgb(0x18, 0x18, 0x1D);
    }

    public static bool IsLightColor(Color c)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        double luminance = (0.2126 * Linearize(c.R)) + (0.7152 * Linearize(c.G)) + (0.0722 * Linearize(c.B));
        return luminance > 0.34;
    }

    public static (double H, double S, double V) RgbToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double h = 0;
        if (delta > 0.0001)
        {
            if (max == r) h = 60 * (((g - b) / delta) % 6);
            else if (max == g) h = 60 * (((b - r) / delta) + 2);
            else h = 60 * (((r - g) / delta) + 4);
            if (h < 0) h += 360;
        }

        double s = max <= 0.0001 ? 0 : delta / max;
        return (h, s, max);
    }

    public static Color HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);

        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;

        (double r1, double g1, double b1) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return Color.FromRgb(
            (byte)Math.Round((r1 + m) * 255),
            (byte)Math.Round((g1 + m) * 255),
            (byte)Math.Round((b1 + m) * 255));
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>
    /// Auto-resolves light/dark foreground contrast from the active surface:
    /// Solid mode uses the chosen color's luminance; Liquid Glass adapts to the captured backdrop brightness.
    /// </summary>
    public static bool ResolveIsLight(AppSettings settings, bool backdropIsBright = false)
    {
        if (string.Equals(settings.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase))
        {
            return IsLightColor(ParseHexColor(settings.SolidColorHex));
        }

        return backdropIsBright;
    }
}
