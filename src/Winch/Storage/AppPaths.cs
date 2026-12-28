using System.IO;

namespace Winch.Storage;

public static class AppPaths
{
    public static string RootDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Winch");

    public static string SettingsFile => Path.Combine(RootDir, "settings.json");
    public static string ClipboardDbFile => Path.Combine(RootDir, "clipboard.db");
    public static string ClipboardImagesDir => Path.Combine(RootDir, "clipboard_images");
    public static string LyricsCacheDir => Path.Combine(RootDir, "lyrics_cache");
    public static string DropperDir => Path.Combine(RootDir, "dropper");
    public static string VoiceModelsDir => Path.Combine(RootDir, "models");

    static AppPaths()
    {
        try
        {
            string legacyRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindowsAssistiveTouch");
            if (!Directory.Exists(legacyRoot)) return;

            Directory.CreateDirectory(RootDir);
            string legacyModel = Path.Combine(legacyRoot, "vosk_models", "ggml-tiny.bin");
            string newModel = Path.Combine(VoiceModelsDir, "ggml-tiny.bin");
            if (File.Exists(legacyModel) && !File.Exists(newModel))
            {
                Directory.CreateDirectory(VoiceModelsDir);
                File.Copy(legacyModel, newModel, overwrite: false);
            }

            string legacySettings = Path.Combine(legacyRoot, "settings.json");
            if (File.Exists(legacySettings) && !File.Exists(SettingsFile))
            {
                File.Copy(legacySettings, SettingsFile, overwrite: false);
            }
        }
        catch { }
    }
}
