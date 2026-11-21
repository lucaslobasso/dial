// Tiny append-only log (%APPDATA%\Dial\dial.log): startup facts and errors only, capped at 64 KB.
// DIAL_DEBUG=1 also logs every key edge and action.
namespace Dial;

static class Log
{
    public static readonly bool Debug = Environment.GetEnvironmentVariable("DIAL_DEBUG") == "1";
    static readonly Lock gate = new();

    public static void Write(string line)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Paths.App);
                var fi = new FileInfo(Paths.LogFile);
                if (fi.Exists && fi.Length > 64 * 1024) File.Move(Paths.LogFile, Paths.LogFile + ".old", true);
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
