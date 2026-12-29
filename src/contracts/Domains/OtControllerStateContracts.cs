using System.Text.Json.Serialization;
using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Bounded per-controller operational event / ANSI SOE trip / cyber-block log entry (BL-153).
/// </summary>
public sealed record OtControllerEventRecord(
    long Tick,
    string Code,
    string Category,
    string Summary,
    string? Detail = null);

/// <summary>
/// Persisted Tier-3 OT controller runtime state owned by each engine (zero cross-engine imports, BL-153).
/// Covers soft/hardware faults, reboot countdown, RTU polling/buffer health, PLC self-test summary,
/// IED ANSI 86 lockout, PIDS/PACS overrides, OT-IDS segment isolation, and a bounded event log.
/// </summary>
public sealed record OtControllerRuntimeState(
    string ControllerModuleId,
    bool SoftFaultActive = false,
    bool HardwareFaultActive = false,
    int RebootTicksRemaining = 0,
    bool RebootInducedSafeStop = false,
    double PollSuccessPct = 100.0,
    int BufferedFrameCount = 0,
    bool BufferStalled = false,
    long LastSelfTestTick = 0,
    string? LastSelfTestSummary = null,
    bool Ansi86LockoutLatched = false,
    bool Ansi86PermanentFault = false,
    string? Ansi86TripCode = null,
    string? Ansi86TripSummary = null,
    bool PidsZoneBypassed = false,
    bool PacsAccessLockdown = false,
    bool OtIdsSegmentIsolated = false,
    int OtIdsBlockedProbeCount = 0,
    IReadOnlyList<OtControllerEventRecord>? EventLog = null)
{
    public const int DefaultMaxEventLogEntries = 16;

    [JsonIgnore]
    public bool HasActiveOverride =>
        PidsZoneBypassed || PacsAccessLockdown || OtIdsSegmentIsolated || Ansi86LockoutLatched;

    [JsonIgnore]
    public IReadOnlyList<OtControllerEventRecord> SafeEventLog =>
        EventLog ?? Array.Empty<OtControllerEventRecord>();

    public OtControllerRuntimeState WithAppendedEvent(
        OtControllerEventRecord entry,
        int maxEntries = DefaultMaxEventLogEntries)
    {
        int cap = Math.Max(1, maxEntries);
        var current = SafeEventLog;
        var next = new List<OtControllerEventRecord>(Math.Min(cap, current.Count + 1));
        int skip = Math.Max(0, current.Count + 1 - cap);
        for (int i = skip; i < current.Count; i++)
        {
            next.Add(current[i]);
        }
        next.Add(entry);
        return this with { EventLog = next };
    }
}

/// <summary>
/// Shared policy helpers for Tier-3 OT controller roles, IED mapping, and legacy-save backfill (BL-153).
/// </summary>
public static class OtControllerPolicy
{
    public const int DefaultRebootDurationTicks = 2;

    /// <summary>
    /// Returns true for control-critical controllers where a live reboot must warn and force
    /// a brief safe-stop/standby cycle on the host asset (PLCs, IEDs, and safety brake I/O).
    /// Telemetry-only RTUs, non-safety I/O modules, PIDS/PACS panels, and OT-IDS gateways reboot live.
    /// </summary>
    public static bool IsControlCritical(ControllerModuleDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (def.Kind is ControllerModuleKind.PLC or ControllerModuleKind.IED)
        {
            return true;
        }

        return def.Kind == ControllerModuleKind.IO_MODULE
            && (string.Equals(def.ComponentKey, "braking", StringComparison.OrdinalIgnoreCase)
                || def.ControllerModuleId.EndsWith("-IO-BRAK", StringComparison.OrdinalIgnoreCase));
    }

