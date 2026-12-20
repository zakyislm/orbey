using System.IO;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Storage;

namespace WindowsAssistiveTouch.Features.DropShelf;

public sealed class StagedFileItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FileName { get; set; } = string.Empty;
    public string StagedPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public bool IsDirectory { get; set; }
    public bool IsStagedCopy { get; set; } = true;
    public DateTime AddedAt { get; set; } = DateTime.Now;

    public string SizeLabel => IsDirectory
        ? "Folder"
        : (SizeBytes >= 1024 * 1024
            ? $"{SizeBytes / (1024.0 * 1024.0):0.1} MB"
            : $"{Math.Max(1, SizeBytes / 1024.0):0} KB");
}

public sealed class DropShelfService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly JsonFileStore _store = new();
    private readonly string _manifestPath;
    private readonly List<StagedFileItem> _items = [];

    public IReadOnlyList<StagedFileItem> Items => _items;
    public event Action? ItemsChanged;

    public DropShelfService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _manifestPath = Path.Combine(AppPaths.RootDir, "dropshelf.json");
        Directory.CreateDirectory(AppPaths.DropShelfDir);

        if (_settingsService.Current.DropShelf.KeepAfterShutdown)
        {
            var saved = _store.LoadOrDefault<List<StagedFileItem>>(_manifestPath);
            _items.AddRange(saved.Where(i => i.IsDirectory ? Directory.Exists(i.StagedPath) : File.Exists(i.StagedPath)));
        }
    }

    public int AddFiles(IEnumerable<string> sourcePaths)
    {
        var cfg = _settingsService.Current.DropShelf;
        long maxBytes = Math.Max(1, cfg.MaxFileSizeMb) * 1024L * 1024L;
        int maxFiles = Math.Clamp(cfg.MaxHeldFiles, 1, 8);
        int added = 0;

        Directory.CreateDirectory(AppPaths.DropShelfDir);

        foreach (var src in sourcePaths)
        {
            if (_items.Count >= maxFiles) break;
            if (string.IsNullOrWhiteSpace(src)) continue;

            if (Directory.Exists(src))
            {
                var di = new DirectoryInfo(src);
                if (_items.Any(i => i.IsDirectory && string.Equals(i.StagedPath, di.FullName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                _items.Insert(0, new StagedFileItem
                {
                    Id = Guid.NewGuid().ToString("N"),
                    FileName = di.Name,
                    StagedPath = di.FullName,
                    SizeBytes = 0,
                    IsDirectory = true,
                    IsStagedCopy = false,
                    AddedAt = DateTime.Now
                });
                added++;
                continue;
            }

            if (!File.Exists(src)) continue;

            var fi = new FileInfo(src);
            if (fi.Length > maxBytes) continue;

            string id = Guid.NewGuid().ToString("N");
            string dest = Path.Combine(AppPaths.DropShelfDir, $"{id}_{fi.Name}");
            try
            {
                File.Copy(src, dest, overwrite: true);
                _items.Insert(0, new StagedFileItem
                {
                    Id = id,
                    FileName = fi.Name,
                    StagedPath = dest,
                    SizeBytes = fi.Length,
                    IsDirectory = false,
                    IsStagedCopy = true,
                    AddedAt = DateTime.Now
                });
                added++;
            }
            catch
            {
                // Skip unreadable/locked files
            }
        }

        if (added > 0)
        {
            Save();
            ItemsChanged?.Invoke();
        }
        return added;
    }

    public void Remove(string id)
    {
        var item = _items.FirstOrDefault(i => i.Id == id);
        if (item is null) return;
        _items.Remove(item);
        if (item.IsStagedCopy && !item.IsDirectory)
        {
            try { if (File.Exists(item.StagedPath)) File.Delete(item.StagedPath); } catch { }
        }
        Save();
        ItemsChanged?.Invoke();
    }

    public void Clear()
    {
        foreach (var item in _items)
        {
            if (item.IsStagedCopy && !item.IsDirectory)
            {
                try { if (File.Exists(item.StagedPath)) File.Delete(item.StagedPath); } catch { }
            }
        }
        _items.Clear();
        Save();
        ItemsChanged?.Invoke();
    }

    private void Save()
    {
        if (_settingsService.Current.DropShelf.KeepAfterShutdown)
        {
            _store.Save(_manifestPath, _items);
        }
        else if (File.Exists(_manifestPath))
        {
            try { File.Delete(_manifestPath); } catch { }
        }
    }

    public void Dispose()
    {
        if (!_settingsService.Current.DropShelf.KeepAfterShutdown)
        {
            Clear();
        }
    }
}
