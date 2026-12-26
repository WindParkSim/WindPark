using System.IO;
using System.Windows.Controls;
using WindPark.UI.Audio;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class TooltipPreferencesTests
{
    [Fact]
    public void UserSettingsStore_TooltipsDefaults_AndRoundTripPersistence_AndLegacyFallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-tooltip-prefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "user-settings.json");
            var store = new UserSettingsStore(settingsPath);

            // 1. Fresh defaults: Enabled = false (disabled by default), 4.0s (4000ms) hover pause when opted in
            var defaults = store.Load();
            Assert.False(defaults.Tooltips.Enabled);
            Assert.Equal(4000, defaults.Tooltips.HoverDelayMs);

            // 2. Persist enabled + 5.0s delay and reload
            defaults.Tooltips.Enabled = true;
            defaults.Tooltips.HoverDelayMs = 5000;
            store.Save(defaults);

            var reloaded = store.Load();
            Assert.True(reloaded.Tooltips.Enabled);
            Assert.Equal(5000, reloaded.Tooltips.HoverDelayMs);

            // 3. Legacy settings JSON without "tooltips" section falls back to disabled + 4000ms default cleanly
            File.WriteAllText(settingsPath, """{ "schemaVersion": "1.5.0" }""");
            var legacy = store.Load();
            Assert.False(legacy.Tooltips.Enabled);
            Assert.Equal(4000, legacy.Tooltips.HoverDelayMs);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ScadaTooltipController_AndPlantSettingsViewModel_ApplyDelayDisableAndDebugModeCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-tooltip-vm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        bool priorDebug = DebugTag.IsEnabled;
        bool priorEnabled = ScadaTooltipController.TooltipsEnabled;
        int priorDelay = ScadaTooltipController.HoverDelayMs;

        try
        {
            var store = new UserSettingsStore(Path.Combine(tempDir, "user-settings.json"));
            string lastStatus = string.Empty;
            var vm = new PlantSettingsViewModel(
                session: null,
                reportStatus: msg => lastStatus = msg,
                settingsStore: store);

            Assert.False(vm.EnableTooltips);
            Assert.Equal(4000, vm.SelectedTooltipDelay.DelayMs);

            // Opting in enables player tooltips immediately and persists
            DebugTag.SetEnabled(false);
            vm.EnableTooltips = true;
            Assert.True(ScadaTooltipController.TooltipsEnabled);
            Assert.False(ScadaTooltipController.ShouldSuppressToolTipOpening());
            Assert.True(store.Load().Tooltips.Enabled);

            // Switching delay applies immediately and persists
            vm.SelectedTooltipDelay = vm.AvailableTooltipDelays.Single(o => o.DelayMs == 5000);
            Assert.Equal(5000, ScadaTooltipController.HoverDelayMs);
            Assert.Equal(5000, store.Load().Tooltips.HoverDelayMs);
            Assert.Contains("5.0 s", lastStatus);

            // Disabling tooltips suppresses normal opening while keeping Debug Tags working if explicitly enabled
            vm.EnableTooltips = false;
            Assert.False(ScadaTooltipController.TooltipsEnabled);
            Assert.True(ScadaTooltipController.ShouldSuppressToolTipOpening());
            Assert.False(store.Load().Tooltips.Enabled);

            DebugTag.SetEnabled(true);
            Assert.False(ScadaTooltipController.ShouldSuppressToolTipOpening());
        }
        finally
        {
            DebugTag.SetEnabled(priorDebug);
            ScadaTooltipController.Apply(priorEnabled, priorDelay);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ScadaThemeXaml_UsesDynamicLongHoverDelay_AndZero150msHardcodedDelays()
    {
        string repoRoot = FindRepoRoot();
        string themePath = Path.Combine(repoRoot, "src", "ui", "Theme", "ScadaTheme.xaml");
        string xaml = File.ReadAllText(themePath);

        Assert.Contains("x:Key=\"ScadaTooltipInitialShowDelayMs\">4000<", xaml);
        Assert.Contains("x:Key=\"ScadaTooltipBetweenShowDelayMs\">0<", xaml);
        Assert.DoesNotContain("ToolTipService.InitialShowDelay\" Value=\"150\"", xaml);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate WindPark.sln.");
    }
}
