using System.IO;
using System.Text.Json;

namespace WindowsAssistiveTouch.Storage;

public sealed class JsonFileStore : IJsonStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public T LoadOrDefault<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var data = JsonSerializer.Deserialize<T>(json);
                if (data is not null) return data;
            }
        }
        catch
        {
            // Return default instance if file is unreadable or malformed
        }

        return new T();
    }

    public void Save<T>(string path, T data)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(data, Options));
    }
}
