using WindowsAssistiveTouch.Core.Features;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.UI.Theme;

namespace WindowsAssistiveTouch.Features;

public sealed class PlaceholderFeatureModule : FeatureModuleBase
{
    private readonly Action<IFeatureModule> _onOpen;

    public PlaceholderFeatureModule(
        FeatureId id,
        string displayName,
        string iconGeometry,
        bool enabled,
        Action<IFeatureModule> onOpen)
        : base(id, displayName, iconGeometry, enabled)
    {
        _onOpen = onOpen;
    }

    public override void Open()
    {
        _onOpen(this);
    }
}

public static class FeatureBootstrap
{
    public static FeatureRegistry CreateRegistry(AppSettings settings, Action<IFeatureModule> onOpen)
    {
        var registry = new FeatureRegistry();

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.Screenshot, "Screenshot", LucideIcons.Scan,
            settings.Screenshot.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.Clipboard, "Clipboard", LucideIcons.Clipboard,
            settings.Clipboard.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.Performance, "Performance", LucideIcons.Activity,
            settings.Performance.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.DropShelf, "DropShelf", LucideIcons.Inbox,
            settings.DropShelf.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.VoiceToText, "Voice", LucideIcons.Mic,
            settings.VoiceToText.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.ScreenRecord, "Record", LucideIcons.Video,
            settings.ScreenRecord.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.Zoom, "Zoom", LucideIcons.ZoomIn,
            settings.Zoom.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.Lyrics, "Lyrics", LucideIcons.Music,
            settings.Lyrics.Enabled, onOpen));

        registry.Register(new PlaceholderFeatureModule(
            FeatureId.Settings, "Settings", LucideIcons.Settings,
            true, onOpen));

        return registry;
    }
}
