using System.IO;

namespace WindowsAssistiveTouch.Storage;

public static class AppPaths
{
    public static string RootDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WindowsAssistiveTouch");

    public static string SettingsFile => Path.Combine(RootDir, "settings.json");
    public static string ClipboardDbFile => Path.Combine(RootDir, "clipboard.db");
    public static string LyricsCacheDir => Path.Combine(RootDir, "lyrics_cache");
    public static string DropShelfDir => Path.Combine(RootDir, "dropshelf");
    public static string VoskModelsDir => Path.Combine(RootDir, "vosk_models");
}
