using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using WindowsAssistiveTouch.Core.Win32;

namespace WindowsAssistiveTouch.Features.Lyrics;

public sealed record MediaTrackState(
    bool HasSession,
    string Title,
    string Artist,
    bool IsPlaying,
    bool CanShuffle,
    bool IsShuffleActive,
    bool CanRepeat,
    bool IsRepeatActive,
    TimeSpan Position,
    TimeSpan Duration,
    BitmapImage? AlbumArt);

/// <summary>
/// Universal Windows GSMTC media session listener (Spotify, Chrome/Edge, Apple Music, VLC)
/// with automatic multi-session selection and Spotify window-title / media-key fallback
/// (handles elevated Administrator processes where Windows may restrict GSMTC).
/// </summary>
public sealed class MediaSessionService
{
    private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    private const byte VK_MEDIA_PREV_TRACK = 0xB1;
    private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private bool _gsmtcUnavailable;
    private long _lastPollTick;

    private string _title = string.Empty;
    private string _artist = string.Empty;
    private BitmapImage? _albumArt;
    private bool _isPlaying;
    private bool _canShuffle;
    private bool _isShuffleActive;
    private bool _canRepeat;
    private bool _isRepeatActive;
    private TimeSpan _basePosition;
    private DateTimeOffset _lastUpdatedUtc = DateTimeOffset.UtcNow;
    private TimeSpan _duration;

    public event Action<string, string, double>? TrackChanged;

