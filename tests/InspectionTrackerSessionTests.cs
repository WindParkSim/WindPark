using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class InspectionTrackerSessionTests
{
    private static readonly JsonSerializerOptions RoundTripJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task CustomTrackers_Crud_AutoResetOnWorkOrderCompleted_AndZeroAlarmsEmitted()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        initial = initial with
        {
            WeatherSite = initial.WeatherSite with { DayNumber = 15, MinuteOfDay = 480 }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orch = new SimulationOrchestrator(55101UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Inspection Tracker Test", orch);

        int changeEvents = 0;
        session.CustomInspectionTrackersChanged += () => changeEvents++;

        // 1. Add a custom tracker linked to pw-security-patrol at GAT-001 (marked Never tested)
        var added = session.AddCustomInspectionTracker(
            locationId: "GAT-001",
            description: "Bi-weekly South Gate Security Patrol",
            type: InspectionTrackerType.SAFETY,
            intervalDays: 14,
            linkedTemplateId: "pw-security-patrol",
            notes: "Check latch and perimeter camera sightline.",
            initialLastCompletedDay: null);

        Assert.NotNull(added);
        Assert.Equal("INSP-001", added!.TrackerId);
        Assert.Null(added.LastCompletedDay);
        Assert.Equal(1, changeEvents);

        // 2. Add an overdue manual "Other" tracker — verify zero SCADA alarms are generated for it!
        var overdueOther = session.AddCustomInspectionTracker(
            locationId: "ADM-001",
            description: "Control Room First-Aid Kit Check",
            type: InspectionTrackerType.OTHER,
            intervalDays: 7,
            linkedTemplateId: null,
            notes: null,
            initialLastCompletedDay: 1);

        Assert.NotNull(overdueOther);
        Assert.Equal("INSP-002", overdueOther!.TrackerId);

        int alarmsBefore = session.CurrentSnapshot.ActiveAlarms.Count;
        await session.StepOnceAsync();
        // No alarm code mentioning INSP- or inspection tracker should ever be emitted.
        Assert.DoesNotContain(session.CurrentSnapshot.ActiveAlarms, a =>
            (a.AlarmCode ?? string.Empty).StartsWith("INSP", StringComparison.OrdinalIgnoreCase)
            || a.Summary.Contains("First-Aid", StringComparison.OrdinalIgnoreCase));

        // 3. Submit a matching pw-security-patrol work order at GAT-001 (EMERGENCY priority for rapid completion, No LOTO)
        var submitRes = session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-patrol-gat001",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "GAT-001",
            CommandType: CommandType.CREATE_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["locationId"] = "GAT-001",
                ["priority"] = "EMERGENCY",
                ["workType"] = "LONGEVITY_INSPECTION",
                ["subsystem"] = "CIVIL_ROAD_PAD",
                ["schedulingMode"] = "EMERGENCY_EXPEDITED"
            }));
        Assert.True(submitRes.IsValid, submitRes.RejectionReason);

        // Step ticks until pw-security-patrol completes (~8 min stage + travel + 60 min patrol)
        bool autoResetObserved = false;
        for (int i = 0; i < 160; i++)
        {
            await session.StepOnceAsync();
            var tracker = session.GetCustomInspectionTrackers().Single(t => t.TrackerId == "INSP-001");
            if (tracker.LastCompletedDay.HasValue)
            {
                autoResetObserved = true;
                Assert.Equal(session.CurrentSnapshot.WeatherSite.DayNumber, tracker.LastCompletedDay.Value);
                break;
            }
        }
        Assert.True(autoResetObserved, "Expected INSP-001 LastCompletedDay to auto-reset upon pw-security-patrol completion.");

        // 4. Manual MarkCustomInspectionCompleted, Update, and Delete
        Assert.True(session.MarkCustomInspectionCompleted("INSP-002", session.CurrentSnapshot.WeatherSite.DayNumber));
        Assert.Equal(session.CurrentSnapshot.WeatherSite.DayNumber, session.GetCustomInspectionTrackers().Single(t => t.TrackerId == "INSP-002").LastCompletedDay);

        Assert.True(session.UpdateCustomInspectionTracker("INSP-002", "ADM-001", "Updated First-Aid & AED Check", InspectionTrackerType.SAFETY, 30, null, "Include AED pads"));
        var edited = session.GetCustomInspectionTrackers().Single(t => t.TrackerId == "INSP-002");
        Assert.Equal("Updated First-Aid & AED Check", edited.Description);
        Assert.Equal(InspectionTrackerType.SAFETY, edited.Type);
        Assert.Equal(30, edited.IntervalDays);

        // 5. Save / Load round-trip preserves trackers and next sequence ID
        var savedDoc = session.BuildSaveDocument("slot-1");
        string json = JsonSerializer.Serialize(savedDoc, RoundTripJsonOptions);
        var loadedDoc = JsonSerializer.Deserialize<SaveGameDocument>(json, RoundTripJsonOptions)!;
        var migrated = SaveGameMigrator.MigrateToCurrent(loadedDoc);

        await using var orch2 = new SimulationOrchestrator(55101UL, 1, migrated.State, engines, enforceWallClockWatchdog: false);
        await using var restored = new SimulationSessionHost("Restored Test", orch2, restoredBuffers: migrated.SessionBuffers);

        var restoredTrackers = restored.GetCustomInspectionTrackers();
        Assert.Equal(2, restoredTrackers.Count);
        Assert.Equal("Updated First-Aid & AED Check", restoredTrackers.Single(t => t.TrackerId == "INSP-002").Description);

        var nextAdded = restored.AddCustomInspectionTracker("SUB-001", "Yard Grounding Visual Check", InspectionTrackerType.SAFETY, 90);
        Assert.NotNull(nextAdded);
        Assert.Equal("INSP-003", nextAdded!.TrackerId);

        Assert.True(restored.DeleteCustomInspectionTracker("INSP-002"));
        Assert.Equal(2, restored.GetCustomInspectionTrackers().Count);
        Assert.True(alarmsBefore >= 0);
    }

    [Fact]
    public async Task LegacySaveWithoutCustomInspectionTrackers_MigratesCleanlyWithEmptyDefaults()
    {
        var initial = TestWorldFactory.Create();
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine()
        ];

        await using var orch = new SimulationOrchestrator(99001UL, 1, initial, engines, enforceWallClockWatchdog: false);
        var legacyBuffers = SaveGameMigrator.CreateEmptySessionBuffers();
        Assert.Null(legacyBuffers.CustomInspectionTrackers);
        Assert.Equal(1, legacyBuffers.CustomInspectionNextSequence);

        await using var session = new SimulationSessionHost("Legacy Save", orch, restoredBuffers: legacyBuffers);
        Assert.Empty(session.GetCustomInspectionTrackers());

        var first = session.AddCustomInspectionTracker("TUR-001", "Blade Visual Spot Check", InspectionTrackerType.MAINTENANCE, 45);
        Assert.NotNull(first);
        Assert.Equal("INSP-001", first!.TrackerId);
    }
}