    public static string? ResolveIedModuleIdForAsset(string? assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId)) return null;
        string upper = assetId.Trim().ToUpperInvariant();
        if (upper == "SUB-001") return PlantControllerIds.SubIedPoi;
        if (upper.StartsWith("FDR-", StringComparison.Ordinal)) return PlantControllerIds.FeederIed(upper);
        return null;
    }

    public static IReadOnlyList<OtControllerRuntimeState> EnsureStates(
        IReadOnlyList<OtControllerRuntimeState>? existing,
        IReadOnlyList<ControllerModuleDefinition> defs)
    {
        Dictionary<string, OtControllerRuntimeState>? byId = null;
        if (existing is { Count: > 0 })
        {
            byId = new Dictionary<string, OtControllerRuntimeState>(existing.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var st in existing)
            {
                if (!string.IsNullOrWhiteSpace(st.ControllerModuleId))
                {
                    byId[st.ControllerModuleId] = st;
                }
            }
        }

        var result = new List<OtControllerRuntimeState>(defs.Count);
        foreach (var def in defs)
        {
            if (byId is not null && byId.TryGetValue(def.ControllerModuleId, out var match))
            {
                result.Add(match);
            }
            else
            {
                result.Add(new OtControllerRuntimeState(def.ControllerModuleId));
            }
        }

        return result;
    }

    public static OtControllerRuntimeState? FindState(
        IReadOnlyList<OtControllerRuntimeState>? states,
        string? controllerModuleId)
    {
        if (states is null || states.Count == 0 || string.IsNullOrWhiteSpace(controllerModuleId))
        {
            return null;
        }

        for (int i = 0; i < states.Count; i++)
        {
            if (string.Equals(states[i].ControllerModuleId, controllerModuleId, StringComparison.OrdinalIgnoreCase))
            {
                return states[i];
            }
        }

        return null;
    }

    public static string? ResolveCommandControllerModuleId(CommandEnvelope cmd)
    {
        if (cmd.Payload.TryGetValue("controllerModuleId", out string? pid) && !string.IsNullOrWhiteSpace(pid))
        {
            return pid.Trim();
        }

        if (!string.IsNullOrWhiteSpace(cmd.TargetEntityId))
        {
            return cmd.TargetEntityId.Trim();
        }

        return null;
    }

    public static bool IsControllerCommand(CommandType commandType) => commandType is
        CommandType.REBOOT_OT_CONTROLLER
        or CommandType.RUN_CONTROLLER_DIAGNOSTIC
        or CommandType.FORCE_POLL_RTU
        or CommandType.RESET_IED_86_LOCKOUT
        or CommandType.SET_PIDS_ZONE_BYPASS
        or CommandType.SET_PACS_ACCESS_CONTROL
        or CommandType.SET_OT_IDS_ISOLATION
        or CommandType.DEBUG_SET_CONTROLLER_STATE;

    public static SupervisionHealthState ResolveSupervisionOverride(
        OtControllerRuntimeState? state,
        SupervisionHealthState baseState)
    {
        if (state is null) return baseState;
        if (state.HardwareFaultActive) return SupervisionHealthState.WATCHDOG_FAULT;
        if (state.RebootTicksRemaining > 0) return SupervisionHealthState.ISOLATED_RESTARTING;
        if (state.OtIdsSegmentIsolated || state.SoftFaultActive) return SupervisionHealthState.COMMS_LOSS;
        if (state.BufferStalled && baseState == SupervisionHealthState.ONLINE) return SupervisionHealthState.DEGRADED;
        return baseState;
    }

    public static IReadOnlyList<OtControllerRuntimeState> NormalizeLegacyStates(
        IReadOnlyList<OtControllerRuntimeState>? states,
        out bool changed)
    {
        changed = false;
        if (states is null || states.Count == 0)
        {
            return states ?? Array.Empty<OtControllerRuntimeState>();
        }

        var next = new List<OtControllerRuntimeState>(states.Count);
        foreach (var st in states)
        {
            double clampedPoll = double.IsFinite(st.PollSuccessPct)
                ? Math.Clamp(st.PollSuccessPct, 0.0, 100.0)
                : 100.0;
            int clampedReboot = Math.Max(0, st.RebootTicksRemaining);
            int clampedFrames = Math.Max(0, st.BufferedFrameCount);
            int clampedBlocked = Math.Max(0, st.OtIdsBlockedProbeCount);
            long clampedTestTick = Math.Max(0L, st.LastSelfTestTick);
            if (Math.Abs(clampedPoll - st.PollSuccessPct) > 0.0001
                || clampedReboot != st.RebootTicksRemaining
                || clampedFrames != st.BufferedFrameCount
                || clampedBlocked != st.OtIdsBlockedProbeCount
                || clampedTestTick != st.LastSelfTestTick)
            {
                changed = true;
                next.Add(st with
                {
                    PollSuccessPct = clampedPoll,
                    RebootTicksRemaining = clampedReboot,
                    BufferedFrameCount = clampedFrames,
                    OtIdsBlockedProbeCount = clampedBlocked,
                    LastSelfTestTick = clampedTestTick
                });
            }
            else
            {
                next.Add(st);
            }
        }

        return next;
    }
}
