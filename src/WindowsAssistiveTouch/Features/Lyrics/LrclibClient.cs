using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media.Imaging;
using WindowsAssistiveTouch.Storage;

namespace WindowsAssistiveTouch.Features.Lyrics;

public sealed class LrclibClient
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(6)
    };

    static LrclibClient()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("WindowsAssistiveTouch/0.1");
    }

    public async Task<ParsedLyrics?> GetLyricsAsync(string artist, string title, double durationSec, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        Directory.CreateDirectory(AppPaths.LyricsCacheDir);
        string cacheKey = SanitizeKey($"{artist}_{title}");
        string lrcFile = Path.Combine(AppPaths.LyricsCacheDir, cacheKey + ".lrc");
        string txtFile = Path.Combine(AppPaths.LyricsCacheDir, cacheKey + ".txt");

        if (File.Exists(lrcFile))
        {
            return LrcParser.ParseSynced(await File.ReadAllTextAsync(lrcFile, ct));
        }
        if (File.Exists(txtFile))
        {
            return LrcParser.ParsePlain(await File.ReadAllTextAsync(txtFile, ct));
        }

        try
        {
            string url = $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}";
            if (durationSec > 1) url += $"&duration={(int)Math.Round(durationSec)}";

            using var resp = await Http.GetAsync(url, ct);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(ct);
                var parsed = ParseApiObject(json, lrcFile, txtFile);
                if (parsed is not null) return parsed;
            }

            // Fallback to search endpoint (handles YouTube titles like "Artist - Track (Official Video)")
            string searchUrl = $"https://lrclib.net/api/search?q={Uri.EscapeDataString($"{artist} {title}".Trim())}";
            using var sResp = await Http.GetAsync(searchUrl, ct);
            if (sResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await sResp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var parsed = ParseElement(el, lrcFile, txtFile);
                        if (parsed is not null) return parsed;
                    }
                }
            }
        }
        catch
        {
            // Network offline or timeout
        }

        return null;
    }

    private static ParsedLyrics? ParseApiObject(string json, string lrcFile, string txtFile)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseElement(doc.RootElement, lrcFile, txtFile);
    }

    private static ParsedLyrics? ParseElement(JsonElement el, string lrcFile, string txtFile)
    {
        double dur = 0;
        if (el.TryGetProperty("duration", out var durProp) && durProp.ValueKind == JsonValueKind.Number)
        {
            dur = durProp.GetDouble();
        }

        if (el.TryGetProperty("syncedLyrics", out var syncedProp) && syncedProp.ValueKind == JsonValueKind.String)
        {
            string? synced = syncedProp.GetString();
            if (!string.IsNullOrWhiteSpace(synced))
            {
                try { File.WriteAllText(lrcFile, synced); } catch { }
                var parsed = LrcParser.ParseSynced(synced);
                return parsed with { DurationSeconds = dur > 0 ? dur : (parsed.Lines.Count > 0 ? parsed.Lines[^1].Time.TotalSeconds + 5 : 0) };
            }
        }

        if (el.TryGetProperty("plainLyrics", out var plainProp) && plainProp.ValueKind == JsonValueKind.String)
        {
            string? plain = plainProp.GetString();
            if (!string.IsNullOrWhiteSpace(plain))
            {
                try { File.WriteAllText(txtFile, plain); } catch { }
                return LrcParser.ParsePlain(plain) with { DurationSeconds = dur };
            }
        }

        return null;
    }

    public async Task<BitmapImage?> FetchAlbumArtFallbackAsync(string artist, string title, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        try
        {
            string query = Uri.EscapeDataString($"{artist} {title}".Trim());
            using var resp = await Http.GetAsync($"https://itunes.apple.com/search?term={query}&entity=song&limit=1", ct);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;

            if (!results[0].TryGetProperty("artworkUrl100", out var artProp)) return null;
            string? artUrl = artProp.GetString();
            if (string.IsNullOrWhiteSpace(artUrl)) return null;

            byte[] bytes = await Http.GetByteArrayAsync(artUrl, ct);
            var ms = new MemoryStream(bytes);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.DecodePixelWidth = 112;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeKey(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(raw.ToLowerInvariant().Select(c => invalid.Contains(c) || c == ' ' ? '_' : c));
    }
}
