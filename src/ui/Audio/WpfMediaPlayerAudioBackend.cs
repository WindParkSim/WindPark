using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace WindPark.UI.Audio;

/// <summary>
/// Native zero-dependency WPF MediaPlayer audio backend supporting 4 independent playback slots:
///   - CHANNEL_A_ANNUNCIATOR (monophonic priority alarm bus)
///   - CHANNEL_B_TACTILE     (independent short mechanical switch / ACK cues)
///   - STARTUP_TITLE         (dedicated opening title sequence track, never clipped by tactile clicks)
///   - PREVIEW               (Settings dialog live sound preview)
/// </summary>
public sealed class WpfMediaPlayerAudioBackend : IScadaAudioBackend
{
    private readonly Dispatcher? _dispatcher;
    private readonly Dictionary<ScadaAudioPlaybackSlot, MediaPlayer> _players = new();
    private bool _disposed;

    public WpfMediaPlayerAudioBackend(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? Application.Current?.Dispatcher;
    }

    public void Play(ScadaAudioPlaybackSlot slot, string wavFilePath, double volume01)
    {
        if (_disposed || string.IsNullOrWhiteSpace(wavFilePath) || volume01 <= 0.0)
        {
            return;
        }

        double clampedVol = Math.Clamp(volume01, 0.0, 1.0);
        RunOnDispatcher(() =>
        {
            if (_disposed) return;
            try
            {
                var player = GetOrCreatePlayer(slot);
                player.Stop();
                player.Close();
                player.Open(new Uri(wavFilePath, UriKind.Absolute));
                player.Volume = clampedVol;
                player.Position = TimeSpan.Zero;
                player.Play();
            }
            catch
            {
                // Gracefully no-op on systems without audio devices or codecs.
            }
        });
    }

    public void Stop(ScadaAudioPlaybackSlot slot)
    {
        if (_disposed) return;
        RunOnDispatcher(() =>
        {
            if (_disposed) return;
            if (_players.TryGetValue(slot, out var player))
            {
                try
                {
                    player.Stop();
                    player.Close();
                }
                catch
                {
                    // Ignore teardown exceptions.
                }
            }
        });
    }

    public void StopAll()
    {
        if (_disposed) return;
        RunOnDispatcher(() =>
        {
            foreach (var player in _players.Values)
            {
                try
                {
                    player.Stop();
                    player.Close();
                }
                catch
                {
                    // Ignore teardown exceptions.
                }
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        RunOnDispatcher(() =>
        {
            foreach (var player in _players.Values)
            {
                try
                {
                    player.Stop();
                    player.Close();
                }
                catch
                {
                    // Ignore teardown exceptions.
                }
            }
            _players.Clear();
        });
    }

    private MediaPlayer GetOrCreatePlayer(ScadaAudioPlaybackSlot slot)
    {
        if (!_players.TryGetValue(slot, out var player))
        {
            player = new MediaPlayer();
            player.MediaFailed += (_, _) => { /* Ignore audio device glitches */ };
            _players[slot] = player;
        }
        return player;
    }

    private void RunOnDispatcher(Action action)
    {
        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
        {
            _dispatcher.BeginInvoke(action);
        }
    }
}
