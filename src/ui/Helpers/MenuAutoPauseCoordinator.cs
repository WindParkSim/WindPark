using WindPark.Adapters.Session;
using WindPark.UI.Audio;

namespace WindPark.UI.Helpers;

/// <summary>
/// Preserves simulation pause state and suspends Channel A repeating alarm horns while a
/// modal Game Menu or Settings dialog is open (BL-143).
/// </summary>
public static class MenuAutoPauseCoordinator
{
    public static TResult ExecuteWithAutoPause<TResult>(
        ISimulationSessionHost session,
        ScadaAudioService? audioService,
        Action? syncPlaybackUi,
        Func<TResult> showDialog,
        Func<TResult, bool> shouldResumeSession)
    {
        bool wasPausedBeforeMenu = session.IsPaused;
        if (!wasPausedBeforeMenu)
        {
            session.SetPaused(true);
            audioService?.SetSimulationPaused(true);
            syncPlaybackUi?.Invoke();
        }
        else
        {
            audioService?.SetSimulationPaused(true);
        }

        audioService?.SetMenuHornSuspended(true);

        bool allowResume = false;
        try
        {
            TResult result = showDialog();
            allowResume = shouldResumeSession(result);
            return result;
        }
        finally
        {
            bool willResumeRunning = allowResume && !wasPausedBeforeMenu;
            if (willResumeRunning)
            {
                session.SetPaused(false);
                audioService?.SetSimulationPaused(false, resumeUnsilencedHorn: false);
                syncPlaybackUi?.Invoke();
            }
            audioService?.SetMenuHornSuspended(false, resumeUnsilencedHorn: willResumeRunning);
        }
    }
}
