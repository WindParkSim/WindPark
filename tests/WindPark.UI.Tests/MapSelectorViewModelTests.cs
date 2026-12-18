using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class MapSelectorViewModelTests
{
    [Fact]
    public void MapSelectorViewModel_DiscoversAll7UsStateMapsWithDistinctArchetypesAndFreshSeeds()
    {
        var vm = new MapSelectorViewModel();

        Assert.Equal(7, vm.Maps.Count);
        Assert.True(vm.CanStartCareer);
        Assert.Equal("nebraska-great-plains", vm.SelectedMap!.MapId);

        var nevada = Assert.Single(vm.Maps, m => m.MapId == "nevada-mojave-desert");
        Assert.Contains("FROM SCRATCH", nevada.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);

        var california = Assert.Single(vm.Maps, m => m.MapId == "california-coastal-basin");
        Assert.Contains("AGED LEGACY", california.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);

        var virginia = Assert.Single(vm.Maps, m => m.MapId == "virginia-atlantic-offshore");
        Assert.Equal("OFFSHORE", virginia.AccessModeBadge);

        vm.SelectedMap = virginia;
        Assert.Contains("Virginia", vm.SelectedFooterSummary, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.GenerateFreshWorldSeed() >= 10_000);
    }
}
