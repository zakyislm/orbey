using System.Text.RegularExpressions;

namespace WindowsAssistiveTouch.Features.Lyrics;

public sealed record LyricLine(TimeSpan Time, string Text);

public sealed record ParsedLyrics(bool IsSynced, IReadOnlyList<LyricLine> Lines, double DurationSeconds = 0);

public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:[\.:](\d{1,3}))?\]")]
    private static partial Regex TimestampRegex();

    public static ParsedLyrics ParseSynced(string lrcContent)
    {
        var list = new List<LyricLine>();
        foreach (var rawLine in lrcContent.Split('\n'))
        {
            var matches = TimestampRegex().Matches(rawLine);
            if (matches.Count == 0) continue;

            string text = TimestampRegex().Replace(rawLine, string.Empty).Trim();
            if (string.IsNullOrEmpty(text)) text = "♪";

            foreach (Match m in matches)
            {
                int min = int.Parse(m.Groups[1].Value);
                int sec = int.Parse(m.Groups[2].Value);
                int ms = 0;
                if (m.Groups[3].Success)
                {
                    string frac = m.Groups[3].Value;
                    ms = frac.Length switch
                    {
                        1 => int.Parse(frac) * 100,
                        2 => int.Parse(frac) * 10,
                        _ => int.Parse(frac[..3])
                    };
                }
                list.Add(new LyricLine(new TimeSpan(0, 0, min, sec, ms), text));
            }
        }

        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        double estDuration = list.Count > 0 ? list[^1].Time.TotalSeconds + 6 : 0;
        return new ParsedLyrics(list.Count > 0, list, estDuration);
    }

    public static ParsedLyrics ParsePlain(string plainText)
    {
        var list = plainText
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => new LyricLine(TimeSpan.Zero, l))
            .ToList();
        return new ParsedLyrics(false, list);
    }

    public static int FindActiveIndex(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        if (lines.Count == 0) return -1;
        int lo = 0, hi = lines.Count - 1, ans = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (lines[mid].Time <= position)
            {
                ans = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return ans;
    }
}
