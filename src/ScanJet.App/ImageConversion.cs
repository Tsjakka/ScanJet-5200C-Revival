using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ScanJet.Core;

namespace ScanJet.App;

internal static class ImageConversion
{
    /// <summary>Converts raw scanner data to a GDI+ bitmap (24-bit RGB, 8-bit gray or 1-bit).</summary>
    public static Bitmap ToBitmap(ScanImage img)
    {
        var format = img.BitsPerPixel switch
        {
            24 => PixelFormat.Format24bppRgb,
            8 => PixelFormat.Format8bppIndexed,
            1 => PixelFormat.Format1bppIndexed,
            _ => throw new NotSupportedException($"{img.BitsPerPixel} bits per pixel"),
        };
        var bmp = new Bitmap(img.Width, img.Height, format);
        bmp.SetResolution(img.Dpi, img.Dpi);

        if (format == PixelFormat.Format8bppIndexed)
        {
            var pal = bmp.Palette;
            for (int i = 0; i < 256; i++) pal.Entries[i] = Color.FromArgb(i, i, i);
            bmp.Palette = pal;
        }
        else if (format == PixelFormat.Format1bppIndexed)
        {
            var pal = bmp.Palette;
            pal.Entries[0] = img.OneIsBlack ? Color.White : Color.Black;
            pal.Entries[1] = img.OneIsBlack ? Color.Black : Color.White;
            bmp.Palette = pal;
        }

        int rowBytes = (img.Width * img.BitsPerPixel + 7) / 8;
        var data = bmp.LockBits(new Rectangle(0, 0, img.Width, img.Height), ImageLockMode.WriteOnly, format);
        try
        {
            var row = new byte[Math.Max(rowBytes, data.Stride)];
            for (int y = 0; y < img.Height; y++)
            {
                int src = y * img.BytesPerLine;
                int n = Math.Clamp(img.Data.Length - src, 0, rowBytes);
                Array.Clear(row);
                Array.Copy(img.Data, src, row, 0, n);
                if (img.BitsPerPixel == 24)
                {
                    // Scanner sends R,G,B; GDI+ stores B,G,R.
                    for (int x = 0; x + 2 < rowBytes; x += 3)
                        (row[x], row[x + 2]) = (row[x + 2], row[x]);
                }
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, rowBytes);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    /// <summary>Saves in the format implied by the extension. PNG goes through the lossless encoder in ScanJet.Core.</summary>
    public static void Save(ScanImage scan, Bitmap bitmap, string path, int jpegQuality = 90)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".png":
                scan.SavePng(path);
                break;
            case ".jpg" or ".jpeg":
                using (var p = new EncoderParameters(1))
                {
                    p.Param[0] = new EncoderParameter(Encoder.Quality, (long)jpegQuality);
                    bitmap.Save(path, Codec(ImageFormat.Jpeg), p);
                }
                break;
            case ".tif" or ".tiff":
                using (var p = new EncoderParameters(1))
                {
                    var compression = bitmap.PixelFormat == PixelFormat.Format1bppIndexed
                        ? EncoderValue.CompressionCCITT4
                        : EncoderValue.CompressionLZW;
                    p.Param[0] = new EncoderParameter(Encoder.Compression, (long)compression);
                    bitmap.Save(path, Codec(ImageFormat.Tiff), p);
                }
                break;
            case ".bmp":
                bitmap.Save(path, ImageFormat.Bmp);
                break;
            default:
                throw new NotSupportedException($"Unsupported file type '{Path.GetExtension(path)}'.");
        }
    }

    private static ImageCodecInfo Codec(ImageFormat format) =>
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == format.Guid);
}
