using System.Text.Json;
using ScanJet.Core;

namespace ScanJet.App;

/// <summary>Remembers the last-used options in %APPDATA%\ScanJet5200C\settings.json.</summary>
internal sealed class AppSettings
{
    public ScanMode Mode { get; set; } = ScanMode.Color;
    public int Dpi { get; set; } = 300;
    public HalftonePattern Halftone { get; set; } = HalftonePattern.Diffusion;
    public int Brightness { get; set; }
    public int Contrast { get; set; }
    public string? LastFolder { get; set; }
    public string LastExtension { get; set; } = ".png";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScanJet5200C", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // corrupt or unreadable: start fresh
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // not critical
        }
    }
}
