using WindowsAssistiveTouch.Core.Features;

namespace WindowsAssistiveTouch.Features;

public abstract class FeatureModuleBase : IFeatureModule
{
    public FeatureId Id { get; }
    public string DisplayName { get; }
    public string IconGeometry { get; }
    public bool IsEnabled { get; set; }
    public bool IsActive { get; protected set; }

    public void SetActive(bool active) => IsActive = active;

    protected FeatureModuleBase(FeatureId id, string displayName, string iconGeometry, bool enabled)
    {
        Id = id;
        DisplayName = displayName;
        IconGeometry = iconGeometry;
        IsEnabled = enabled;
    }

    public virtual void Start() { }
    public virtual void Stop() => IsActive = false;
    public abstract void Open();
}
