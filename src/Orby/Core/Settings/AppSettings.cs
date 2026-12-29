using System.IO;

namespace Orby.Core.Settings;

public enum ThemeMode { System, Dark, Light }

public sealed class ScreenshotSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notification { get; set; } = true;
    public string DefaultType { get; set; } = "Rectangle"; // Rectangle, Fullscreen, Free Form, Full Page
    public string SaveLocation { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Captures");
}

public sealed class ClipboardSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notification { get; set; } = true;
    public int HistoryLimit { get; set; } = 10; // 5, 10, 15, 20
    public bool SafePasteConfirmation { get; set; } = true;
    public bool CloseAfterPaste { get; set; } = false;
    public int MaxFileSizeMb { get; set; } = 0; // 0 = No limit; or 5, 25, 100, 500
    public bool KeepAfterShutdown { get; set; } = true;
}

public sealed class PerformanceSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notification { get; set; } = false;
    public int RefreshIntervalSec { get; set; } = 0; // 0 = 0.5s, 1, 2, 5
    public string InternetSpeedUnit { get; set; } = "Mbps"; // Mbps, MBps
    public bool AutoPing { get; set; } = true;
    public string PingHost { get; set; } = "1.1.1.1";
    public bool ShowMemory { get; set; } = true;
    public bool ShowGraphics { get; set; } = true;
    public bool ShowProcessor { get; set; } = true;
    public bool ShowInternet { get; set; } = true;
    public bool ShowDisk { get; set; } = true;
    public bool ShowTopApplication { get; set; } = true;
}

public sealed class DropperSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notification { get; set; } = true;
    public bool DragDetector { get; set; } = true;
    public string AllowedFileTypes { get; set; } = "All Files"; // All Files, Custom
    public int MaxFileSizeMb { get; set; } = 5; // 1, 5, 10
    public int MaxHeldFiles { get; set; } = 5; // 1, 3, 5, 8
    public bool KeepAfterShutdown { get; set; } = true;
}

public sealed class VoiceToTextSettings
{
    public bool Enabled { get; set; } = false;
    public bool Notification { get; set; } = true;
    public string Language { get; set; } = "Auto"; // Auto, Indonesia, English
    public string ModelQuality { get; set; } = "Accurate"; // Fast, Balanced, Accurate
    public string MicrophoneDevice { get; set; } = "All active"; // "All active" or specific device name
}

public sealed class ScreenRecordSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notification { get; set; } = true;
    public string SaveLocation { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Recordings");
    public string FpsMode { get; set; } = "Device Default"; // Device Default, 30, 60
    public string CompressionQuality { get; set; } = "Medium"; // Low, Medium, High
    public bool RecordSystemAudio { get; set; } = true;
    public bool RecordMicrophone { get; set; } = false;
}

public sealed class ZoomSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notification { get; set; } = false;
}

public sealed class LyricsSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notification { get; set; } = false;
    public string VolumeSliderMode { get; set; } = "Active App"; // System, Active App
    public bool DisplayLyrics { get; set; } = true;
    public bool DisplayIcons { get; set; } = true;
    public bool DisplayAudioLength { get; set; } = true;
    public bool DisplaySlider { get; set; } = true;
    public bool DisplayArtist { get; set; } = true;
    public bool DisplayPlaybackControls { get; set; } = true;
    public bool LockPositionClickThrough { get; set; } = false;
}

public sealed class AppSettings
{
    // Appearance & Floating Orb
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;
    public string SurfaceStyle { get; set; } = "Glass"; // Glass, Solid
    public double GlassBlur { get; set; } = 0.0; // 0.0 (Clear) -> 1.0 (Blur)
    public string SolidColorHex { get; set; } = "#18181D";
    public double SolidOpacity { get; set; } = 0.92; // 0.20 -> 1.0
    public int OrbSize { get; set; } = 48;
    public string OrbColorHex { get; set; } = "#FFFFFF";
    public double IdleOpacity { get; set; } = 0.70; // 0.30..1.0
    public bool SnapToEdge { get; set; } = false;
    public double OrbLeft { get; set; } = -1;
    public double OrbTop { get; set; } = -1;

    // Master System
    public bool EnableOrby { get; set; } = true;
    public bool MasterNotifications { get; set; } = true;
    public bool AutoStart { get; set; } = true;

    // Granular per-feature settings
    public ScreenshotSettings Screenshot { get; set; } = new();
    public ClipboardSettings Clipboard { get; set; } = new();
    public PerformanceSettings Performance { get; set; } = new();
    public DropperSettings Dropper { get; set; } = new();
    public VoiceToTextSettings VoiceToText { get; set; } = new();
    public ScreenRecordSettings ScreenRecord { get; set; } = new();
    public ZoomSettings Zoom { get; set; } = new();
    public LyricsSettings Lyrics { get; set; } = new();
}
