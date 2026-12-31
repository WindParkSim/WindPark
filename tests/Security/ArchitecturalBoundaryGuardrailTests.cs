using System.Reflection;
using WindPark.Adapters.CommandRouter;
using WindPark.Contracts.Common;
using WindPark.Core.Orchestrator;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Security;

/// <summary>
/// BL-119 Wave 1 (Suite 5): Permanent automated architectural boundary &amp; command-wiring guardrails.
/// Enforces unidirectional dependency flow (zero cross-engine imports, zero Engine-to-UI/Adapters/Core leakage)
/// and ensures every CommandType enum value is accounted for across CommandRouter and engine handlers.
/// </summary>
public sealed class ArchitecturalBoundaryGuardrailTests
{
    private static readonly Assembly[] EngineAssemblies =
    [
        typeof(WeatherSiteEngine).Assembly,
        typeof(TurbineSubsystemsEngine).Assembly,
        typeof(PlantBessGridEngine).Assembly,
        typeof(WorkFleetEmergencyEngine).Assembly,
        typeof(ChaosEngine).Assembly
    ];

    private static readonly string[] ForbiddenUiAssemblies =
    [
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase",
        "System.Xaml",
        "WindPark.UI",
        "WindPark.App"
    ];

    [Fact]
    public void SimulationEngines_ReferenceOnlyWindParkContracts_WithZeroCrossEngineOrCoreImports()
    {
        foreach (var engineAsm in EngineAssemblies)
        {
            string asmName = engineAsm.GetName().Name ?? engineAsm.FullName ?? "<unknown>";
            var windParkRefs = engineAsm.GetReferencedAssemblies()
                .Select(static r => r.Name ?? string.Empty)
                .Where(static n => n.StartsWith("WindPark.", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Assert.Equal(["WindPark.Contracts"], windParkRefs);

            var uiRefs = engineAsm.GetReferencedAssemblies()
                .Select(static r => r.Name ?? string.Empty)
                .Where(n => ForbiddenUiAssemblies.Contains(n, StringComparer.OrdinalIgnoreCase))
                .ToList();
            Assert.Empty(uiRefs);
        }
    }

    [Fact]
    public void ContractsCoreAndAdapters_ObeyStrictUnidirectionalLayering_WithZeroUiLeakage()
    {
        var contractsAsm = typeof(CommandEnvelope).Assembly;
        var persistenceAsm = typeof(WindPark.Persistence.SaveSlotRepository).Assembly;
        var coreAsm = typeof(SimulationOrchestrator).Assembly;
        var adaptersAsm = typeof(CommandRouter).Assembly;

        var contractsRefs = contractsAsm.GetReferencedAssemblies()
            .Select(static r => r.Name ?? string.Empty)
            .Where(static n => n.StartsWith("WindPark.", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(contractsRefs);

        var persistenceRefs = persistenceAsm.GetReferencedAssemblies()
            .Select(static r => r.Name ?? string.Empty)
            .Where(static n => n.StartsWith("WindPark.", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(["WindPark.Contracts"], persistenceRefs);

        var coreRefs = coreAsm.GetReferencedAssemblies()
            .Select(static r => r.Name ?? string.Empty)
            .Where(static n => n.StartsWith("WindPark.", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(["WindPark.Contracts"], coreRefs);

        var adaptersRefs = adaptersAsm.GetReferencedAssemblies()
            .Select(static r => r.Name ?? string.Empty)
            .Where(static n => n.StartsWith("WindPark.", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(["WindPark.Contracts", "WindPark.Core", "WindPark.Persistence"], adaptersRefs);

        foreach (var nonUiAsm in new[] { contractsAsm, persistenceAsm, coreAsm, adaptersAsm })
        {
            var uiRefs = nonUiAsm.GetReferencedAssemblies()
                .Select(static r => r.Name ?? string.Empty)
                .Where(n => ForbiddenUiAssemblies.Contains(n, StringComparer.OrdinalIgnoreCase))
                .ToList();
            Assert.Empty(uiRefs);
        }
    }

    [Fact]
    public void CommandRouter_RejectsEveryCommandTypeTargetingChaosEngine_AndEnforcesEnvelopePreconditions()
    {
        var allCommandTypes = Enum.GetValues<CommandType>();
        Assert.True(allCommandTypes.Length >= 70, $"Expected >= 70 canonical CommandTypes, found {allCommandTypes.Length}.");

        foreach (var cmdType in allCommandTypes)
        {
            var chaosCmd = new CommandEnvelope(
                CommandId: $"chaos-block-{cmdType}",
                IssuedAtTick: 1,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.CHAOS_ENGINE,
                TargetEntityId: "TUR-001",
                CommandType: cmdType,
                Payload: new Dictionary<string, string>());

            var result = CommandRouter.Validate(chaosCmd);
            Assert.False(result.IsValid, $"CommandRouter MUST reject {cmdType} when targeting CHAOS_ENGINE.");
        }

        // Empty CommandId and negative tick must also be rejected cleanly.
        var emptyId = new CommandEnvelope(
            CommandId: "   ",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.COMMAND_TURBINE_RESTART,
            Payload: new Dictionary<string, string>());
        Assert.False(CommandRouter.Validate(emptyId).IsValid);

        var negTick = new CommandEnvelope(
            CommandId: "cmd-neg",
            IssuedAtTick: -1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.COMMAND_TURBINE_RESTART,
            Payload: new Dictionary<string, string>());
        Assert.False(CommandRouter.Validate(negTick).IsValid);
    }

    [Fact]
    public void EveryCommandType_IsExplicitlyAccountedForInActionCatalogOrKnownNonActionCommandSet()
    {
        // Commands that intentionally do not map to an ACTION_BTN visual lifecycle (session/log/dialog/debug/reserved).
        var nonActionButtonCommands = new HashSet<CommandType>
        {
            // Dialog / modal / session-only / work-order / fleet / alarm-log commands
            CommandType.ORDER_TURBINE_RETROFIT,
            CommandType.RENAME_TURBINE,
            CommandType.SET_WAKE_STEERING_OFFSET,
            CommandType.SET_CURTAILMENT_MODE,
            CommandType.ACKNOWLEDGE_AUTHORITY_FINE,
            CommandType.REBOOT_SENSOR,
            CommandType.SET_BESS_EMS_RULES,
            CommandType.SET_ECONOMIC_CURTAILMENT_RULE,
            CommandType.SET_MANUAL_POI_CAP,
            CommandType.ENFORCE_EXCLUSION_LOCKOUT,
            CommandType.CREATE_WORK_ORDER,
            CommandType.APPROVE_WORK_ORDER,
            CommandType.UPDATE_WORK_ORDER_PRIORITY,
            CommandType.UPDATE_WORK_ORDER_METADATA,
            CommandType.CANCEL_WORK_ORDER,
            CommandType.EXPEDITE_WORK_ORDER,
            CommandType.HIRE_PLANT_CREW,
            CommandType.DISMISS_PLANT_CREW,
            CommandType.ORDER_CREW_REST,
            CommandType.RENAME_PLANT_CREW,
            CommandType.BOOK_INSPECTION_SERVICE,
            CommandType.DISPATCH_EMERGENCY_SERVICE,
            CommandType.ORDER_NEW_TURBINE,
            CommandType.ORDER_TURBINE_REPOWER,
            CommandType.ORDER_SUBSTATION_UPGRADE,
            CommandType.ORDER_NEW_BESS_RACK,
            CommandType.ORDER_PLANT_UPGRADE,
            CommandType.ACCEPT_CONTRACT,
            CommandType.ABANDON_CONTRACT,
            CommandType.ACKNOWLEDGE_ALARM,
            CommandType.REACTIVATE_ALARM,
            CommandType.ADD_OPERATIONAL_LOG_NOTE,
            // Debug-only commands
            CommandType.DEBUG_SET_WEATHER,
            CommandType.DEBUG_INJECT_TURBINE_FAULT,
            CommandType.DEBUG_CLEAR_TURBINE_FAULTS,
            CommandType.DEBUG_SET_SENSOR_STATE,
            CommandType.DEBUG_WORKFORCE_OVERRIDE,
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            CommandType.DEBUG_SECURITY_OVERRIDE,
            CommandType.DEBUG_TRIGGER_EVENT,
            CommandType.DEBUG_TRIGGER_WRENCH,
            // Reserved / currently unimplemented schema commands (explicitly tracked so dead commands never grow silently)
            CommandType.ACTIVATE_FIRE_SUPPRESSION,
            CommandType.SCHEDULE_OFFLINE_WINDOW,
            CommandType.HIRE_EXTERNAL_SPECIALIST,
            CommandType.SHELVE_ALARM
        };

        var payloadHints = new Dictionary<CommandType, Dictionary<string, string>>
        {
            [CommandType.SET_TURBINE_DERATE_CAP] = new() { ["derateCapPct"] = "100" },
            [CommandType.SET_TURBINE_PITCH_ALGORITHM] = new() { ["algorithm"] = "STANDARD_PID" },
            [CommandType.SET_TURBINE_BLADE_HEATER_MODE] = new() { ["mode"] = "AUTO" },
            [CommandType.SET_TURBINE_HVAC_MODE] = new() { ["mode"] = "AUTO" },
            [CommandType.SET_TURBINE_HVAC_COOLING_MODE] = new() { ["mode"] = "AUTO" },
            [CommandType.SET_TURBINE_HIGH_WIND_MODE] = new() { ["mode"] = "STANDARD" },
            [CommandType.SET_TURBINE_REACTIVE_MODE] = new() { ["mode"] = "AUTO_AVR" },
            [CommandType.SET_TURBINE_ENV_OVERRIDES] = new() { ["bladeHeaterMode"] = "AUTO" },
            [CommandType.SET_BESS_PCS_MODE] = new() { ["mode"] = "IDLE" },
            [CommandType.SET_AUX_BLACK_START_SOURCE] = new() { ["source"] = "GRID_STATION_SERVICE" },
            [CommandType.SET_PLANT_POSTURE] = new() { ["posture"] = "NORMAL_AUTO_DISPATCH" }
        };

        var unaccounted = new List<CommandType>();
        foreach (var cmdType in Enum.GetValues<CommandType>())
        {
            if (nonActionButtonCommands.Contains(cmdType))
            {
                continue;
            }

            var env = new CommandEnvelope(
                CommandId: $"cat-{cmdType}",
                IssuedAtTick: 1,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: cmdType,
                Payload: payloadHints.TryGetValue(cmdType, out var p) ? p : new Dictionary<string, string>());

            var resolved = ActionButtonCatalog.Resolve(env);
            if (resolved is null)
            {
                unaccounted.Add(cmdType);
            }
        }

        Assert.Empty(unaccounted);
    }
}
