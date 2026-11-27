using WindowsAssistiveTouch.Storage;

namespace WindowsAssistiveTouch.Core.Settings;

public sealed class SettingsService
{
    private readonly IJsonStore _store;
    private readonly string _settingsPath;

    public AppSettings Current { get; private set; }

    public SettingsService(IJsonStore? store = null, string? settingsPath = null)
    {
        _store = store ?? new JsonFileStore();
        _settingsPath = settingsPath ?? AppPaths.SettingsFile;
        Current = _store.LoadOrDefault<AppSettings>(_settingsPath);
    }

    public void Save() => _store.Save(_settingsPath, Current);

    public void ResetToDefault()
    {
        Current = new AppSettings();
        Save();
    }
}
