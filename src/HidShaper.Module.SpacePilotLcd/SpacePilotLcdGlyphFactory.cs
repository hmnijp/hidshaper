using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HidShaper.Module.SpacePilotLcd;

public sealed class SpacePilotLcdGlyph
{
    public int Width;
    public int Height;
    public int Advance;
    public bool[] Pixels = Array.Empty<bool>();
}

public sealed class SpacePilotLcdGlyphSet
{
    public string Family = "";
    public bool Bold;
    public bool Italic;
    public int PixelSize;
    public int LineHeight;
    public int InkTop;
    public int InkBottom;
    public int InkHeight => InkBottom - InkTop + 1;

    private readonly Dictionary<char, SpacePilotLcdGlyph?> _glyphs = new();
    internal Func<char, SpacePilotLcdGlyph?>? Builder;

    public SpacePilotLcdGlyph? GetGlyph(char ch)
    {
        if (_glyphs.TryGetValue(ch, out var g)) return g;
        g = Builder?.Invoke(ch);
        _glyphs[ch] = g;
        return g;
    }

    internal void Seed(char ch, SpacePilotLcdGlyph? glyph) => _glyphs[ch] = glyph;

    public int MeasureWidth(string text)
    {
        int w = 0;
        foreach (char ch in text)
        {
            var g = GetGlyph(ch);
            w += g?.Advance ?? 0;
        }
        return w;
    }
}

/// <summary>
/// Renders system (Windows) fonts into 1-bpp LCD glyphs: WPF draws the glyph at
/// 4x resolution with anti-aliasing, the result is box-filtered down and
/// thresholded with a Bayer 4x4 matrix. Glyphs are cached in memory.
/// </summary>
public static class SpacePilotLcdGlyphFactory
{
    private const int Supersample = 4;
    private static readonly int[,] Bayer4 =
    {
        { 0, 8, 2, 10 },
        { 12, 4, 14, 6 },
        { 3, 11, 1, 9 },
        { 15, 7, 13, 5 },
    };

    private static readonly Dictionary<(string Family, bool Bold, bool Italic, int Size), SpacePilotLcdGlyphSet> SetCache = new();
    private static readonly Dictionary<(string Family, bool Bold, bool Italic), Typeface> TypefaceCache = new();
    private static readonly Dictionary<(string Family, bool Bold, bool Italic), double> CapRatioCache = new();

    public static IReadOnlyList<string> GetAvailableFamilies()
    {
        try
        {
            return Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new[] { "Segoe UI", "Arial" };
        }
    }

