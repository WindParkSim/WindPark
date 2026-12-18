using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class MapSelectorViewModelTests
{
    [Fact]
    public void MapSelectorViewModel_DiscoversAll8UsStateMapsInCanonicalOrderWithTexasDefaultAndFriendlyBadges()
    {
        var vm = new MapSelectorViewModel();

        Assert.Equal(8, vm.Maps.Count);
        Assert.True(vm.CanStartCareer);
        Assert.Contains("8 US-STATE", vm.HeaderTitle, StringComparison.OrdinalIgnoreCase);

        // Canonical difficulty order: TUTORIAL (Texas Beginner) -> STANDARD (Nebraska Intermediate) -> CHALLENGE -> EXTREME.
        Assert.Equal("texas-high-plains", vm.Maps[0].MapId);
        Assert.Equal("BEGINNER", vm.Maps[0].DifficultyBadge);
        Assert.Equal("texas-high-plains", vm.SelectedMap!.MapId);

        Assert.Equal("nebraska-great-plains", vm.Maps[1].MapId);
        Assert.Equal("INTERMEDIATE", vm.Maps[1].DifficultyBadge);

        var nevada = Assert.Single(vm.Maps, m => m.MapId == "nevada-mojave-desert");
        Assert.Equal("CHALLENGE", nevada.DifficultyBadge);
        Assert.Contains("FROM SCRATCH", nevada.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);

        var california = Assert.Single(vm.Maps, m => m.MapId == "california-coastal-basin");
        Assert.Equal("EXTREME", california.DifficultyBadge);
        Assert.Contains("AGED LEGACY", california.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);

        var virginia = Assert.Single(vm.Maps, m => m.MapId == "virginia-atlantic-offshore");
        Assert.Equal("OFFSHORE", virginia.AccessModeBadge);
        Assert.Equal("EXTREME", virginia.DifficultyBadge);

        vm.SelectedMap = virginia;
        Assert.Contains("Virginia", vm.SelectedFooterSummary, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.GenerateFreshWorldSeed() >= 10_000);
    }
}
