namespace ScanJet.Core;

public enum ScanMode
{
    /// <summary>1 bit per pixel.</summary>
    Lineart = 0,
    /// <summary>1 bit per pixel, dithered.</summary>
    Halftone = 3,
    /// <summary>8 bits per pixel.</summary>
    Gray = 4,
    /// <summary>24 bits per pixel, RGB.</summary>
    Color = 5,
}

/// <summary>
/// How <see cref="ScanMode.Halftone"/> turns gray into black and white dots. Done on the PC (see <see cref="Halftoner"/>):
/// selecting the scanner's own patterns (SCL dither, ESC*a&lt;n&gt;J) hangs the 5200C firmware.
/// </summary>
public enum HalftonePattern
{
    /// <summary>Floyd–Steinberg error diffusion: finest detail, no visible pattern.</summary>
    Diffusion,
    /// <summary>Round dots on a 45° screen, like a printed newspaper photo.</summary>
    Dots,
    /// <summary>8×8 Bayer ordered dither: a regular fine cross-hatch.</summary>
    Grid,
}

/// <summary>Raw image data as delivered by the scanner, one row every <see cref="BytesPerLine"/> bytes.</summary>
public sealed class ScanImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int BytesPerLine { get; init; }
    public required int BitsPerPixel { get; init; }
    public required int Dpi { get; init; }
    public required ScanMode Mode { get; init; }
    public required byte[] Data { get; init; }

    /// <summary>For 1-bit images: true when a set bit means black (SCL convention).</summary>
    public bool OneIsBlack { get; init; } = true;

    public void SavePng(string path)
    {
        using var fs = File.Create(path);
        PngWriter.Write(fs, this);
    }
}
