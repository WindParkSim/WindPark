namespace WindPark.UI.Audio;

public enum ScadaAudioPlaybackSlot
{
    CHANNEL_A_ANNUNCIATOR,
    CHANNEL_B_TACTILE,
    STARTUP_TITLE,
    PREVIEW
}

/// <summary>
/// Abstraction over audio playback so the ISA-18.2 annunciator state machine can be driven by
/// WPF MediaPlayer in production and by a deterministic mock backend in automated unit tests.
/// </summary>
public interface IScadaAudioBackend : IDisposable
{
    void Play(ScadaAudioPlaybackSlot slot, string wavFilePath, double volume01);
    void Stop(ScadaAudioPlaybackSlot slot);
    void StopAll();
}
