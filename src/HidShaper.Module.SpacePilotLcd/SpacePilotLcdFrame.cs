using System;
namespace HidShaper.Module.SpacePilotLcd;

/// <summary>240 x 64, 1 bpp LCD framebuffer: 8 pages (8 pixel rows each) x 240 columns.</summary>
public sealed class SpacePilotLcdFrame
{
    public const int Width = 240;
    public const int Height = 64;
    public const int Pages = 8;

    private readonly byte[][] _pages;

    public SpacePilotLcdFrame()
    {
        _pages = new byte[Pages][];
        for (int p = 0; p < Pages; p++)
            _pages[p] = new byte[Width];
    }

    public byte[] Page(int page) => _pages[page];

    public void Clear()
    {
        for (int p = 0; p < Pages; p++)
            Array.Clear(_pages[p], 0, Width);
    }

    public void SetPixel(int x, int y, bool on = true)
    {
        if ((uint)x >= Width || (uint)y >= Height || !on) return;
        _pages[y >> 3][x] |= (byte)(1 << (y & 7));
    }

    public bool GetPixel(int x, int y)
    {
        if ((uint)x >= Width || (uint)y >= Height) return false;
        return (_pages[y >> 3][x] & (1 << (y & 7))) != 0;
    }

    public void DrawGlyph(SpacePilotLcdGlyph glyph, int x, int y)
    {
        if (glyph.Pixels == null) return;
        for (int gy = 0; gy < glyph.Height; gy++)
        {
            int yy = y + gy;
            if ((uint)yy >= Height) continue;
            for (int gx = 0; gx < glyph.Width; gx++)
            {
                if (!glyph.Pixels[gy * glyph.Width + gx]) continue;
                int xx = x + gx;
                if ((uint)xx >= Width) continue;
                _pages[yy >> 3][xx] |= (byte)(1 << (yy & 7));
            }
        }
    }

    /// <summary>Draw text with the top of its ink at yInkTop. Returns the end x.</summary>
    public int DrawText(SpacePilotLcdGlyphSet set, string text, int x, int yInkTop)
    {
        int yTop = yInkTop - set.InkTop;
        foreach (char ch in text)
        {
            var g = set.GetGlyph(ch);
            if (g == null) continue;
            DrawGlyph(g, x, yTop);
            x += g.Advance;
        }
        return x;
    }

    public SpacePilotLcdFrame Clone()
    {
        var copy = new SpacePilotLcdFrame();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(SpacePilotLcdFrame source)
    {
        for (int p = 0; p < Pages; p++)
            Buffer.BlockCopy(source._pages[p], 0, _pages[p], 0, Width);
    }
}
