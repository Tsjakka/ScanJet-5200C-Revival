using System.Diagnostics;
using ScanJet.Core;

namespace ScanJet.Cli;

internal static class Program
{
    private const string Usage = """
        scanjet — HP ScanJet 5200C command-line tool

          scanjet list                         List connected 5200C scanners
          scanjet probe [-v]                   Show model, errors and supported ranges
          scanjet reset [-v]                   Recover a scanner that stopped responding
          scanjet raw "<scl>" [...]         Send SCL (write \e for ESC); inquiries print the reply
          scanjet scan -o file.png [options]   Scan to PNG

        scan options:
          --mode color|gray|lineart|halftone   (default color)
          --dpi N                              (default 150)
          --area L,T,W,H                       window in inches (default: whole glass)
          --inverse 0|1   --mirror 0|1         override SCL defaults
          --brightness N  --contrast N         -127..127
          --halftone diffusion|dots|grid       dot pattern for --mode halftone (default diffusion)
          --matrix N                           Color matrix (0 RGB, 1 B/W, 2 pass-through)
          --chunk N                            USB read size in bytes (default 4096)
          --color-margin N                     Color scans stop N/300 in above the glass end (default 20)
          --first-data-timeout MS              wait for first data before the automatic retry (default 45000)
          -v                                   trace SCL traffic
        """;

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        bool verbose = args.Contains("-v");
        try
        {
            return args[0] switch
            {
                "list" => List(),
                "probe" => Probe(verbose),
                "reset" => ResetCmd(verbose),
                "raw" => Raw(args.Skip(1).Where(a => a != "-v").ToArray()),
                "scan" => ScanCmd(args.Skip(1).ToArray(), verbose),
                _ => Fail($"Unknown command '{args[0]}'.\n\n{Usage}"),
            };
        }
        catch (Exception ex) when (ex is ScannerNotFoundException or SclException or IOException or TimeoutException
                                       or System.ComponentModel.Win32Exception or ArgumentException or FormatException)
        {
            return Fail(ex.Message);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("error: " + message);
        return 1;
    }

    private static ScanJetScanner Open(bool verbose)
    {
        var scanner = ScanJetScanner.OpenFirst();
        ScanLog.Write("---- cli: " + string.Join(' ', Environment.GetCommandLineArgs().Skip(1)));
        scanner.Log = verbose
            ? line => { ScanLog.Write(line); Console.Error.WriteLine("  " + line); }
            : ScanLog.Write;
        return scanner;
    }

    private static int List()
    {
        var paths = UsbScanDevice.FindDevicePaths();
        if (paths.Count == 0)
        {
            Console.WriteLine("No HP ScanJet 5200C found.");
            var others = UsbScanDevice.FindDevicePaths(null);
            foreach (var p in others) Console.WriteLine("  other usbscan device: " + p);
            return 1;
        }
        foreach (var p in paths) Console.WriteLine(p);
        return 0;
    }

    private static int Probe(bool verbose)
    {
        using var scanner = Open(verbose);
        Console.WriteLine($"Device : {scanner.DevicePath}");
        Console.WriteLine($"Model  : {scanner.Initialize() ?? "(not reported)"}");

        var errors = scanner.ReadAndClearErrors();
        Console.WriteLine($"Errors : {(errors.Count == 0 ? "none" : string.Join(", ", errors.Select(e => $"{e} {Scl.DescribeError(e)}")))}");
        Console.WriteLine();

        Console.WriteLine($"{"Control",-26} {"Id",6} {"Present",9} {"Min",9} {"Max",9}");
        foreach (var c in Scl.AllControls)
        {
            Console.WriteLine($"{c.Name,-26} {c.Id,6} {Fmt(scanner.Inquire(c, InquiryKind.Present)),9} " +
                              $"{Fmt(scanner.Inquire(c, InquiryKind.Minimum)),9} {Fmt(scanner.Inquire(c, InquiryKind.Maximum)),9}");
        }
        Console.WriteLine();
        Console.WriteLine($"{"Parameter",-26} {"Id",6} {"Value",9}");
        foreach (var (id, name) in Scl.AllParameters)
        {
            var r = scanner.InquireParameter(id);
            string data = r.Data is null ? "" : "  \"" + Scl.Printable(r.Data) + "\"";
            Console.WriteLine($"{name,-26} {id,6} {Fmt(r),9}{data}");
        }
        return 0;
    }