    public async Task InitializeAsync()
    {
        if (_manager is not null || _gsmtcUnavailable) return;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += async (_, _) => await AttachBestSessionAsync();
            _manager.SessionsChanged += async (_, _) => await AttachBestSessionAsync();
            await AttachBestSessionAsync();
        }
        catch
        {
            _gsmtcUnavailable = true;
            PollFallbackPlayer();
        }
    }

    public MediaTrackState GetLiveState()
    {
        long now = Environment.TickCount64;
        if (now - _lastPollTick >= 1000)
        {
            _lastPollTick = now;
            if (_manager is not null)
            {
                if (_currentSession is not null)
                {
                    RefreshPlaybackAndTimeline();
                }
                _ = AttachBestSessionAsync();
            }
            else
            {
                PollFallbackPlayer();
            }
        }

        if (string.IsNullOrWhiteSpace(_title))
        {
            PollFallbackPlayer();
        }

        if (string.IsNullOrWhiteSpace(_title))
        {
            return new MediaTrackState(false, string.Empty, string.Empty, false, false, false, false, false, TimeSpan.Zero, TimeSpan.Zero, null);
        }

        var pos = _basePosition;
        if (_isPlaying)
        {
            var elapsed = DateTimeOffset.UtcNow - _lastUpdatedUtc;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(1))
            {
                pos += elapsed;
            }
        }
        if (_duration > TimeSpan.Zero && pos > _duration) pos = _duration;

        return new MediaTrackState(true, _title, _artist, _isPlaying, _canShuffle, _isShuffleActive, _canRepeat, _isRepeatActive, pos, _duration, _albumArt);
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_currentSession is not null)
        {
            try { await _currentSession.TryTogglePlayPauseAsync(); return; } catch { }
        }
        SetPlayingState(!_isPlaying);
        SendMediaKey(VK_MEDIA_PLAY_PAUSE);
    }

    public async Task NextAsync()
    {
        _basePosition = TimeSpan.Zero;
        _lastUpdatedUtc = DateTimeOffset.UtcNow;
        if (_currentSession is not null)
        {
            try { await _currentSession.TrySkipNextAsync(); return; } catch { }
        }
        SendMediaKey(VK_MEDIA_NEXT_TRACK);
    }

    public async Task PreviousAsync()
    {
        _basePosition = TimeSpan.Zero;
        _lastUpdatedUtc = DateTimeOffset.UtcNow;
        if (_currentSession is not null)
        {
            try { await _currentSession.TrySkipPreviousAsync(); return; } catch { }
        }
        SendMediaKey(VK_MEDIA_PREV_TRACK);
    }

    public async Task ToggleShuffleAsync()
    {
        if (_currentSession is not null)
        {
            try
            {
                bool next = !_isShuffleActive;
                await _currentSession.TryChangeShuffleActiveAsync(next);
                _isShuffleActive = next;
            }
            catch { }
        }
    }

    public async Task CycleRepeatAsync()
    {
        if (_currentSession is not null)
        {
            try
            {
                var next = _isRepeatActive
                    ? Windows.Media.MediaPlaybackAutoRepeatMode.None
                    : Windows.Media.MediaPlaybackAutoRepeatMode.List;
                await _currentSession.TryChangeAutoRepeatModeAsync(next);
                _isRepeatActive = next != Windows.Media.MediaPlaybackAutoRepeatMode.None;
            }
            catch { }
        }
    }

    public void SetFallbackDuration(double durationSeconds)
    {
        if (_duration <= TimeSpan.Zero && durationSeconds > 1)
        {
            _duration = TimeSpan.FromSeconds(durationSeconds);
        }
    }

    public async Task SeekAsync(TimeSpan target)
    {
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        if (_duration > TimeSpan.Zero && target > _duration) target = _duration;

        // Always update local position immediately so scrubbing works even on Spotify Desktop
        _basePosition = target;
        _lastUpdatedUtc = DateTimeOffset.UtcNow;

        if (_currentSession is not null)
        {
            try
            {
                await _currentSession.TryChangePlaybackPositionAsync(target.Ticks);
            }
            catch { }
        }
    }

    private async Task AttachBestSessionAsync()
    {
        if (_manager is null) return;

        GlobalSystemMediaTransportControlsSession? best = null;
        try
        {
            var sessions = _manager.GetSessions();
            if (sessions is not null && sessions.Count > 0)
            {
                // Prefer any session actively playing
                foreach (var s in sessions)
                {
                    try
                    {
                        if (s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        {
                            best = s;
                            break;
                        }
                    }
                    catch { }
                }
                best ??= _manager.GetCurrentSession() ?? sessions[0];
            }
            else
            {
                best = _manager.GetCurrentSession();
            }
        }
        catch
        {
            best = null;
        }

        if (best is null)
        {
            _currentSession = null;
            PollFallbackPlayer();
            return;
        }

        if (_currentSession != best)
        {
            _currentSession = best;
            _currentSession.MediaPropertiesChanged += async (_, _) => await RefreshMetadataAsync();
            _currentSession.PlaybackInfoChanged += (_, _) => RefreshPlaybackAndTimeline();
            _currentSession.TimelinePropertiesChanged += (_, _) => RefreshPlaybackAndTimeline();
        }

        await RefreshMetadataAsync();
    }

    private async Task RefreshMetadataAsync()
    {
        var session = _currentSession;
        if (session is null) return;

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (props is null || string.IsNullOrWhiteSpace(props.Title))
            {
                PollFallbackPlayer();
                return;
            }

            string newTitle = props.Title.Trim();
            string newArtist = (props.Artist ?? string.Empty).Trim();
            bool changed = newTitle != _title || newArtist != _artist;

            _title = newTitle;
            _artist = newArtist;
            RefreshPlaybackAndTimeline();

            if (props.Thumbnail is not null)
            {
                try
                {
                    using var ras = await props.Thumbnail.OpenReadAsync();
                    using var stream = ras.AsStreamForRead();
                    var ms = new MemoryStream();
                    await stream.CopyToAsync(ms);
                    ms.Position = 0;

                    var img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.StreamSource = ms;
                    img.DecodePixelWidth = 112;
                    img.EndInit();
                    img.Freeze();
                    _albumArt = img;
                }
                catch
                {
                    _albumArt = null;
                }
            }
            else if (changed)
            {
                _albumArt = null;
            }

            if (changed)
            {
                _basePosition = TimeSpan.Zero;
                _duration = TimeSpan.Zero;
                _lastUpdatedUtc = DateTimeOffset.UtcNow;
                RefreshPlaybackAndTimeline();
                TrackChanged?.Invoke(_artist, _title, _duration.TotalSeconds);
            }
        }
        catch
        {
            PollFallbackPlayer();
        }
    }

    private void RefreshPlaybackAndTimeline()
    {
        var session = _currentSession;
        if (session is null) return;

        try
        {
            var info = session.GetPlaybackInfo();
            bool nowPlaying = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _canShuffle = info?.Controls?.IsShuffleEnabled == true;
            _isShuffleActive = info?.IsShuffleActive == true;
            _canRepeat = info?.Controls?.IsRepeatEnabled == true;
            _isRepeatActive = info?.AutoRepeatMode is Windows.Media.MediaPlaybackAutoRepeatMode.List or Windows.Media.MediaPlaybackAutoRepeatMode.Track;

            // Snapshot elapsed position smoothly when transitioning Play -> Pause or Pause -> Play
            if (_isPlaying && !nowPlaying)
            {
                var elapsed = DateTimeOffset.UtcNow - _lastUpdatedUtc;
                if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(1))
                {
                    _basePosition += elapsed;
                }
                _lastUpdatedUtc = DateTimeOffset.UtcNow;
            }
            else if (!_isPlaying && nowPlaying)
            {
                _lastUpdatedUtc = DateTimeOffset.UtcNow;
            }
            _isPlaying = nowPlaying;

            var tl = session.GetTimelineProperties();
            if (tl is not null)
            {
                var dur = tl.EndTime - tl.StartTime;
                var pos = tl.Position - tl.StartTime;

                // Only trust GSMTC timeline when the player actually reports a valid duration/position
                // (Spotify Desktop notoriously reports 0:00/0:00 — never overwrite our local clock with zeros!)
                if (dur > TimeSpan.Zero || pos > TimeSpan.Zero)
                {
                    if (dur > TimeSpan.Zero) _duration = dur;
                    _basePosition = pos;
                    _lastUpdatedUtc = tl.LastUpdatedTime != default ? tl.LastUpdatedTime : DateTimeOffset.UtcNow;
                }
            }
        }
        catch { }
    }

    private void SetPlayingState(bool nowPlaying)
    {
        if (_isPlaying && !nowPlaying)
        {
            var elapsed = DateTimeOffset.UtcNow - _lastUpdatedUtc;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(1))
            {
                _basePosition += elapsed;
            }
            _lastUpdatedUtc = DateTimeOffset.UtcNow;
        }
        else if (!_isPlaying && nowPlaying)
        {
            _lastUpdatedUtc = DateTimeOffset.UtcNow;
        }
        _isPlaying = nowPlaying;
    }

    /// <summary>
    /// Fallback detector using Spotify's live window title ("Artist - Track" when playing,
    /// "Spotify" / "Spotify Free" / "Spotify Premium" when paused).
    /// </summary>
    private void PollFallbackPlayer()
    {
        try
        {
            bool foundSpotifyWindow = false;
            foreach (var p in Process.GetProcessesByName("Spotify"))
            {
                try
                {
                    string wt = p.MainWindowTitle;
                    if (string.IsNullOrWhiteSpace(wt)) continue;
                    foundSpotifyWindow = true;

                    int sep = wt.IndexOf(" - ", StringComparison.Ordinal);
                    if (sep <= 0)
                    {
                        // Spotify window title drops "Artist - Track" when paused
                        SetPlayingState(false);
                        return;
                    }

                    string artist = wt[..sep].Trim();
                    string title = wt[(sep + 3)..].Trim();
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    bool changed = artist != _artist || title != _title;
                    _artist = artist;
                    _title = title;
                    if (changed)
                    {
                        _basePosition = TimeSpan.Zero;
                        _duration = TimeSpan.Zero;
                        _lastUpdatedUtc = DateTimeOffset.UtcNow;
                        _isPlaying = true;
                        _albumArt = null;
                        TrackChanged?.Invoke(_artist, _title, 0);
                    }
                    else
                    {
                        SetPlayingState(true);
                    }
                    return;
                }
                finally
                {
                    p.Dispose();
                }
            }

            if (!foundSpotifyWindow && _currentSession is null)
            {
                SetPlayingState(false);
            }
        }
        catch { }
    }

    private static void SendMediaKey(byte vk)
    {
        NativeMethods.keybd_event(vk, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }
}
