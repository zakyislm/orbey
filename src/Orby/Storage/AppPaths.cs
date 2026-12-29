using System.IO;

namespace Orby.Storage;

public static class AppPaths
{
    public static string RootDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Orby");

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
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string legacyWinch = Path.Combine(localAppData, "Winch");
            if (Directory.Exists(legacyWinch) && !Directory.Exists(RootDir))
            {
                Directory.Move(legacyWinch, RootDir);
                return;
            }

            if (Directory.Exists(legacyWinch))
            {
                Directory.CreateDirectory(RootDir);
                foreach (string file in Directory.GetFiles(legacyWinch))
                {
                    CopyIfMissing(file, Path.Combine(RootDir, Path.GetFileName(file)));
                }
                CopyDirIfMissing(Path.Combine(legacyWinch, "models"), VoiceModelsDir);
                CopyDirIfMissing(Path.Combine(legacyWinch, "clipboard_images"), ClipboardImagesDir);
                CopyDirIfMissing(Path.Combine(legacyWinch, "dropper"), DropperDir);
                CopyDirIfMissing(Path.Combine(legacyWinch, "lyrics_cache"), LyricsCacheDir);
            }
        }
        catch { }
    }

    private static void CopyIfMissing(string src, string dst)
    {
        if (File.Exists(src) && !File.Exists(dst))
        {
            File.Copy(src, dst, overwrite: false);
        }
    }

    private static void CopyDirIfMissing(string srcDir, string dstDir)
    {
        if (!Directory.Exists(srcDir)) return;
        Directory.CreateDirectory(dstDir);
        foreach (string file in Directory.GetFiles(srcDir))
        {
            string dst = Path.Combine(dstDir, Path.GetFileName(file));
            if (!File.Exists(dst)) File.Copy(file, dst, overwrite: false);
        }
    }
}
