namespace SideDeck.Display;

/// <summary>
/// A log next to the settings file, because a full-screen panel with no console cannot say what went wrong: "the window
/// is black" is otherwise the only symptom a user has. Every line carries the time so a slow WebView2 start, a missing
/// agent and a renderer crash can be told apart afterwards.
/// </summary>
public static class Log
{
    static readonly object Gate = new();

    public static string File => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDeck", "display.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                var info = new FileInfo(File);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    // one rotation is enough: the previous run is still there if the current one is uninteresting
                    var old = File + ".1";
                    if (System.IO.File.Exists(old)) System.IO.File.Delete(old);
                    System.IO.File.Move(File, old);
                }
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
        }
        catch (Exception) { /* logging must never be the reason the panel fails */ }
    }

    public static void Error(string message, Exception ex) => Write($"{message}: {ex.GetType().Name}: {ex.Message}");
}
