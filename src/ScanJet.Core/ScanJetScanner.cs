using System.Diagnostics;
using System.Text;

namespace ScanJet.Core;

public sealed record ScanSettings
{
    public ScanMode Mode { get; init; } = ScanMode.Color;
    public int Dpi { get; init; } = 150;

    /// <summary>Scan window in 1/300 inch ("device pixels"). Null extents mean "to the edge of the glass".</summary>
    public int Left { get; init; }
    public int Top { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }

    /// <summary>Value for SCL "inverse image". Null leaves the scanner default.</summary>
    public bool? Inverse { get; init; }
    public bool? Mirror { get; init; }

    /// <summary>-127..127, null leaves the scanner default.</summary>
    public int? Brightness { get; init; }
    public int? Contrast { get; init; }

    /// <summary>
    /// Dot pattern for <see cref="ScanMode.Halftone"/>. Halftone scans are made in gray and dithered on the PC
    /// by <see cref="Halftoner"/>, because selecting a pattern on the scanner (ESC*a&lt;n&gt;J) hangs the 5200C.
    /// </summary>
    public HalftonePattern Halftone { get; init; } = HalftonePattern.Diffusion;

    /// <summary>SCL Color matrix (0 = NTSC RGB, 1 = B/W, 2 = pass-through). Null: RGB for Color scans, untouched otherwise.</summary>
    public int? Matrix { get; init; }

    /// <summary>
    /// Bytes requested per USB read while receiving image data (rounded up to 64).
    /// 4 KB is verified on hardware; 32 KB reads went together with Color scans that hung the scanner.
    /// </summary>
    public int ReadChunk { get; init; } = 4_096;
}

public sealed record ScanProgress(long BytesRead, long TotalBytes)
{
    public double Fraction => TotalBytes == 0 ? 0 : (double)BytesRead / TotalBytes;

    /// <summary>A notice for the user (e.g. an automatic retry); null for ordinary progress.</summary>
    public string? Status { get; init; }
}

/// <summary>The scanner accepted the scan but never started sending image data.</summary>
public sealed class ScanDidNotStartException(string message, Exception inner) : TimeoutException(message, inner);

public sealed record ScanGeometry(int PixelsPerLine, int BytesPerLine, int Lines);

/// <summary>Drives an HP ScanJet 5200C with SCL over USB.</summary>
public sealed class ScanJetScanner : IDisposable
{
    /// <summary>Device units: 1/300 inch.</summary>
    public const int DeviceUnitsPerInch = 300;

    private const int CommandTimeoutMs = 5_000;
    private const int DataTimeoutMs = 30_000;

    /// <summary>
    /// How long to wait for the first image data after starting a scan. Normally it arrives after 7 s
    /// (lamp warm) to about 21 s (lamp cold). Occasionally the 5200C accepts a scan but never starts it;
    /// it stays responsive, and the same scan works when repeated, so <see cref="Scan"/> then resets and
    /// retries once (with <see cref="RetryFirstDataTimeoutMs"/>).
    /// </summary>
    public int FirstDataTimeoutMs { get; set; } = 45_000;
    public int RetryFirstDataTimeoutMs { get; set; } = 60_000;
    private readonly UsbScanDevice _device;

    /// <summary>
    /// In Color the head travels past the window to align the R/G/B sensor rows. A Color window that ends
    /// at the very bottom of the glass makes the 5200C firmware hang (verified on hardware), so Color scans
    /// stop this many device units (1/300 in) short of the end. 20 (1.7 mm) is verified at 50, 300 and 600 dpi.
    /// </summary>
    public int ColorBottomMargin { get; set; } = DefaultColorBottomMargin;

    public const int DefaultColorBottomMargin = 20;

    /// <summary>Optional trace of every SCL exchange ("&gt;" sent, "&lt;" received).</summary>
    public Action<string>? Log { get; set; }

    public ScanJetScanner(UsbScanDevice device) => _device = device;

    public static ScanJetScanner OpenFirst() => new(UsbScanDevice.OpenFirst());

    public string DevicePath => _device.DevicePath;

    // ---------------------------------------------------------------- low level

