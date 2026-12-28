using System.IO;
using System.IO.Compression;
using System.Windows.Media.Imaging;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.Storage;

namespace Winch.Features.Dropper;

public sealed record DropperAddResult(int Added, int SkippedTooLarge, int SkippedFull);

public sealed class StagedFileItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FileName { get; set; } = string.Empty;
    public string StagedPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public bool IsDirectory { get; set; }
    public bool IsStagedCopy { get; set; } = true;
    public bool IsPinned { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;

    public string SizeLabel => IsDirectory
        ? "Folder"
        : (SizeBytes >= 1024 * 1024
            ? $"{(SizeBytes / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB"
            : $"{Math.Max(1, SizeBytes / 1024.0):0} KB");
}

public sealed class DropperService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly JsonFileStore _store = new();
    private readonly string _manifestPath;
    private readonly List<StagedFileItem> _items = [];

    public IReadOnlyList<StagedFileItem> Items => _items;
    public event Action? ItemsChanged;

    public DropperService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _manifestPath = Path.Combine(AppPaths.RootDir, "dropper.json");
        Directory.CreateDirectory(AppPaths.DropperDir);

        if (_settingsService.Current.Dropper.KeepAfterShutdown)
        {
            var saved = _store.LoadOrDefault<List<StagedFileItem>>(_manifestPath);
            _items.AddRange(saved.Where(i => i.IsDirectory ? Directory.Exists(i.StagedPath) : File.Exists(i.StagedPath)));
            SortItems();
        }
    }

    public DropperAddResult AddFiles(IEnumerable<string> sourcePaths)
    {
        var cfg = _settingsService.Current.Dropper;
        long maxBytes = cfg.MaxFileSizeMb <= 0 ? long.MaxValue : cfg.MaxFileSizeMb * 1024L * 1024L;
        int maxFiles = Math.Clamp(cfg.MaxHeldFiles, 1, 8);
        int added = 0;
        int skippedTooLarge = 0;
        int skippedFull = 0;

        Directory.CreateDirectory(AppPaths.DropperDir);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawSrc in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(rawSrc)) continue;
            string src = rawSrc.Trim();
            if (!seen.Add(src)) continue;
            if (_items.Count >= maxFiles)
            {
                skippedFull++;
                continue;
            }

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
            if (fi.Length > maxBytes)
            {
                skippedTooLarge++;
                continue;
            }

            string id = Guid.NewGuid().ToString("N");
            string dest = Path.Combine(AppPaths.DropperDir, $"{id}_{fi.Name}");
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
                // Skip unreadable or locked files
            }
        }

        if (added > 0)
        {
            SortItems();
            Save();
            ItemsChanged?.Invoke();
        }
        return new DropperAddResult(added, skippedTooLarge, skippedFull);
    }

    public DropperAddResult AddVirtualFiles(IEnumerable<VirtualDroppedFile> virtualFiles, int preSkippedTooLarge = 0)
    {
        var cfg = _settingsService.Current.Dropper;
        long maxBytes = cfg.MaxFileSizeMb <= 0 ? long.MaxValue : cfg.MaxFileSizeMb * 1024L * 1024L;
        int maxFiles = Math.Clamp(cfg.MaxHeldFiles, 1, 8);
        int added = 0;
        int skippedTooLarge = preSkippedTooLarge;
        int skippedFull = 0;

        Directory.CreateDirectory(AppPaths.DropperDir);

        foreach (var vf in virtualFiles)
        {
            if (vf.Data is null || vf.Data.Length == 0) continue;
            if (_items.Count >= maxFiles)
            {
                skippedFull++;
                continue;
            }

            if (vf.Data.LongLength > maxBytes)
            {
                skippedTooLarge++;
                continue;
            }

            string id = Guid.NewGuid().ToString("N");
            string safeName = SanitizeFileName(vf.FileName);
            if (string.IsNullOrWhiteSpace(safeName)) safeName = $"DroppedFile_{DateTime.Now:HHmmss}.bin";
            string dest = Path.Combine(AppPaths.DropperDir, $"{id}_{safeName}");
            try
            {
                File.WriteAllBytes(dest, vf.Data);
                _items.Insert(0, new StagedFileItem
                {
                    Id = id,
                    FileName = safeName,
                    StagedPath = dest,
                    SizeBytes = vf.Data.LongLength,
                    IsDirectory = false,
                    IsStagedCopy = true,
                    AddedAt = DateTime.Now
                });
                added++;
            }
            catch
            {
                try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            }
        }

        if (added > 0)
        {
            SortItems();
            Save();
            ItemsChanged?.Invoke();
        }
        return new DropperAddResult(added, skippedTooLarge, skippedFull);
    }

    public StagedFileItem? AddPngBytes(byte[] pngBytes, string? fileName = null)
    {
        var cfg = _settingsService.Current.Dropper;
        long maxBytes = cfg.MaxFileSizeMb <= 0 ? long.MaxValue : cfg.MaxFileSizeMb * 1024L * 1024L;
        int maxFiles = Math.Clamp(cfg.MaxHeldFiles, 1, 8);
        if (_items.Count >= maxFiles || pngBytes.Length == 0 || pngBytes.LongLength > maxBytes) return null;

        Directory.CreateDirectory(AppPaths.DropperDir);
        string id = Guid.NewGuid().ToString("N");
        string safeName = string.IsNullOrWhiteSpace(fileName)
            ? $"Winch_{DateTime.Now:yyyyMMdd_HHmmss}.png"
            : SanitizeFileName(fileName);
        if (!safeName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) safeName += ".png";

        string dest = Path.Combine(AppPaths.DropperDir, $"{id}_{safeName}");
        try
        {
            File.WriteAllBytes(dest, pngBytes);
            var item = new StagedFileItem
            {
                Id = id,
                FileName = safeName,
                StagedPath = dest,
                SizeBytes = pngBytes.LongLength,
                IsDirectory = false,
                IsStagedCopy = true,
                AddedAt = DateTime.Now
            };
            _items.Insert(0, item);
            SortItems();
            Save();
            ItemsChanged?.Invoke();
            return item;
        }
        catch
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            return null;
        }
    }

    public StagedFileItem? AddBitmapImage(BitmapSource image, string? fileName = null)
    {
        var cfg = _settingsService.Current.Dropper;
        int maxFiles = Math.Clamp(cfg.MaxHeldFiles, 1, 8);
        if (_items.Count >= maxFiles) return null;

        Directory.CreateDirectory(AppPaths.DropperDir);
        string id = Guid.NewGuid().ToString("N");
        string safeName = string.IsNullOrWhiteSpace(fileName)
            ? $"Winch_{DateTime.Now:yyyyMMdd_HHmmss}.png"
            : SanitizeFileName(fileName);
        if (!safeName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) safeName += ".png";

        string dest = Path.Combine(AppPaths.DropperDir, $"{id}_{safeName}");
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var fs = File.Create(dest))
            {
                encoder.Save(fs);
            }

            var fi = new FileInfo(dest);
            var item = new StagedFileItem
            {
                Id = id,
                FileName = safeName,
                StagedPath = dest,
                SizeBytes = fi.Length,
                IsDirectory = false,
                IsStagedCopy = true,
                AddedAt = DateTime.Now
            };
            _items.Insert(0, item);
            SortItems();
            Save();
            ItemsChanged?.Invoke();
            return item;
        }
        catch
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            return null;
        }
    }

    public bool TogglePin(string id)
    {
        var item = _items.FirstOrDefault(i => i.Id == id);
        if (item is null) return false;
        item.IsPinned = !item.IsPinned;
        SortItems();
        Save();
        ItemsChanged?.Invoke();
        return item.IsPinned;
    }

    public bool Rename(string id, string newFileName)
    {
        var item = _items.FirstOrDefault(i => i.Id == id);
        if (item is null) return false;

        string safe = SanitizeFileName(newFileName);
        if (string.IsNullOrWhiteSpace(safe) || string.Equals(safe, item.FileName, StringComparison.Ordinal))
            return false;

        if (item.IsStagedCopy && !item.IsDirectory && File.Exists(item.StagedPath))
        {
            string newPath = Path.Combine(AppPaths.DropperDir, $"{item.Id}_{safe}");
            try
            {
                File.Move(item.StagedPath, newPath, overwrite: true);
                item.StagedPath = newPath;
                item.FileName = safe;
            }
            catch
            {
                return false;
            }
        }
        else
        {
            item.FileName = safe;
        }

        Save();
        ItemsChanged?.Invoke();
        return true;
    }

    public StagedFileItem? CompressItemsToZip(IEnumerable<string> ids)
    {
        var targets = ids
            .Select(id => _items.FirstOrDefault(i => i.Id == id))
            .Where(i => i is not null && (i.IsDirectory ? Directory.Exists(i.StagedPath) : File.Exists(i.StagedPath)))
            .Cast<StagedFileItem>()
            .ToList();

        if (targets.Count == 0) return null;

        Directory.CreateDirectory(AppPaths.DropperDir);
        string id = Guid.NewGuid().ToString("N");
        string baseName = targets.Count == 1
            ? Path.GetFileNameWithoutExtension(targets[0].FileName)
            : $"Winch_Bundle_{DateTime.Now:HHmmss}";
        string zipName = SanitizeFileName(baseName) + ".zip";
        string dest = Path.Combine(AppPaths.DropperDir, $"{id}_{zipName}");

        try
        {
            using (var archive = ZipFile.Open(dest, ZipArchiveMode.Create))
            {
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in targets)
                {
                    if (item.IsDirectory)
                    {
                        AddDirectoryToZip(archive, item.StagedPath, item.FileName, usedNames);
                    }
                    else
                    {
                        string entryName = MakeUniqueEntryName(item.FileName, usedNames);
                        archive.CreateEntryFromFile(item.StagedPath, entryName, CompressionLevel.Optimal);
                    }
                }
            }

            var fi = new FileInfo(dest);
            int maxFiles = Math.Clamp(_settingsService.Current.Dropper.MaxHeldFiles, 1, 8);
            while (_items.Count >= maxFiles)
            {
                var victim = _items.LastOrDefault(i => !i.IsPinned) ?? _items[^1];
                DeleteStagedIfOwned(victim);
                _items.Remove(victim);
            }

            var zipItem = new StagedFileItem
            {
                Id = id,
                FileName = zipName,
                StagedPath = dest,
                SizeBytes = fi.Length,
                IsDirectory = false,
                IsStagedCopy = true,
                AddedAt = DateTime.Now
            };
            _items.Insert(0, zipItem);
            SortItems();
            Save();
            ItemsChanged?.Invoke();
            return zipItem;
        }
        catch
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            return null;
        }
    }

    public void Remove(string id)
    {
        var item = _items.FirstOrDefault(i => i.Id == id);
        if (item is null) return;
        _items.Remove(item);
        DeleteStagedIfOwned(item);
        Save();
        ItemsChanged?.Invoke();
    }

    public void RemoveMany(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids);
        bool changed = false;
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (set.Contains(_items[i].Id))
            {
                DeleteStagedIfOwned(_items[i]);
                _items.RemoveAt(i);
                changed = true;
            }
        }
        if (changed)
        {
            Save();
            ItemsChanged?.Invoke();
        }
    }

    public void Clear(bool includePinned = false)
    {
        if (!includePinned && _items.Any(i => !i.IsPinned))
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (!_items[i].IsPinned)
                {
                    DeleteStagedIfOwned(_items[i]);
                    _items.RemoveAt(i);
                }
            }
        }
        else
        {
            foreach (var item in _items) DeleteStagedIfOwned(item);
            _items.Clear();
        }

        Save();
        ItemsChanged?.Invoke();
    }

    private void SortItems()
    {
        var ordered = _items
            .OrderByDescending(i => i.IsPinned)
            .ThenByDescending(i => i.AddedAt)
            .ToList();
        _items.Clear();
        _items.AddRange(ordered);
    }

    private static void DeleteStagedIfOwned(StagedFileItem item)
    {
        if (item.IsStagedCopy && !item.IsDirectory)
        {
            try { if (File.Exists(item.StagedPath)) File.Delete(item.StagedPath); } catch { }
        }
    }

    private static void AddDirectoryToZip(ZipArchive archive, string dirPath, string rootPrefix, HashSet<string> used)
    {
        foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(dirPath, file).Replace('\\', '/');
            string entryName = MakeUniqueEntryName($"{rootPrefix}/{rel}", used);
            archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
        }
    }

    private static string MakeUniqueEntryName(string desired, HashSet<string> used)
    {
        if (used.Add(desired)) return desired;
        string dir = Path.GetDirectoryName(desired)?.Replace('\\', '/') ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(desired);
        string ext = Path.GetExtension(desired);
        for (int n = 2; n < 1000; n++)
        {
            string candidate = string.IsNullOrEmpty(dir) ? $"{name}_{n}{ext}" : $"{dir}/{name}_{n}{ext}";
            if (used.Add(candidate)) return candidate;
        }
        return desired;
    }

    private static string SanitizeFileName(string name)
    {
        string trimmed = name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            trimmed = trimmed.Replace(c, '_');
        }
        return trimmed;
    }

    private void Save()
    {
        if (_settingsService.Current.Dropper.KeepAfterShutdown)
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
        if (!_settingsService.Current.Dropper.KeepAfterShutdown)
        {
            Clear(includePinned: true);
        }
    }
}