    private static int ResetCmd(bool verbose)
    {
        using var scanner = Open(verbose);
        Console.WriteLine("Recover: " + scanner.Recover());
        Console.WriteLine("Model  : " + (scanner.Initialize() ?? "(not reported)"));
        return 0;
    }

    private static string Fmt(SclReply r) => r.Supported ? r.Value.ToString() : "-";

    private static int Raw(string[] commands)
    {
        using var scanner = Open(verbose: true);
        foreach (string cmd in commands)
        {
            string scl = cmd.Replace("\\e", "\u001b").Replace("ESC", "\u001b");
            // Inquiries: ESC*s<id><R|L|H|E|U>
            var m = System.Text.RegularExpressions.Regex.Match(scl, "^\u001b\\*s(\\d+)([RLHEU])$");
            if (m.Success)
            {
                var r = scanner.Inquire(int.Parse(m.Groups[1].Value), (InquiryKind)m.Groups[2].Value[0]);
                Console.WriteLine(r.Supported ? $"= {r.Value}" + (r.Data is null ? "" : $"  \"{Scl.Printable(r.Data)}\"") : "= unsupported");
            }
            else
            {
                scanner.Send(scl);
            }
        }
        return 0;
    }

    private static int ScanCmd(string[] args, bool verbose)
    {
        string? output = null;
        int? colorMargin = null;
        int? firstDataTimeout = null;
        var s = new ScanSettings();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}.");
            switch (args[i])
            {
                case "-o": output = Next(); break;
                case "--mode": s = s with { Mode = Enum.Parse<ScanMode>(Next(), ignoreCase: true) }; break;
                case "--dpi": s = s with { Dpi = int.Parse(Next()) }; break;
                case "--inverse": s = s with { Inverse = Next() == "1" }; break;
                case "--mirror": s = s with { Mirror = Next() == "1" }; break;
                case "--brightness": s = s with { Brightness = int.Parse(Next()) }; break;
                case "--contrast": s = s with { Contrast = int.Parse(Next()) }; break;
                case "--halftone": s = s with { Halftone = Enum.Parse<HalftonePattern>(Next(), ignoreCase: true) }; break;
                case "--matrix": s = s with { Matrix = int.Parse(Next()) }; break;
                case "--chunk": s = s with { ReadChunk = int.Parse(Next()) }; break;
                case "--color-margin": colorMargin = int.Parse(Next()); break;
                case "--first-data-timeout": firstDataTimeout = int.Parse(Next()); break;
                case "--area":
                    var p = Next().Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    if (p.Length != 4) throw new ArgumentException("--area needs L,T,W,H in inches.");
                    int U(double inches) => (int)Math.Round(inches * ScanJetScanner.DeviceUnitsPerInch);
                    s = s with { Left = U(p[0]), Top = U(p[1]), Width = U(p[2]), Height = U(p[3]) };
                    break;
                case "-v": break;
                default: throw new ArgumentException($"Unknown option '{args[i]}'.");
            }
        }
        if (output is null) throw new ArgumentException("Specify an output file with -o.");

        using var scanner = Open(verbose);
        if (colorMargin is int cm) scanner.ColorBottomMargin = cm;
        if (firstDataTimeout is int fdt) scanner.FirstDataTimeoutMs = fdt;
        scanner.Initialize();
        var sw = Stopwatch.StartNew();
        int lastPct = -1;
        var image = scanner.Scan(s, new SyncProgress(p =>
        {
            if (p.Status is not null) { Console.WriteLine($"\n{p.Status}"); lastPct = -1; return; }
            int pct = (int)(p.Fraction * 100);
            if (pct != lastPct) { lastPct = pct; Console.Write($"\rScanning… {pct,3}%  ({p.BytesRead:N0} / {p.TotalBytes:N0} bytes)"); }
        }));
        Console.WriteLine();
        image.SavePng(output);

        long sum = 0;
        foreach (byte b in image.Data) sum += b;
        Console.WriteLine($"{image.Width} x {image.Height} px, {image.BitsPerPixel} bpp, {image.BytesPerLine} bytes/line, " +
                          $"mean byte {sum / (double)Math.Max(1, image.Data.Length):F1}, {sw.Elapsed.TotalSeconds:F1} s → {Path.GetFullPath(output)}");
        return 0;
    }

    private sealed class SyncProgress(Action<ScanProgress> action) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => action(value);
    }
}