    public void Send(string scl)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(scl);
        Log?.Invoke("> " + Scl.Printable(bytes));
        _device.Write(bytes, CommandTimeoutMs);
    }

    /// <summary>Sends <c>ESC * group value PARAM</c>.</summary>
    public void Set(SclControl control, int value) =>
        Send($"\u001b*{char.ToLowerInvariant(control.Group)}{value}{char.ToUpperInvariant(control.Param)}");

    public void Reset()
    {
        Send("\u001bE");
        Thread.Sleep(100);
    }

    public void ClearErrors() => Send("\u001b*oE");

    public SclReply Inquire(SclControl control, InquiryKind kind = InquiryKind.Present) => Inquire(control.Id, kind);

    public SclReply InquireParameter(int id) => Inquire(id, InquiryKind.DeviceParameter);

    public SclReply Inquire(int id, InquiryKind kind)
    {
        Send($"\u001b*s{id}{(char)kind}");

        char replyChar = kind == InquiryKind.Present ? 'p' : char.ToLowerInvariant((char)((char)kind - 1));
        byte[] prefix = Encoding.ASCII.GetBytes($"\u001b*s{id}{replyChar}");

        var received = new List<byte>(64);
        var buf = new byte[512]; // multiple of the bulk max packet size
        var sw = Stopwatch.StartNew();
        while (true)
        {
            int remaining = CommandTimeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0)
                throw new TimeoutException($"No complete reply to inquiry {id}{(char)kind}; got '{Scl.Printable(received.ToArray())}'.");
            int n = _device.Read(buf, remaining);
            received.AddRange(buf.AsSpan(0, n));

            if (TryParseReply(received, prefix, out var reply))
            {
                Log?.Invoke("< " + Scl.Printable(received.ToArray()));
                return reply!;
            }
        }
    }

    /// <summary>Parses "ESC*s{id}{c}" then 'N' or a decimal followed by 'V' (scalar) or 'W' (binary of that length).</summary>
    private static bool TryParseReply(List<byte> data, byte[] prefix, out SclReply? reply)
    {
        reply = null;
        if (data.Count < prefix.Length) return false;
        for (int i = 0; i < prefix.Length; i++)
            if (data[i] != prefix[i])
                throw new SclException($"Unexpected reply '{Scl.Printable(data.ToArray())}', expected '{Scl.Printable(prefix)}…'.");

        int pos = prefix.Length;
        if (pos >= data.Count) return false;
        if (data[pos] == (byte)'N')
        {
            reply = SclReply.Unsupported;
            return true;
        }

        bool negative = false;
        if (data[pos] == (byte)'-') { negative = true; pos++; }
        int start = pos;
        long value = 0;
        while (pos < data.Count && data[pos] is >= (byte)'0' and <= (byte)'9')
            value = value * 10 + (data[pos++] - '0');
        if (pos >= data.Count) return false; // terminator not here yet
        if (pos == start)
            throw new SclException($"Malformed reply '{Scl.Printable(data.ToArray())}'.");
        int number = (int)(negative ? -value : value);

        switch (data[pos])
        {
            case (byte)'V':
                reply = new SclReply(true, number, null);
                return true;
            case (byte)'W':
                int dataStart = pos + 1;
                if (data.Count < dataStart + number) return false;
                reply = new SclReply(true, number, data.GetRange(dataStart, number).ToArray());
                return true;
            default:
                throw new SclException($"Unexpected terminator in reply '{Scl.Printable(data.ToArray())}'.");
        }
    }

    /// <summary>Returns the scanner's pending errors (oldest first) and clears them.</summary>
    public IReadOnlyList<int> ReadAndClearErrors()
    {
        var errors = new List<int>();
        var depth = InquireParameter(Scl.ErrorStackDepth);
        if (depth.Supported && depth.Value > 0)
        {
            for (int i = 0; i < depth.Value; i++)
            {
                var e = InquireParameter(Scl.OldestError);
                if (!e.Supported || e.Value < 0) break;
                errors.Add(e.Value);
            }
            ClearErrors();
        }
        return errors;
    }

    private void ThrowOnErrors(string stage)
    {
        var errors = ReadAndClearErrors();
        if (errors.Count > 0)
            throw new SclException($"Scanner reported error(s) {stage}: " + string.Join(", ", errors.Select(e => $"{e} ({Scl.DescribeError(e)})")));
    }

    // ---------------------------------------------------------------- high level

    /// <summary>Resets the scanner, discards stale data and returns the model string (if reported).</summary>
    public string? Initialize()
    {
        Reset();
        ClearErrors();
        SclReply model;
        try
        {
            model = InquireParameter(Scl.ModelId);
        }
        catch (SclException ex)
        {
            // Stale data from an earlier, interrupted scan: discard it and try once more.
            // (Draining cancels a pending USB read, so it is only done when actually needed.)
            Log?.Invoke($"! {ex.Message} — draining and retrying");
            int drained = _device.Drain(300);
            Log?.Invoke($"! drained {drained} bytes");
            Reset();
            ClearErrors();
            model = InquireParameter(Scl.ModelId);
        }
        return model.Data is { Length: > 0 } ? Encoding.ASCII.GetString(model.Data).Trim('\0', ' ') : null;
    }

    public (int Min, int Max)? GetRange(SclControl control)
    {
        var min = Inquire(control, InquiryKind.Minimum);
        var max = Inquire(control, InquiryKind.Maximum);
        return min.Supported && max.Supported ? (min.Value, max.Value) : null;
    }

    /// <summary>
    /// Programs the scan window and mode, and returns the geometry the scanner will deliver.
    /// Follows the order the SANE hp backend uses, checking the error stack after every setting.
    /// </summary>
    public ScanGeometry Configure(ScanSettings s)
    {
        Reset();
        ClearErrors();

        var rejected = new List<string>();
        void Checked(string what, Action send)
        {
            send();
            var errors = ReadAndClearErrors();
            if (errors.Count > 0)
                rejected.Add($"{what}: " + string.Join(", ", errors.Select(e => $"{e} ({Scl.DescribeError(e)})")));
        }

        // Scan mode. SANE sends data width 8 for gray here, and inverse=1 for color.
        Checked("output data type", () => Set(Scl.OutputDataType, (int)s.Mode));
        if (s.Mode == ScanMode.Gray) Checked("data width", () => Set(Scl.DataWidth, 8));
        // Without inverse the 5200C delivers negative gray/Color data (verified on hardware).
        bool inverse = s.Inverse ?? s.Mode is ScanMode.Color or ScanMode.Gray;
        Checked("inverse image", () => Set(Scl.InverseImage, inverse ? 1 : 0));
        int? matrix = s.Matrix ?? (s.Mode == ScanMode.Color ? 0 : null);
        if (matrix is int m) Checked("Color matrix", () => Set(Scl.Matrix, m));

        // Resolution at 100% scaling.
        Checked("X scale", () => Set(Scl.XScale, 100));
        Checked("Y scale", () => Set(Scl.YScale, 100));
        Checked("X resolution", () => Set(Scl.XResolution, s.Dpi));
        Checked("Y resolution", () => Set(Scl.YResolution, s.Dpi));

        if (s.Brightness is int b) Checked("brightness", () => Set(Scl.Brightness, b));
        if (s.Contrast is int c) Checked("contrast", () => Set(Scl.Contrast, c));

        // Built-in tone map (no custom gamma).
        Checked("tone map", () => Set(Scl.ToneMap, 0));

        // Bit depth: 24 for color, 8 for gray, 1 for lineart/halftone.
        Checked("data width", () => Set(Scl.DataWidth, BitsPerPixel(s.Mode)));

        // Geometry in 1/300 inch.
        int maxW = Inquire(Scl.XExtent, InquiryKind.Maximum) is { Supported: true } mx ? mx.Value : 2550;
        int maxH = Inquire(Scl.YExtent, InquiryKind.Maximum) is { Supported: true } my ? my.Value : 3508;
        if (s.Mode == ScanMode.Color)
        {
            maxH -= ColorBottomMargin;
            if (s.Top + (s.Height ?? int.MaxValue / 2) > maxH)
                Log?.Invoke($"! Color window limited to {maxH} units from the top (bottom margin {ColorBottomMargin})");
        }
        int left = Math.Clamp(s.Left, 0, maxW - 1);
        int top = Math.Clamp(s.Top, 0, maxH - 1);
        int width = Math.Clamp(s.Width ?? maxW - left, 1, maxW - left);
        int height = Math.Clamp(s.Height ?? maxH - top, 1, maxH - top);
        Checked("X position", () => Set(Scl.XPosition, left));
        Checked("Y position", () => Set(Scl.YPosition, top));
        Checked("X extent", () => Set(Scl.XExtent, width));
        Checked("Y extent", () => Set(Scl.YExtent, height));

        Checked("mirror image", () => Set(Scl.MirrorImage, s.Mirror == true ? 1 : 0));

        if (rejected.Count > 0)
            throw new SclException("Scanner rejected settings — " + string.Join("; ", rejected));

        int ppl = InquireParameter(Scl.PixelsPerLine).Value;
        int bpl = InquireParameter(Scl.BytesPerLine).Value;
        int lines = InquireParameter(Scl.NumberOfLines).Value;
        if (ppl <= 0 || bpl <= 0 || lines <= 0)
            throw new SclException($"Scanner reported an empty scan window ({ppl} px, {bpl} bytes/line, {lines} lines).");
        return new ScanGeometry(ppl, bpl, lines);
    }

    /// <summary>
    /// Scans with the given settings. <see cref="ScanMode.Halftone"/> is scanned in gray and dithered on the PC
    /// (see <see cref="ScanSettings.Halftone"/>); the result is a 1-bit image either way.
    /// </summary>
    public ScanImage Scan(ScanSettings settings, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        if (settings.Mode == ScanMode.Halftone)
            return Halftoner.Apply(ScanWithRetry(settings with { Mode = ScanMode.Gray }, progress, ct), settings.Halftone);
        return ScanWithRetry(settings, progress, ct);
    }

    private ScanImage ScanWithRetry(ScanSettings settings, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        try
        {
            return ScanOnce(settings, progress, ct, FirstDataTimeoutMs);
        }
        catch (ScanDidNotStartException)
        {
            Log?.Invoke("! scanner did not start; it has been reset, retrying once");
            progress?.Report(new ScanProgress(0, 0) { Status = "The scanner didn't start; trying again…" });
        }
        try
        {
            return ScanOnce(settings, progress, ct, RetryFirstDataTimeoutMs);
        }
        catch (ScanDidNotStartException ex)
        {
            throw new ScanDidNotStartException(
                "The scanner didn't start scanning, even after a second try. Switch it off and on, then try again.", ex);
        }
    }

    private ScanImage ScanOnce(ScanSettings settings, IProgress<ScanProgress>? progress, CancellationToken ct, int firstDataTimeoutMs)
    {
        var geometry = Configure(settings);
        long total = (long)geometry.BytesPerLine * geometry.Lines;
        var data = new byte[total];

        Send("\u001b*f0S");
        long read = 0;
        int chunkSize = Math.Max(64, (settings.ReadChunk + 63) & ~63);
        int chunks = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            while (read < total)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(chunkSize, total - read);
                // Keep reads a multiple of the 64-byte packet size so the device never overruns our buffer.
                int request = (want + 63) & ~63;
                int n;
                if (request == want)
                {
                    n = _device.Read(data.AsSpan((int)read, want), read == 0 ? firstDataTimeoutMs : DataTimeoutMs, ct);
                }
                else
                {
                    var tmp = new byte[request];
                    n = _device.Read(tmp, read == 0 ? firstDataTimeoutMs : DataTimeoutMs, ct);
                    n = Math.Min(n, want);
                    tmp.AsSpan(0, n).CopyTo(data.AsSpan((int)read));
                }
                if (n == 0)
                {
                    // usbscan returns 0 on a zero-length packet; give the scanner a moment, then retry once.
                    Thread.Sleep(100);
                    n = _device.Read(data.AsSpan((int)read, want), DataTimeoutMs, ct);
                    if (n == 0) throw new IOException($"Scanner stopped sending data after {read} of {total} bytes.");
                }
                read += n;
                chunks++;
                if (Log is not null && (chunks <= 10 || chunks % 50 == 0 || read == total))
                    Log($"< data: {n} bytes (total {read}/{total}) at {clock.ElapsedMilliseconds} ms");
                progress?.Report(new ScanProgress(read, total));
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke($"! scan stopped after {read}/{total} bytes, {clock.ElapsedMilliseconds} ms: {ex.GetType().Name}: {ex.Message}");
            Abort();
            if (ex is TimeoutException && read == 0)
                throw new ScanDidNotStartException($"The scanner didn't start sending data within {firstDataTimeoutMs / 1000} s.", ex);
            throw;
        }

        // Return the head home and leave the scanner in a clean state.
        Reset();

        return new ScanImage
        {
            Width = geometry.PixelsPerLine,
            Height = geometry.Lines,
            BytesPerLine = geometry.BytesPerLine,
            BitsPerPixel = BitsPerPixel(settings.Mode),
            Dpi = settings.Dpi,
            Mode = settings.Mode,
            Data = data,
        };
    }

    /// <summary>Stops a scan in progress and discards buffered data.</summary>
    public void Abort()
    {
        try
        {
            Reset();          // ESC E stops the scan and parks the head
            _device.Drain(500);
            ClearErrors();
            return;
        }
        catch
        {
            // scanner not accepting commands: fall through to a pipe reset
        }
        try { _device.ResetPipes(); } catch { /* best effort */ }
        try { Reset(); _device.Drain(500); ClearErrors(); } catch { /* best effort */ }
    }

    /// <summary>Recovers a scanner that stopped responding: drains, resets the USB pipes, then sends ESC E.</summary>
    public string Recover()
    {
        int drained = _device.Drain(500);
        _device.ResetPipes();
        Reset();
        drained += _device.Drain(300);
        ClearErrors();
        return $"drained {drained} bytes, pipes reset";
    }

    public static int BitsPerPixel(ScanMode mode) => mode switch
    {
        ScanMode.Color => 24,
        ScanMode.Gray => 8,
        _ => 1,
    };

    public void Dispose() => _device.Dispose();
}
