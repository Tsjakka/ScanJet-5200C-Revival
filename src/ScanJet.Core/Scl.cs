namespace ScanJet.Core;

/// <summary>
/// HP SCL (Scanner Control Language) codes, as used by the SANE "hp" backend.
/// A control has a numeric id plus a group and parameter character:
/// setting it sends <c>ESC * group value PARAM</c>, e.g. <c>ESC*a300R</c>.
/// Inquiries send <c>ESC*s id K</c> where K is R (present), L (min), H (max), E (device parameter) or U (upload).
/// </summary>
public static class Scl
{
    public const byte Esc = 0x1B;

    public static readonly SclControl XScale = new(10310, 'a', 'E', "X scale");
    public static readonly SclControl YScale = new(10311, 'a', 'F', "Y scale");
    public static readonly SclControl DownloadType = new(10309, 'a', 'D', "Download type");
    public static readonly SclControl DataWidth = new(10312, 'a', 'G', "Data width (bits/pixel)");
    public static readonly SclControl InverseImage = new(10314, 'a', 'I', "Inverse image");
    public static readonly SclControl Dither = new(10315, 'a', 'J', "Dither pattern");
    public static readonly SclControl Contrast = new(10316, 'a', 'K', "Contrast");
    public static readonly SclControl Brightness = new(10317, 'a', 'L', "Brightness");
    public static readonly SclControl MirrorImage = new(10318, 'a', 'M', "Mirror image");
    public static readonly SclControl XResolution = new(10323, 'a', 'R', "X resolution");
    public static readonly SclControl YResolution = new(10324, 'a', 'S', "Y resolution");
    public static readonly SclControl OutputDataType = new(10325, 'a', 'T', "Output data type (mode)");
    public static readonly SclControl DownloadLength = new(10328, 'a', 'W', "Download length");
    public static readonly SclControl Media = new(10469, 'f', 'D', "Media");
    public static readonly SclControl Speed = new(10950, 'u', 'E', "Scan speed");
    public static readonly SclControl Filter = new(10951, 'u', 'F', "Smoothing filter");
    public static readonly SclControl XpaDisable = new(10953, 'u', 'H', "XPA disable");
    public static readonly SclControl ToneMap = new(10956, 'u', 'K', "Tone map");
    public static readonly SclControl Matrix = new(10965, 'u', 'T', "Color matrix");
    public static readonly SclControl XExtent =new(10481, 'f', 'P', "X extent");
    public static readonly SclControl YExtent = new(10482, 'f', 'Q', "Y extent");
    public static readonly SclControl XPosition = new(10489, 'f', 'X', "X position");
    public static readonly SclControl YPosition = new(10490, 'f', 'Y', "Y position");

    public static readonly IReadOnlyList<SclControl> AllControls =
    [
        XResolution, YResolution, XPosition, YPosition, XExtent, YExtent, OutputDataType, DataWidth,
        InverseImage, MirrorImage, Dither, Contrast, Brightness, XScale, YScale, Media,
        Speed, Filter, XpaDisable, ToneMap, Matrix,
    ];

    // Device parameters (inquire with 'E').
    public const int AdfCapability = 24;
    public const int AdfBin = 25;
    public const int ModelId = 31;          // SCL_HP_MODEL_16; 5200C answers with a binary string
    public const int ErrorStackDepth = 257;
    public const int CurrentError = 259;
    public const int OldestError = 261;
    public const int PixelsPerLine = 1024;
    public const int BytesPerLine = 1025;
    public const int NumberOfLines = 1026;
    public const int AdfReady = 1027;
    public const int FrontButton = 1044;

    public static readonly IReadOnlyList<(int Id, string Name)> AllParameters =
    [
        (ModelId, "Model id"), (ErrorStackDepth, "Error stack depth"), (CurrentError, "Current error"),
        (OldestError, "Oldest error"), (PixelsPerLine, "Pixels per line"), (BytesPerLine, "Bytes per line"),
        (NumberOfLines, "Number of lines"), (AdfCapability, "ADF capability"), (AdfReady, "ADF ready"),
        (FrontButton, "Front button"),
    ];

    public static string DescribeError(int code) => code switch
    {
        0 => "Command format error",
        1 => "Unrecognized command",
        2 => "Parameter error",
        3 => "Illegal window",
        4 => "Scaling error",
        5 => "Dither ID error",
        6 => "Tone map ID error",
        7 => "Lamp error",
        8 => "Matrix ID error",
        9 => "Cal strip param error",
        10 => "Gross calibration error",
        1024 => "ADF paper jam",
        1025 => "Home position missing",
        1026 => "Paper not loaded",
        _ => $"Unknown error {code}",
    };

    /// <summary>Renders SCL bytes readably, e.g. "ESC*s10323p300V".</summary>
    public static string Printable(ReadOnlySpan<byte> bytes)
    {
        var sb = new System.Text.StringBuilder();
        foreach (byte b in bytes)
        {
            if (b == Esc) sb.Append("ESC");
            else if (b is >= 0x20 and < 0x7F) sb.Append((char)b);
            else sb.Append($"<{b:X2}>");
        }
        return sb.ToString();
    }
}

public sealed record SclControl(int Id, char Group, char Param, string Name);

public enum InquiryKind
{
    Present = 'R',
    Minimum = 'L',
    Maximum = 'H',
    DeviceParameter = 'E',
    Upload = 'U',
}

/// <summary>A reply to an SCL inquiry: a number, optionally followed by binary data, or "unsupported" ('N').</summary>
public sealed record SclReply(bool Supported, int Value, byte[]? Data)
{
    public static readonly SclReply Unsupported = new(false, 0, null);
}

public sealed class SclException(string message) : Exception(message);
