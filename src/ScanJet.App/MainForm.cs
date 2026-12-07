using System.Diagnostics;
using ScanJet.Core;

namespace ScanJet.App;

internal sealed class MainForm : Form
{
    private const int PreviewDpi = 50;
    private static readonly int[] Resolutions = [75, 100, 150, 200, 300, 400, 600, 1200];

    private sealed record ModeItem(ScanMode Mode, string Text)
    {
        public override string ToString() => Text;
    }

    private static readonly ModeItem[] Modes =
    [
        new(ScanMode.Color, "Color"),
        new(ScanMode.Gray, "Grayscale"),
        new(ScanMode.Lineart, "Black & white"),
        new(ScanMode.Halftone, "Black & white (halftone)"),
    ];

    private sealed record PatternItem(HalftonePattern Pattern, string Text)
    {
        public override string ToString() => Text;
    }

    private static readonly PatternItem[] Patterns =
    [
        new(HalftonePattern.Diffusion, "Smooth (error diffusion)"),
        new(HalftonePattern.Dots, "Newspaper dots"),
        new(HalftonePattern.Grid, "Fine grid"),
    ];

    private readonly AppSettings _settings = AppSettings.Load();

    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly Label _patternCaption = new() { Text = "Halftone pattern", AutoSize = true, Margin = new Padding(3, 10, 3, 2) };
    private readonly ComboBox _pattern = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly ComboBox _dpi = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly NumericUpDown _brightness = new() { Minimum = -127, Maximum = 127, Width = 220 };
    private readonly NumericUpDown _contrast = new() { Minimum = -127, Maximum = 127, Width = 220 };
    private readonly Label _areaLabel = new() { AutoSize = true, MaximumSize = new Size(220, 0) };
    private readonly Label _sizeLabel = new() { AutoSize = true, MaximumSize = new Size(220, 0), ForeColor = SystemColors.GrayText };
    private readonly Button _wholeGlass = new() { Text = "Use whole glass", Width = 220, Height = 28 };
    private readonly Button _previewButton = new() { Text = "&Preview", Width = 220, Height = 34 };
    private readonly Button _scanButton = new() { Text = "&Scan", Width = 220, Height = 40, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly Button _cancelButton = new() { Text = "Cancel", Width = 220, Height = 30, Enabled = false };
    private readonly Button _saveButton = new() { Text = "Save &as…", Width = 220, Height = 30, Enabled = false };
    private readonly Button _copyButton = new() { Text = "&Copy to clipboard", Width = 220, Height = 30, Enabled = false };

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _previewPage = new("Preview");
    private readonly TabPage _resultPage = new("Scanned image");
    private readonly PreviewBox _preview = new() { Dock = DockStyle.Fill };
    private readonly PictureBox _result = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = SystemColors.AppWorkspace };

    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft, Text = "Ready" };
    private readonly ToolStripProgressBar _progress = new() { Maximum = 1000, Visible = false, Width = 200 };

    private CancellationTokenSource? _cts;
    private bool _closeRequested;
    private ScanImage? _lastScan;
    /// <summary>The gray scan behind the last halftone result, so a different pattern can be applied without rescanning.</summary>
    private ScanImage? _lastGray;
    private Bitmap? _lastBitmap;
    private Bitmap? _previewBitmap;

    public MainForm()
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        SuspendLayout();

        Text = "ScanJet 5200C Revival";
        using (var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("ScanJet.ico"))
            if (iconStream is not null) Icon = new Icon(iconStream);
        MinimumSize = new Size(760, 600);
        Size = new Size(1000, 860);
        StartPosition = FormStartPosition.CenterScreen;
        Font = SystemFonts.MessageBoxFont ?? Font;

        // ---- options panel
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            Width = 250,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(12, 10, 8, 10),
        };
        Control Caption(string text, int top = 10) => new Label { Text = text, AutoSize = true, Margin = new Padding(3, top, 3, 2) };
        Control Gap(int h) => new Panel { Height = h, Width = 1, Margin = Padding.Empty };

        _mode.Items.AddRange(Modes);
        _pattern.Items.AddRange(Patterns);
        foreach (int r in Resolutions) _dpi.Items.Add($"{r} dpi");

        panel.Controls.AddRange(
        [
            Caption("Mode", 0), _mode,
            _patternCaption, _pattern,
            Caption("Resolution"), _dpi,
            Caption("Brightness"), _brightness,
            Caption("Contrast"), _contrast,
            Caption("Scan area"), _areaLabel, _wholeGlass,
            Gap(6), _sizeLabel,
            Gap(16), _previewButton, _scanButton, _cancelButton,
            Gap(16), _saveButton, _copyButton,
        ]);

        _previewPage.Controls.Add(_preview);
        _resultPage.Controls.Add(_result);
        _tabs.TabPages.Add(_previewPage);
        _tabs.TabPages.Add(_resultPage);

        var statusStrip = new StatusStrip();
        statusStrip.Items.Add(_status);
        statusStrip.Items.Add(_progress);

        Controls.Add(_tabs);
        Controls.Add(panel);
        Controls.Add(statusStrip);

        // ---- state
        _mode.SelectedItem = Modes.FirstOrDefault(m => m.Mode == _settings.Mode) ?? Modes[0];
        _pattern.SelectedItem = Patterns.FirstOrDefault(p => p.Pattern == _settings.Halftone) ?? Patterns[0];
        int dpiIndex = Array.IndexOf(Resolutions, _settings.Dpi);
        _dpi.SelectedIndex = dpiIndex >= 0 ? dpiIndex : Array.IndexOf(Resolutions, 300);
        _brightness.Value = Math.Clamp(_settings.Brightness, -127, 127);
        _contrast.Value = Math.Clamp(_settings.Contrast, -127, 127);

        // ---- events
        _mode.SelectedIndexChanged += (_, _) => UpdateInfo();
        _pattern.SelectedIndexChanged += async (_, _) => await ReapplyPatternAsync();
        _dpi.SelectedIndexChanged += (_, _) => UpdateInfo();
        _preview.SelectionChanged += (_, _) => UpdateInfo();
        _wholeGlass.Click += (_, _) => _preview.Selection = null;
        _previewButton.Click += async (_, _) => await RunScanAsync(preview: true);
        _scanButton.Click += async (_, _) => await RunScanAsync(preview: false);
        _cancelButton.Click += (_, _) => { _cts?.Cancel(); _status.Text = "Cancelling…"; };
        _saveButton.Click += (_, _) => SaveResult();
        _copyButton.Click += (_, _) => { if (_lastBitmap is not null) Clipboard.SetImage(_lastBitmap); _status.Text = "Copied to clipboard."; };

        ResumeLayout(true);
        UpdateInfo();
    }

    private ScanMode SelectedMode => ((ModeItem)_mode.SelectedItem!).Mode;
    private HalftonePattern SelectedPattern => ((PatternItem)_pattern.SelectedItem!).Pattern;
    private int SelectedDpi => Resolutions[_dpi.SelectedIndex];
    /// <summary>The area that will actually be scanned (Color scans stop slightly short of the glass end).</summary>
    private Rectangle SelectedArea
    {
        get
        {
            var a = _preview.Selection ?? new Rectangle(0, 0, PreviewBox.GlassWidth, PreviewBox.GlassHeight);
            if (SelectedMode == ScanMode.Color)
            {
                int maxBottom = PreviewBox.GlassHeight - ScanJetScanner.DefaultColorBottomMargin;
                a.Y = Math.Min(a.Y, maxBottom - 1);
                a.Height = Math.Min(a.Height, maxBottom - a.Y);
            }
            return a;
        }
    }

    private void UpdateInfo()
    {
        _patternCaption.Visible = _pattern.Visible = SelectedMode == ScanMode.Halftone;
        var a = SelectedArea;
        const double perInch = ScanJetScanner.DeviceUnitsPerInch;
        _areaLabel.Text = $"{a.Width / perInch:0.00} × {a.Height / perInch:0.00} in ({a.Width / perInch * 25.4:0} × {a.Height / perInch * 25.4:0} mm)"
                          + (_preview.Selection is null ? "\nWhole glass" : $"\nat {a.X / perInch:0.00}, {a.Y / perInch:0.00} in");
        int dpi = SelectedDpi;
        long w = (long)a.Width * dpi / ScanJetScanner.DeviceUnitsPerInch;
        long h = (long)a.Height * dpi / ScanJetScanner.DeviceUnitsPerInch;
        long bytes = w * h * ScanJetScanner.BitsPerPixel(SelectedMode) / 8;
        _sizeLabel.Text = $"Image: {w:N0} × {h:N0} pixels, {FormatBytes(bytes)} uncompressed";
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} bytes",
    };

    private ScanSettings BuildSettings(bool preview)
    {
        if (preview)
        {
            // Quick full-glass preview: Color for Color scans, gray otherwise.
            return new ScanSettings
            {
                Mode = SelectedMode == ScanMode.Color ? ScanMode.Color : ScanMode.Gray,
                Dpi = PreviewDpi,
                Brightness = (int)_brightness.Value,
                Contrast = (int)_contrast.Value,
            };
        }
        var a = SelectedArea;
        return new ScanSettings
        {
            Mode = SelectedMode,
            Dpi = SelectedDpi,
            Left = a.X,
            Top = a.Y,
            Width = a.Width,
            Height = a.Height,
            Brightness = (int)_brightness.Value,
            Contrast = (int)_contrast.Value,
            Halftone = SelectedPattern,
        };
    }

    private async Task RunScanAsync(bool preview)
    {
        if (_cts is not null) return;
        var settings = BuildSettings(preview);
        RememberSettings();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        SetBusy(true);
        _status.Text = "Warming up the lamp…";
        _progress.Value = 0;
        var sw = Stopwatch.StartNew();
        var progress = new Progress<ScanProgress>(p =>
        {
            if (token.IsCancellationRequested) return;
            if (p.Status is not null)
            {
                _progress.Value = 0;
                _status.Text = p.Status;
                return;
            }
            _progress.Value = (int)(p.Fraction * 1000);
            _status.Text = $"{(preview ? "Previewing" : "Scanning")}… {p.Fraction:P0}";
        });

        try
        {
            // Halftone: scan gray here and dither on the PC, keeping the gray scan so the pattern can be changed afterwards.
            bool halftone = settings.Mode == ScanMode.Halftone;
            var pattern = settings.Halftone;
            var (image, gray) = await Task.Run(() =>
            {
                using var scanner = ScanJetScanner.OpenFirst();
                ScanLog.Write($"---- app {(preview ? "preview" : "scan")}: {settings}");
                scanner.Log = ScanLog.Write;
                scanner.Initialize();
                if (!halftone) return (scanner.Scan(settings, progress, token), (ScanImage?)null);
                var g = scanner.Scan(settings with { Mode = ScanMode.Gray }, progress, token);
                return (Halftoner.Apply(g, pattern), g);
            }, token);

            var bitmap = ImageConversion.ToBitmap(image);
            if (preview)
            {
                _previewBitmap?.Dispose();
                _previewBitmap = bitmap;
                _preview.Image = bitmap;
                _tabs.SelectedTab = _previewPage;
                _status.Text = $"Preview ready ({sw.Elapsed.TotalSeconds:0} s). Drag on the preview to choose an area, then click Scan.";
            }
            else
            {
                _lastGray = gray;
                ShowResult(image, bitmap);
                _status.Text = $"Scanned {image.Width:N0} × {image.Height:N0} pixels at {image.Dpi} dpi in {sw.Elapsed.TotalSeconds:0} s.";
            }
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Cancelled.";
        }
        catch (Exception ex)
        {
            ScanLog.Write($"! app error: {ex}");
            _status.Text = "Scan failed: " + ex.Message;
            if (!_closeRequested)
            {
                string hint = ex is ScannerNotFoundException ? "" :
                    "\n\nIf the scanner keeps failing, switch it off and on again.";
                MessageBox.Show(this, ex.Message + hint, "Scan failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            if (_closeRequested) BeginInvoke(Close);
        }
    }

    private void ShowResult(ScanImage image, Bitmap bitmap)
    {
        _result.Image = bitmap;
        _lastBitmap?.Dispose();
        _lastBitmap = bitmap;
        _lastScan = image;
        _tabs.SelectedTab = _resultPage;
    }

    /// <summary>Applies the newly chosen halftone pattern to the last halftone scan, without rescanning.</summary>
    private async Task ReapplyPatternAsync()
    {
        _settings.Halftone = SelectedPattern;
        if (_lastGray is not { } gray || _cts is not null) return;
        var pattern = SelectedPattern;
        _pattern.Enabled = false;
        try
        {
            var image = await Task.Run(() => Halftoner.Apply(gray, pattern));
            if (_lastGray != gray) return; // a new scan arrived meanwhile
            ShowResult(image, ImageConversion.ToBitmap(image));
            _status.Text = $"Halftone pattern changed to {_pattern.Text.ToLowerInvariant()}.";
        }
        finally
        {
            _pattern.Enabled = _cts is null;
        }
    }

    private void SetBusy(bool busy)
    {
        _previewButton.Enabled = !busy;
        _scanButton.Enabled = !busy;
        _cancelButton.Enabled = busy;
        _mode.Enabled = _pattern.Enabled = _dpi.Enabled = _brightness.Enabled = _contrast.Enabled = _wholeGlass.Enabled = !busy;
        _preview.Enabled = !busy;
        _saveButton.Enabled = _copyButton.Enabled = !busy && _lastBitmap is not null;
        _progress.Visible = busy;
        UseWaitCursor = false;
    }

    private void SaveResult()
    {
        if (_lastScan is null || _lastBitmap is null) return;
        string[] extensions = [".png", ".jpg", ".tif", ".bmp"];
        using var dialog = new SaveFileDialog
        {
            Title = "Save scan",
            Filter = "PNG image (*.png)|*.png|JPEG image (*.jpg)|*.jpg|TIFF image (*.tif)|*.tif|Bitmap (*.bmp)|*.bmp",
            FilterIndex = Math.Max(0, Array.IndexOf(extensions, _settings.LastExtension)) + 1,
            FileName = $"Scan {DateTime.Now:yyyy-MM-dd HHmmss}",
            InitialDirectory = Directory.Exists(_settings.LastFolder)
                ? _settings.LastFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            string path = dialog.FileName;
            if (!extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                path += extensions[dialog.FilterIndex - 1];
            ImageConversion.Save(_lastScan, _lastBitmap, path);
            _settings.LastFolder = Path.GetDirectoryName(path);
            _settings.LastExtension = Path.GetExtension(path).ToLowerInvariant() is ".jpeg" ? ".jpg" : Path.GetExtension(path).ToLowerInvariant();
            _settings.Save();
            _status.Text = $"Saved {path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RememberSettings()
    {
        _settings.Mode = SelectedMode;
        _settings.Dpi = SelectedDpi;
        _settings.Halftone = SelectedPattern;
        _settings.Brightness = (int)_brightness.Value;
        _settings.Contrast = (int)_contrast.Value;
        _settings.Save();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_cts is not null)
        {
            // Let the scan stop cleanly (head parked, USB drained) before closing.
            _closeRequested = true;
            _cts.Cancel();
            _status.Text = "Stopping the scan before closing…";
            e.Cancel = true;
            return;
        }
        RememberSettings();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _lastBitmap?.Dispose();
            _previewBitmap?.Dispose();
            _cts?.Dispose();
        }
        base.Dispose(disposing);
    }
}
