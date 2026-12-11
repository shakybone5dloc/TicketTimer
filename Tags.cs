using System.Text.Json.Serialization;

namespace TicketTimer;

/// <summary>A ticket name used as a tag: its color, and the rate it was last billed at.</summary>
public class Tag
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#8A8A8A";
    public decimal? Rate { get; set; }
    /// <summary>Removed from the picker. Its entries keep their color.</summary>
    public bool Hidden { get; set; }

    [JsonIgnore] public Color Swatch => TagColors.Parse(Color);
}

/// <summary>
/// Random tag colors that stay clearly apart. Colors are picked in OKLab, a color space where
/// distance matches how different two colors look: many random candidates are tried and the one
/// farthest from every existing tag wins, so no two tags end up as shades of each other.
/// </summary>
public static class TagColors
{
    static readonly Random Rng = new();

    public static string Next(IEnumerable<string> existing)
    {
        var taken = existing.Select(h => ToOklab(Parse(h))).ToList();
        Color best = default;
        var bestScore = double.MinValue;
        for (var i = 0; i < 400; i++)
        {
            // Medium lightness and good saturation, so a color reads on both light and dark themes
            var candidate = FromOklch(0.64 + Rng.NextDouble() * 0.14, 0.13 + Rng.NextDouble() * 0.05, Rng.NextDouble() * 360);
            var lab = ToOklab(candidate);
            var score = taken.Count == 0 ? Rng.NextDouble() : taken.Min(t => Distance(lab, t));
            if (score > bestScore) { bestScore = score; best = candidate; }
        }
        return $"#{best.R:X2}{best.G:X2}{best.B:X2}";
    }

    public static Color Parse(string hex)
    {
        try { return ColorTranslator.FromHtml(hex); }
        catch { return System.Drawing.Color.Gray; }
    }

    /// <summary>Black or white, whichever reads better on <paramref name="c"/>.</summary>
    public static Color TextOn(Color c) => ToOklab(c).L > 0.7 ? System.Drawing.Color.FromArgb(0x1D, 0x1B, 0x20) : System.Drawing.Color.White;

    // Lightness counts for less than hue, so a lighter or darker version of a color used already
    // scores low: the next tag gets a different hue while there's room on the color wheel.
    static double Distance((double L, double A, double B) x, (double L, double A, double B) y) =>
        Math.Sqrt(Math.Pow((x.L - y.L) * 0.4, 2) + Math.Pow(x.A - y.A, 2) + Math.Pow(x.B - y.B, 2));

    static double ToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    static double ToGamma(double c) => c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;

    public static (double L, double A, double B) ToOklab(Color c)
    {
        double r = ToLinear(c.R / 255.0), g = ToLinear(c.G / 255.0), b = ToLinear(c.B / 255.0);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    /// <summary>OKLCH to sRGB, lowering the saturation until the color fits on screen.</summary>
    static Color FromOklch(double lightness, double chroma, double hueDegrees)
    {
        var h = hueDegrees * Math.PI / 180;
        for (var c = chroma; ; c -= 0.005)
        {
            double a = c * Math.Cos(h), b = c * Math.Sin(h);
            var l = Math.Pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3);
            var m = Math.Pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3);
            var s = Math.Pow(lightness - 0.0894841775 * a - 1.2914855480 * b, 3);
            var rgb = new[]
            {
                4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s
            };
            if (c <= 0 || rgb.All(v => v is >= 0 and <= 1))
            {
                int To255(double v) => (int)Math.Round(Math.Clamp(ToGamma(Math.Clamp(v, 0, 1)), 0, 1) * 255);
                return System.Drawing.Color.FromArgb(To255(rgb[0]), To255(rgb[1]), To255(rgb[2]));
            }
        }
    }
}
