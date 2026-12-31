using System.Text;

namespace HarpeBattery.Plugin;

internal sealed class FileLogger
{
    private const long MaxLogSizeBytes = 1024 * 1024; // 1 MB cap
    private readonly string _logPath;
    private readonly object _lock = new();

    public FileLogger(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);
        _logPath = Path.Combine(logDirectory, "plugin.log");
    }

    public string LogPath => _logPath;

    public void Log(string message)
    {
        try
        {
            lock (_lock)
            {
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length > MaxLogSizeBytes)
                {
                    string rotated = _logPath + ".old";
                    if (File.Exists(rotated))
                    {
                        File.Delete(rotated);
                    }

                    File.Move(_logPath, rotated);
                }

                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
                File.AppendAllText(_logPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Never crash the plugin due to logging I/O issues.
        }
    }
}
