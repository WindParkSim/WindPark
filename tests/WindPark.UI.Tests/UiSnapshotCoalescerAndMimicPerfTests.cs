using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.UI.Helpers;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class UiSnapshotCoalescerAndMimicPerfTests
{
    [Fact]
    public void UiSnapshotCoalescer_CollapsesBurstOf48SnapshotsIntoSingleLatestApply()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var baseSnapshot = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());

        var scheduled = new Queue<Action>();
        var appliedTicks = new List<long>();
        var coalescer = new UiSnapshotCoalescer(
            schedule: work => scheduled.Enqueue(work),
            apply: snap => appliedTicks.Add(snap.Tick));

        for (int i = 1; i <= 48; i++)
        {
            coalescer.Post(baseSnapshot with { Tick = i });
        }

        // Only ONE UI dispatch should have been queued for the entire 48-snapshot burst.
        Assert.Single(scheduled);
        scheduled.Dequeue().Invoke();

        Assert.Single(appliedTicks);
        Assert.Equal(48, appliedTicks[0]);

        // Posting during an active apply must schedule exactly one follow-up pass.
        int reentrantScheduled = 0;
        var reentrantTicks = new List<long>();
        UiSnapshotCoalescer? reentrant = null;
        reentrant = new UiSnapshotCoalescer(
            schedule: work =>
            {
                reentrantScheduled++;
                scheduled.Enqueue(work);
            },
            apply: snap =>
            {
                reentrantTicks.Add(snap.Tick);
                if (snap.Tick == 100)
                {
                    reentrant!.Post(baseSnapshot with { Tick = 101 });
                    reentrant.Post(baseSnapshot with { Tick = 102 });
                }
            });

        reentrant.Post(baseSnapshot with { Tick = 100 });
        Assert.Equal(1, reentrantScheduled);
        scheduled.Dequeue().Invoke();
        Assert.Equal(2, reentrantScheduled);
        scheduled.Dequeue().Invoke();

        Assert.Equal(new long[] { 100, 102 }, reentrantTicks);
    }

    [Fact]
    public void UiSnapshotCoalescer_CancelPreventsQueuedApplyAfterWindowClose()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var snapshot = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());

        var scheduled = new Queue<Action>();
        int applyCount = 0;
        var coalescer = new UiSnapshotCoalescer(
            schedule: work => scheduled.Enqueue(work),
            apply: _ => applyCount++);

        coalescer.Post(snapshot);
        coalescer.Cancel();
        coalescer.Post(snapshot with { Tick = 2 });

        while (scheduled.Count > 0)
        {
            scheduled.Dequeue().Invoke();
        }

        Assert.Equal(0, applyCount);
    }
}
