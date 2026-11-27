namespace WindowsAssistiveTouch.Core.Features;

public sealed class FeatureRegistry
{
    private readonly List<IFeatureModule> _modules = new();

    public IReadOnlyList<IFeatureModule> All => _modules;
    public IEnumerable<IFeatureModule> Enabled => _modules.Where(m => m.IsEnabled || m.Id == FeatureId.Settings);

    public void Register(IFeatureModule module)
    {
        _modules.Add(module);
        if (module.IsEnabled)
        {
            module.Start();
        }
    }

    public IFeatureModule? Get(FeatureId id) => _modules.FirstOrDefault(m => m.Id == id);

    public void SetEnabled(FeatureId id, bool enabled)
    {
        if (id == FeatureId.Settings) return;
        var module = Get(id);
        if (module is null || module.IsEnabled == enabled) return;

        module.IsEnabled = enabled;
        if (enabled) module.Start();
        else module.Stop();
    }

    public void StopAll()
    {
        foreach (var module in _modules)
        {
            if (module.IsEnabled) module.Stop();
        }
    }
}
