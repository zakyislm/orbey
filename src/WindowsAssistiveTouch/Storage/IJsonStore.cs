namespace WindowsAssistiveTouch.Storage;

public interface IJsonStore
{
    T LoadOrDefault<T>(string path) where T : new();
    void Save<T>(string path, T data);
}
