using System.IO;
using WindPark.Adapters.Session;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-043 headless ViewModel &amp; persistence tests covering Plant &amp; Career Renaming,
/// Configurable Periodic Autosave (3h / 6h / 12h / 24h) &amp; Save-on-Exit preferences.
/// </summary>
[Collection("WpfUi")]
public sealed class SettingsConsoleViewModelTests
{
    [Fact]
    public async Task SettingsConsole_RenamesPlantAcrossHeaderAndSaveSlots_AndPersistsAutosavePreferences()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"wp-bl043-{Guid.NewGuid():N}");
        string savesDir = Path.Combine(tempRoot, "saves");
        string settingsPath = Path.Combine(tempRoot, "user-settings.json");

        try
        {
            var repo = new SaveSlotRepository(savesDir);
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
            var world = MapPresetLoader.CreateInitialWorld(bundle);
            var orch = new SimulationOrchestrator(
                75043UL, 1, world, [],
                enforceWallClockWatchdog: false);

            var session = new SimulationSessionHost(
                mapTitle: bundle.Map.DisplayName,
                orchestrator: orch,
                mapId: bundle.Map.MapId,
                saveRepository: repo,
                activeSaveSlotId: "slot-1");

            var settingsStore = new UserSettingsStore(settingsPath);
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(tempRoot, "user"),
                Path.Combine(tempRoot, "pack"),
                Path.Combine(tempRoot, "cache"));
            using var audioSvc = new ScadaAudioService(settingsStore, resolver, backend: null, enableDispatcherTimer: false, suppressAllPlayback: true);
            var settingsVm = new SettingsViewModel(audioSvc, initialSectionId: "plant", activeSession: session);

            Assert.Equal(3, settingsVm.Sections.Count);
            Assert.Contains(settingsVm.Sections, s => s.SectionId == "audio");
            Assert.Contains(settingsVm.Sections, s => s.SectionId == "plant");
            Assert.Contains(settingsVm.Sections, s => s.SectionId == "autosave");

            string? observedHeader = null;
            session.PlantNameChanged += name => observedHeader = name;

            // 1. Rename active wind park -> immediately propagates to header event & persists in save slot metadata!
            settingsVm.PlantSection.PlantNameInput = "Prairie Thunder Wind Station";
            settingsVm.PlantSection.ApplyPlantNameCommand.Execute(null);

            Assert.Equal("Prairie Thunder Wind Station", session.EffectivePlantName);
            Assert.Equal("Prairie Thunder Wind Station", observedHeader);
            Assert.True(session.SaveNow("slot-1"));

            var slotMeta = repo.ListAllSlots().First(s => s.SlotId == "slot-1");
            Assert.True(slotMeta.IsOccupied);
            Assert.Equal("Prairie Thunder Wind Station", slotMeta.MapTitle);
            Assert.Equal("Prairie Thunder Wind Station", slotMeta.CustomPlantName);

            // Restore map default name cleanly
            settingsVm.PlantSection.ResetPlantNameCommand.Execute(null);
            Assert.Equal(bundle.Map.DisplayName, session.EffectivePlantName);

            // 2. Configure Autosave preferences -> persisted in user-settings.json AND applied live to session!
            settingsVm.AutosaveSection.SelectedInterval = AutosaveSettingsViewModel.IntervalOptions[2]; // 12h
            settingsVm.AutosaveSection.AutosaveEnabled = false;
            settingsVm.AutosaveSection.SaveOnExit = false;

            Assert.False(session.AutosaveEnabled);
            Assert.Equal(12, session.AutosaveIntervalHours);
            Assert.False(session.AutosaveOnExit);

            var reloadedDoc = settingsStore.Load();
            Assert.False(reloadedDoc.Autosave.Enabled);
            Assert.Equal(12, reloadedDoc.Autosave.IntervalHours);
            Assert.False(reloadedDoc.Autosave.SaveOnExit);

            await session.DisposeAsync();
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task SettingsConsole_PlantAndCareer_TogglesDebugAndTestMode_PersistsAndUpdatesLiveSession()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"wp-debug-toggle-{Guid.NewGuid():N}");
        string savesDir = Path.Combine(tempRoot, "saves");
        string settingsPath = Path.Combine(tempRoot, "user-settings.json");

        try
        {
            WindPark.UI.Debug.DebugTag.SetEnabled(false);

            var repo = new SaveSlotRepository(savesDir);
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
            var world = MapPresetLoader.CreateInitialWorld(bundle);
            var orch = new SimulationOrchestrator(
                75044UL, 1, world, [],
                enforceWallClockWatchdog: false);

            var session = new SimulationSessionHost(
                mapTitle: bundle.Map.DisplayName,
                orchestrator: orch,
                mapId: bundle.Map.MapId,
                saveRepository: repo,
                activeSaveSlotId: "slot-1",
                debugUiEnabled: false);

            var settingsStore = new UserSettingsStore(settingsPath);
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(tempRoot, "user"),
                Path.Combine(tempRoot, "pack"),
                Path.Combine(tempRoot, "cache"));
            using var audioSvc = new ScadaAudioService(settingsStore, resolver, backend: null, enableDispatcherTimer: false, suppressAllPlayback: true);

            bool? callbackState = null;
            bool? sessionEventState = null;
            session.DebugUiEnabledChanged += enabled => sessionEventState = enabled;

            using var mainVm = new ScadaMainViewModel(session, debugModeEnabled: false, audioService: audioSvc);
            var settingsVm = new SettingsViewModel(
                audioSvc,
                initialSectionId: "plant",
                activeSession: session,
                onDebugModeChanged: enabled => callbackState = enabled);

            Assert.False(settingsVm.PlantSection.DebugAndTestModeEnabled);
            Assert.False(session.DebugUiEnabled);
            Assert.Null(session.GetDebugHiddenDiagnostics());
            Assert.Equal(System.Windows.Visibility.Collapsed, mainVm.DebugControlsVisibility);

            // Enable Debug and Test mode from Plant & Career settings
            settingsVm.PlantSection.DebugAndTestModeEnabled = true;

            Assert.True(session.DebugUiEnabled);
            Assert.Equal(true, sessionEventState);
            Assert.Equal(true, callbackState);
            Assert.True(WindPark.UI.Debug.DebugTag.IsEnabled);
            Assert.NotNull(session.GetDebugHiddenDiagnostics());
            Assert.True(settingsStore.Load().Developer.DebugAndTestModeEnabled);
            Assert.Contains("lower-right", settingsVm.PlantSection.DebugModeStatusHint, StringComparison.OrdinalIgnoreCase);

            mainVm.SetDebugModeEnabled(true);
            Assert.Equal(System.Windows.Visibility.Visible, mainVm.DebugControlsVisibility);

            // Disable Debug and Test mode again
            settingsVm.PlantSection.DebugAndTestModeEnabled = false;

            Assert.False(session.DebugUiEnabled);
            Assert.Equal(false, sessionEventState);
            Assert.Equal(false, callbackState);
            Assert.False(WindPark.UI.Debug.DebugTag.IsEnabled);
            Assert.Null(session.GetDebugHiddenDiagnostics());
            Assert.False(settingsStore.Load().Developer.DebugAndTestModeEnabled);

            mainVm.SetDebugModeEnabled(false);
            Assert.Equal(System.Windows.Visibility.Collapsed, mainVm.DebugControlsVisibility);

            await session.DisposeAsync();
        }
        finally
        {
            WindPark.UI.Debug.DebugTag.SetEnabled(false);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
