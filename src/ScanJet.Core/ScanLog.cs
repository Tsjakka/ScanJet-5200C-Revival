namespace ScanJet.Core;

/// <summary>
/// Appends timestamped lines to %LOCALAPPDATA%\ScanJet5200C\scan.log (rotated at 2 MB).
/// Used to diagnose scanner problems after the fact.
/// </summary>
public static class ScanLog
{
    private static readonly Lock Gate = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanJet5200C", "scan.log");

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 2_000_000)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch
        {
            // logging must never break scanning
        }
    }
}
