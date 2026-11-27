namespace WindowsAssistiveTouch.Core.Features;

public interface IFeatureModule
{
    FeatureId Id { get; }
    string DisplayName { get; }
    string IconGeometry { get; }
    bool IsEnabled { get; set; }
    bool IsActive { get; }

    void Start();
    void Stop();
    void Open();
}
