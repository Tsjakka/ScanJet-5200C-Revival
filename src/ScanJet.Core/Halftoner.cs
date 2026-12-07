namespace ScanJet.Core;

/// <summary>Converts an 8-bit gray scan into a 1-bit halftone image.</summary>
public static class Halftoner
{
    /// <summary>Dot spacing of <see cref="HalftonePattern.Dots"/>, in screen lines per inch (newspaper photos use 65–85).</summary>
    public const double DotsLinesPerInch = 65;

    public static ScanImage Apply(ScanImage gray, HalftonePattern pattern)
    {
        if (gray.BitsPerPixel != 8)
            throw new ArgumentException("Halftoning needs an 8-bit gray image.", nameof(gray));

        int w = gray.Width, h = gray.Height;
        int outStride = (w + 7) / 8;
        var output = new byte[outStride * h];

        switch (pattern)
        {
            case HalftonePattern.Diffusion:
                Diffuse(gray, output, outStride);
                break;
            case HalftonePattern.Dots:
                Ordered(gray, output, outStride, DotScreen(DotCellSize(gray.Dpi)));
                break;
            case HalftonePattern.Grid:
                Ordered(gray, output, outStride, Bayer8);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(pattern));
        }

        return new ScanImage
        {
            Width = w,
            Height = h,
            BytesPerLine = outStride,
            BitsPerPixel = 1,
            Dpi = gray.Dpi,
            Mode = ScanMode.Halftone,
            Data = output,
            OneIsBlack = true,
        };
    }

    private static void SetBlack(byte[] output, int stride, int x, int y) =>
        output[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));

    /// <summary>Floyd–Steinberg error diffusion, serpentine scan (avoids diagonal "worm" artefacts).</summary>
    private static void Diffuse(ScanImage gray, byte[] output, int outStride)
    {
        int w = gray.Width, h = gray.Height;
        // Errors in 1/16 units; two padded rows.
        var cur = new int[w + 2];
        var next = new int[w + 2];
        for (int y = 0; y < h; y++)
        {
            int row = y * gray.BytesPerLine;
            bool ltr = (y & 1) == 0;
            int dir = ltr ? 1 : -1;
            for (int i = 0; i < w; i++)
            {
                int x = ltr ? i : w - 1 - i;
                int v = gray.Data[row + x] + (cur[x + 1] + 8 >> 4);
                int err;
                if (v < 128)
                {
                    SetBlack(output, outStride, x, y);
                    err = v;
                }
                else
                {
                    err = v - 255;
                }
                cur[x + 1 + dir] += err * 7;
                next[x + 1 - dir] += err * 3;
                next[x + 1] += err * 5;
                next[x + 1 + dir] += err;
            }
            (cur, next) = (next, cur);
            Array.Clear(next);
        }
    }

    /// <summary>Ordered dither with a threshold matrix of values 0..n-1 (n = cells in the matrix).</summary>
    private static void Ordered(ScanImage gray, byte[] output, int outStride, int[,] matrix)
    {
        int mh = matrix.GetLength(0), mw = matrix.GetLength(1);
        int n = mh * mw;
        // Pixel is black when its darkness exceeds the cell's threshold.
        var thresholds = new int[mh, mw];
        for (int j = 0; j < mh; j++)
            for (int i = 0; i < mw; i++)
                thresholds[j, i] = (2 * matrix[j, i] + 1) * 255 / (2 * n);

        for (int y = 0; y < gray.Height; y++)
        {
            int row = y * gray.BytesPerLine;
            int j = y % mh;
            for (int x = 0; x < gray.Width; x++)
            {
                int darkness = 255 - gray.Data[row + x];
                if (darkness > thresholds[j, x % mw])
                    SetBlack(output, outStride, x, y);
            }
        }
    }

    /// <summary>Tile size (pixels, even) of a 45° screen at <see cref="DotsLinesPerInch"/>: a tile holds two dots.</summary>
    private static int DotCellSize(int dpi)
    {
        int t = (int)Math.Round(dpi / DotsLinesPerInch * Math.Sqrt(2) / 2) * 2;
        return Math.Max(4, t);
    }

    /// <summary>
    /// Clustered-dot screen at 45°: the spot function cos(x)·cos(y) has black dots growing from its maxima and
    /// white dots from its minima. Thresholds are assigned by rank so every gray level gets its share of black.
    /// </summary>
    private static int[,] DotScreen(int t)
    {
        var cells = new List<(double Spot, int X, int Y)>(t * t);
        for (int y = 0; y < t; y++)
            for (int x = 0; x < t; x++)
            {
                double a = 2 * Math.PI * (x + 0.5) / t, b = 2 * Math.PI * (y + 0.5) / t;
                cells.Add((Math.Cos(a) * Math.Cos(b), x, y));
            }
        // Highest spot value turns black first (lowest threshold).
        var ordered = cells.OrderByDescending(c => c.Spot).ThenBy(c => c.Y).ThenBy(c => c.X).ToList();
        var m = new int[t, t];
        for (int r = 0; r < ordered.Count; r++)
            m[ordered[r].Y, ordered[r].X] = r;
        return m;
    }

    private static readonly int[,] Bayer8 =
    {
        { 0, 32, 8, 40, 2, 34, 10, 42 },
        { 48, 16, 56, 24, 50, 18, 58, 26 },
        { 12, 44, 4, 36, 14, 46, 6, 38 },
        { 60, 28, 52, 20, 62, 30, 54, 22 },
        { 3, 35, 11, 43, 1, 33, 9, 41 },
        { 51, 19, 59, 27, 49, 17, 57, 25 },
        { 15, 47, 7, 39, 13, 45, 5, 37 },
        { 63, 31, 55, 23, 61, 29, 53, 21 },
    };
}