    public static string PickDefaultClockFont()
    {
        var families = GetAvailableFamilies();
        foreach (var candidate in new[] { "Segoe UI Black", "Segoe UI Variable Display", "Segoe UI", "Arial Black", "Arial" })
        {
            if (candidate.StartsWith("Segoe UI", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("Arial", StringComparison.OrdinalIgnoreCase))
            {
                var hit = families.FirstOrDefault(f => string.Equals(f, candidate, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
        }
        return families.FirstOrDefault() ?? "Segoe UI";
    }

    private static Typeface ResolveTypeface(string family, bool bold, bool italic)
    {
        var key = (family, bold, italic);
        if (TypefaceCache.TryGetValue(key, out var cached))
            return cached;

        var candidates = new List<(string Family, FontWeight Weight)>();
        bool nameHasWeight = family.Contains("Black", StringComparison.OrdinalIgnoreCase) ||
                             family.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                             family.Contains("Semibold", StringComparison.OrdinalIgnoreCase);
        if (bold)
        {
            if (nameHasWeight)
            {
                candidates.Add((family, FontWeights.Normal));
                candidates.Add((family, FontWeights.Bold));
            }
            else
            {
                candidates.Add((family, FontWeights.Black));
                candidates.Add((family, FontWeights.Bold));
                candidates.Add((family, FontWeights.SemiBold));
                candidates.Add((family, FontWeights.Normal));
            }
        }
        else
        {
            candidates.Add((family, FontWeights.Normal));
            candidates.Add((family, FontWeights.Medium));
            candidates.Add((family, FontWeights.SemiBold));
            candidates.Add((family, FontWeights.Bold));
        }

        foreach (var fb in new[] { "Segoe UI Black", "Segoe UI", "Arial Black", "Arial", "Tahoma" })
        {
            if (string.Equals(fb, family, StringComparison.OrdinalIgnoreCase)) continue;
            candidates.Add((fb, bold ? FontWeights.Black : FontWeights.Normal));
            candidates.Add((fb, bold ? FontWeights.Bold : FontWeights.SemiBold));
            candidates.Add((fb, FontWeights.Normal));
        }
        candidates.Add(("Segoe UI", bold ? FontWeights.Black : FontWeights.Normal));
        candidates.Add(("Arial", FontWeights.Bold));

        FontStyle style = italic ? FontStyles.Italic : FontStyles.Normal;
        Typeface? chosen = null;
        foreach (var (fam, weight) in candidates)
        {
            var tf = new Typeface(new FontFamily(fam), style, weight, FontStretches.Normal);
            if (tf.TryGetGlyphTypeface(out _))
            {
                chosen = tf;
                break;
            }
        }
        if (chosen == null && italic)
        {
            // italic face not installed: fall back to upright rendering
            foreach (var (fam, weight) in candidates)
            {
                var tf = new Typeface(new FontFamily(fam), FontStyles.Normal, weight, FontStretches.Normal);
                if (tf.TryGetGlyphTypeface(out _))
                {
                    chosen = tf;
                    break;
                }
            }
        }
        chosen ??= new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        TypefaceCache[key] = chosen;
        return chosen;
    }

    private static FormattedText MakeFormattedText(Typeface typeface, double fontSize, string text)
    {
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.White, 1.0);
    }

    public static double MeasureWidth(string family, bool bold, bool italic, int pixelSize, string text)
    {
        var tf = ResolveTypeface(family, bold, italic);
        var ft = MakeFormattedText(tf, pixelSize, text);
        return ft.WidthIncludingTrailingWhitespace;
    }

    public static double GetCapRatio(string family, bool bold, bool italic)
    {
        var key = (family, bold, italic);
        if (CapRatioCache.TryGetValue(key, out var r)) return r;
        var set = GetSet(family, bold, italic, 40);
        r = Math.Max(0.4, set.InkHeight / 40.0);
        CapRatioCache[key] = r;
        return r;
    }

    /// <summary>Pick the largest glyph size that fits maxWidth x maxInkHeight.</summary>
    public static SpacePilotLcdGlyphSet ChooseSet(string family, bool bold, bool italic, string text, int maxWidth, int maxInkHeight)
    {
        double ratio = GetCapRatio(family, bold, italic);
        double widthAt100 = MeasureWidth(family, bold, italic, 100, text);
        double widthPerPx = Math.Max(0.2, widthAt100 / 100.0);
        int size = (int)Math.Floor(Math.Min(maxInkHeight / ratio, maxWidth / widthPerPx));
        if (size < 8) size = 8;
        if (size > 200) size = 200;
        for (int attempt = 0; attempt < 12 && size >= 8; attempt++, size--)
        {
            var set = GetSet(family, bold, italic, size);
            if (set.MeasureWidth(text) <= maxWidth && set.InkHeight <= maxInkHeight)
                return set;
        }
        return GetSet(family, bold, italic, 8);
    }

    public static SpacePilotLcdGlyphSet GetSet(string family, bool bold, bool italic, int pixelSize)
    {
        var key = (family, bold, italic, pixelSize);
        if (SetCache.TryGetValue(key, out var cached))
            return cached;

        var set = BuildSet(family, bold, italic, pixelSize);
        SetCache[key] = set;
        return set;
    }

    private static SpacePilotLcdGlyphSet BuildSet(string family, bool bold, bool italic, int pixelSize)
    {
        var typeface = ResolveTypeface(family, bold, italic);
        int font4 = pixelSize * Supersample;
        var refFt = MakeFormattedText(typeface, font4, "0123456789");
        int line4 = Math.Max(Supersample, (int)Math.Ceiling(refFt.Height) + 4);

        var set = new SpacePilotLcdGlyphSet
        {
            Family = family,
            Bold = bold,
            Italic = italic,
            PixelSize = pixelSize,
            LineHeight = (line4 + Supersample - 1) / Supersample,
        };

        var digits = new SpacePilotLcdGlyph?[10];
        int maxAdvance = 0;
        for (int d = 0; d < 10; d++)
        {
            var g = RasterizeGlyph(typeface, pixelSize, (char)('0' + d), line4);
            digits[d] = g;
            if (g != null && g.Advance > maxAdvance) maxAdvance = g.Advance;
        }
        for (int d = 0; d < 10; d++)
        {
            if (digits[d] != null)
            {
                digits[d]!.Advance = maxAdvance;
                set.GetGlyph((char)('0' + d));
            }
        }

        // Seed the dictionary with the eagerly rendered digits (with equal advance).
        SetDigits(set, digits);
        set.Builder = ch => BuildOne(set, typeface, pixelSize, line4, ch);

        int inkTop = int.MaxValue, inkBottom = -1;
        foreach (char ch in "0123456789:.")
        {
            var g = set.GetGlyph(ch);
            if (g == null) continue;
            for (int y = 0; y < g.Height; y++)
            {
                for (int x = 0; x < g.Width; x++)
                {
                    if (!g.Pixels[y * g.Width + x]) continue;
                    if (y < inkTop) inkTop = y;
                    if (y > inkBottom) inkBottom = y;
                }
            }
        }
        if (inkBottom < 0)
        {
            inkTop = 0;
            inkBottom = Math.Max(0, set.LineHeight - 1);
        }
        set.InkTop = inkTop;
        set.InkBottom = inkBottom;
        return set;
    }

    private static void SetDigits(SpacePilotLcdGlyphSet set, SpacePilotLcdGlyph?[] digits)
    {
        for (int d = 0; d < 10; d++)
            set.Seed((char)('0' + d), digits[d]);
    }

    private static SpacePilotLcdGlyph? BuildOne(SpacePilotLcdGlyphSet set, Typeface typeface, int pixelSize, int line4, char ch)
    {
        if (ch == ' ')
        {
            int adv = Math.Max(1, (int)Math.Round(MeasureWidth(set.Family, set.Bold, set.Italic, pixelSize, " ") / 1.0));
            return new SpacePilotLcdGlyph { Width = 0, Height = 0, Advance = Math.Max(1, adv), Pixels = Array.Empty<bool>() };
        }
        var g = RasterizeGlyph(typeface, pixelSize, ch, line4);
        if (g != null && char.IsDigit(ch))
            g.Advance = Math.Max(g.Advance, 1);
        return g;
    }

    private static SpacePilotLcdGlyph? RasterizeGlyph(Typeface typeface, int pixelSize, char ch, int line4)
    {
        int font4 = pixelSize * Supersample;
        var ft = MakeFormattedText(typeface, font4, ch.ToString());
        int w4 = Math.Max(Supersample, (int)Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 1);
        var rtb = new RenderTargetBitmap(w4, line4, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawText(ft, new Point(0, 0));
        }
        rtb.Render(dv);

        byte[] px = new byte[w4 * line4 * 4];
        rtb.CopyPixels(px, w4 * 4, 0);

        int gw = (w4 + Supersample - 1) / Supersample;
        int gh = (line4 + Supersample - 1) / Supersample;
        var bits = new bool[gw * gh];
        for (int gy = 0; gy < gh; gy++)
        {
            for (int gx = 0; gx < gw; gx++)
            {
                int lit = 0;
                for (int sy = 0; sy < Supersample; sy++)
                {
                    int y = gy * Supersample + sy;
                    if (y >= line4) continue;
                    for (int sx = 0; sx < Supersample; sx++)
                    {
                        int x = gx * Supersample + sx;
                        if (x >= w4) continue;
                        int idx = (y * w4 + x) * 4;
                        if (px[idx + 3] >= 128) lit++;
                    }
                }
                double coverage = lit / 16.0;
                double threshold = (Bayer4[gy & 3, gx & 3] + 0.5) / 16.0;
                bits[gy * gw + gx] = coverage > threshold;
            }
        }
        int adv = Math.Max(1, (int)Math.Round(ft.WidthIncludingTrailingWhitespace / (double)Supersample));
        return new SpacePilotLcdGlyph { Width = gw, Height = gh, Advance = adv, Pixels = bits };
    }
}
