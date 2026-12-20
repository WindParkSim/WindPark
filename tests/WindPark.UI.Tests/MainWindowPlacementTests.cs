using System.IO;
using System.Windows;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class MainWindowPlacementTests
{
    [Theory]
    [InlineData(1920, 1040)]
    [InlineData(1536, 824)]
    [InlineData(2560, 1400)]
    public void FirstLaunch_OnStandardOrLaptopMonitor_DefaultsToMaximized(double workW, double workH)
    {
        var workArea = new Rect(0, 0, workW, workH);
        var placement = MainWindowPlacementHelper.ResolveInitialPlacement(
            saved: new WindowPreferences { HasSavedState = false },
            fixedWidth: null,
            fixedHeight: null,
            primaryWorkArea: workArea,
            virtualScreenBounds: workArea);

        Assert.Equal(WindowState.Maximized, placement.WindowState);
        Assert.True(placement.ShouldPersistOnClose);
        Assert.True(placement.Width >= MainWindowPlacementHelper.MinWindowWidth);
        Assert.True(placement.Height >= MainWindowPlacementHelper.MinWindowHeight);
    }

    [Fact]
    public void FirstLaunch_OnUltrawideMonitor_OpensCenteredWindowedAtGenerousHeight()
    {
        var workArea = new Rect(0, 0, 3440, 1400);
        var placement = MainWindowPlacementHelper.ResolveInitialPlacement(
            saved: new WindowPreferences { HasSavedState = false },
            fixedWidth: null,
            fixedHeight: null,
            primaryWorkArea: workArea,
            virtualScreenBounds: workArea);

        Assert.Equal(WindowState.Normal, placement.WindowState);
        Assert.True(placement.ShouldPersistOnClose);
        Assert.Equal(1260.0, placement.Height);
        Assert.InRange(placement.Width, 2100.0, 2240.0);
        Assert.True(placement.Left > 0.0);
        Assert.True(placement.Top > 0.0);
    }

    [Fact]
    public void SubsequentLaunch_RestoresSavedWindowSizePositionAndMaximizedState()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var virtualBounds = new Rect(0, 0, 3840, 1080);

        var savedNormal = new WindowPreferences
        {
            HasSavedState = true,
            IsMaximized = false,
            Width = 1620,
            Height = 920,
            Left = 2050,
            Top = 40
        };

        var restoredNormal = MainWindowPlacementHelper.ResolveInitialPlacement(
            savedNormal,
            fixedWidth: null,
            fixedHeight: null,
            primaryWorkArea: workArea,
            virtualScreenBounds: virtualBounds);

        Assert.Equal(WindowState.Normal, restoredNormal.WindowState);
        Assert.Equal(1620, restoredNormal.Width);
        Assert.Equal(920, restoredNormal.Height);
        Assert.Equal(2050, restoredNormal.Left);
        Assert.Equal(40, restoredNormal.Top);
        Assert.True(restoredNormal.ShouldPersistOnClose);

        // If the secondary monitor is unplugged, off-screen saved coordinates safely re-center on primary work area!
        var recentered = MainWindowPlacementHelper.ResolveInitialPlacement(
            savedNormal,
            fixedWidth: null,
            fixedHeight: null,
            primaryWorkArea: workArea,
            virtualScreenBounds: workArea);

        Assert.Equal(WindowState.Normal, recentered.WindowState);
        Assert.InRange(recentered.Left, 0, workArea.Width - recentered.Width);
        Assert.InRange(recentered.Top, 0, workArea.Height - recentered.Height);

        var savedMax = savedNormal.Clone();
        savedMax.IsMaximized = true;
        var restoredMax = MainWindowPlacementHelper.ResolveInitialPlacement(
            savedMax,
            fixedWidth: null,
            fixedHeight: null,
            primaryWorkArea: workArea,
            virtualScreenBounds: virtualBounds);

        Assert.Equal(WindowState.Maximized, restoredMax.WindowState);
        Assert.True(restoredMax.ShouldPersistOnClose);
    }

    [Fact]
    public void FixedScreenSizeOverride_ForcesExactWindowedDimensions_ClampsMinFloor_AndNeverPersistsOnClose()
    {
        var workArea = new Rect(0, 0, 2560, 1400);
        var savedMax = new WindowPreferences
        {
            HasSavedState = true,
            IsMaximized = true,
            Width = 1800,
            Height = 1000,
            Left = 100,
            Top = 50
        };

        var fixedPlacement = MainWindowPlacementHelper.ResolveInitialPlacement(
            saved: savedMax,
            fixedWidth: 1600,
            fixedHeight: 900,
            primaryWorkArea: workArea,
            virtualScreenBounds: workArea);

        Assert.Equal(WindowState.Normal, fixedPlacement.WindowState);
        Assert.Equal(1600, fixedPlacement.Width);
        Assert.Equal(900, fixedPlacement.Height);
        Assert.False(fixedPlacement.ShouldPersistOnClose);

        // Values below minimum console floor clamp cleanly to MinWindowWidth x MinWindowHeight.
        var clamped = MainWindowPlacementHelper.ResolveInitialPlacement(
            saved: savedMax,
            fixedWidth: 800,
            fixedHeight: 600,
            primaryWorkArea: workArea,
            virtualScreenBounds: workArea);

        Assert.Equal(MainWindowPlacementHelper.MinWindowWidth, clamped.Width);
        Assert.Equal(MainWindowPlacementHelper.MinWindowHeight, clamped.Height);
        Assert.False(clamped.ShouldPersistOnClose);
    }

    [Fact]
    public void UserSettingsStore_PersistsAndRestoresWindowPreferencesRoundTrip()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-winprefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new UserSettingsStore(Path.Combine(tempDir, "user-settings.json"));
            var initial = store.Load();
            Assert.False(initial.Window.HasSavedState);

            initial.Window = new WindowPreferences
            {
                HasSavedState = true,
                IsMaximized = false,
                Width = 1680,
                Height = 940,
                Left = 120,
                Top = 60
            };
            store.Save(initial);

            var reloaded = store.Load();
            Assert.True(reloaded.Window.HasSavedState);
            Assert.False(reloaded.Window.IsMaximized);
            Assert.Equal(1680, reloaded.Window.Width);
            Assert.Equal(940, reloaded.Window.Height);
            Assert.Equal(120, reloaded.Window.Left);
            Assert.Equal(60, reloaded.Window.Top);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
