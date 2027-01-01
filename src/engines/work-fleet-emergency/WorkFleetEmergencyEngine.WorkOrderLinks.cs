using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private static void HandleUpdateWorkOrderMetadata(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted)
    {
        string? woId = cmd.Payload.TryGetValue("workOrderId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid.Trim()
            : cmd.TargetEntityId?.Trim();
        if (string.IsNullOrWhiteSpace(woId)) return;

        int idx = orders.FindIndex(o => string.Equals(o.WorkOrderId, woId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var wo = orders[idx];
        bool changedNotes = false;
        bool changedLinks = false;

        if (cmd.Payload.TryGetValue("operatorNotes", out var rawNotes))
        {
            string? sanitized = string.IsNullOrWhiteSpace(rawNotes) ? null : rawNotes.Trim();
            if (sanitized is { Length: > 1000 })
            {
                sanitized = sanitized[..1000];
            }
            if (!string.Equals(wo.OperatorNotes, sanitized, StringComparison.Ordinal))
            {
                orders[idx] = wo with { OperatorNotes = sanitized };
                wo = orders[idx];
                changedNotes = true;
            }
        }

        bool hasParentKey = cmd.Payload.TryGetValue("parentWorkOrderId", out var rawParent);
        bool hasChildrenKey = cmd.Payload.TryGetValue("linkedChildWorkOrderIds", out var rawChildren);
        bool hasAddChild = cmd.Payload.TryGetValue("addChildWorkOrderId", out var rawAddChild) && !string.IsNullOrWhiteSpace(rawAddChild);
        bool hasRemoveChild = cmd.Payload.TryGetValue("removeChildWorkOrderId", out var rawRemoveChild) && !string.IsNullOrWhiteSpace(rawRemoveChild);

        if (hasParentKey || hasChildrenKey || hasAddChild || hasRemoveChild)
        {
            string? desiredParent = hasParentKey
                ? (string.IsNullOrWhiteSpace(rawParent) ? null : rawParent.Trim())
                : wo.ParentWorkOrderId;

            List<string>? desiredChildren = null;
            bool replaceChildren = false;
            if (hasChildrenKey)
            {
                desiredChildren = ParseWorkOrderIdList(rawChildren);
                replaceChildren = true;
            }
            else if (hasAddChild || hasRemoveChild)
            {
                desiredChildren = CollectDirectChildIds(orders, wo.WorkOrderId);
                if (hasAddChild)
                {
                    string addId = rawAddChild!.Trim();
                    if (!desiredChildren.Contains(addId, StringComparer.OrdinalIgnoreCase))
                    {
                        desiredChildren.Add(addId);
                    }
                }
                if (hasRemoveChild)
                {
                    string remId = rawRemoveChild!.Trim();
                    desiredChildren.RemoveAll(c => string.Equals(c, remId, StringComparison.OrdinalIgnoreCase));
                }
                replaceChildren = true;
            }

            if (ApplyWorkOrderLinks(
                    orders,
                    wo.WorkOrderId,
                    desiredParent,
                    desiredChildren,
                    replaceParent: hasParentKey,
                    replaceChildren: replaceChildren,
                    out string? rejectReason))
            {
                changedLinks = true;
            }
            else if (!string.IsNullOrWhiteSpace(rejectReason))
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-link-rej-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "WORK_ORDER_LINK_REJECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-204",
                    Summary: $"{wo.TargetEntityId}: Ticket link update rejected for {wo.WorkOrderId}: {rejectReason}",
                    Metadata: new Dictionary<string, string>
                    {
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
        }

        if (changedNotes || changedLinks)
        {
            string detail = (changedNotes, changedLinks) switch
            {
                (true, true) => "operator notes and linked tickets updated",
                (true, false) => "operator notes updated",
                _ => "linked tickets updated"
            };
            emitted.Add(new EventEnvelope(
                EventId: $"wo-meta-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_METADATA_UPDATED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-106",
                Summary: $"{wo.TargetEntityId}: Work order {wo.WorkOrderId} {detail}.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Work Order Management Console",
                    ["workOrderId"] = wo.WorkOrderId
                }));
        }
    }

    private static string? ResolveValidatedRequestedCrewId(
        DispatchResourceType resourceType,
        IReadOnlyDictionary<string, string> payload,
        IReadOnlyList<CrewUnitState> roster,
        string? fallback = null,
        bool isContractWindTechDispatch = false,
        bool isSecurityContractorDispatch = false)
    {
        if (isSecurityContractorDispatch)
        {
            return CrewExperiencePolicy.SecurityContractorCrewId;
        }

        if (isContractWindTechDispatch)
        {
            return CrewExperiencePolicy.ContractWindTechCrewId;
        }

        if (resourceType != DispatchResourceType.PLANT_WORKFORCE)
        {
            return payload.TryGetValue("requestedCrewId", out var extReq)
                && CrewExperiencePolicy.IsSecurityContractor(extReq?.Trim())
                    ? CrewExperiencePolicy.SecurityContractorCrewId
                    : fallback;
        }

        if (!payload.TryGetValue("requestedCrewId", out var rawCrewId))
        {
            return fallback;
        }

        if (string.IsNullOrWhiteSpace(rawCrewId)
            || string.Equals(rawCrewId.Trim(), "AUTO", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string trimmed = rawCrewId.Trim();
        var match = roster.FirstOrDefault(c =>
            c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
            && !c.IsRemoteMutualAid
            && string.Equals(c.CrewId, trimmed, StringComparison.OrdinalIgnoreCase));
        return match?.CrewId;
    }

    private static bool IsTerminalWorkOrderStatus(WorkOrderStatus status) =>
        status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;

    private static List<string> ParseWorkOrderIdList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new List<string>();
        }

        return raw
            .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> CollectDirectChildIds(List<WorkOrderRecord> orders, string parentId)
    {
        var result = new List<string>();
        var parent = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, parentId, StringComparison.OrdinalIgnoreCase));
        if (parent?.LinkedChildWorkOrderIds is { Count: > 0 })
        {
            foreach (var cid in parent.LinkedChildWorkOrderIds)
            {
                if (!string.IsNullOrWhiteSpace(cid) && !result.Contains(cid, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(cid);
                }
            }
        }
        foreach (var o in orders)
        {
            if (string.Equals(o.ParentWorkOrderId, parentId, StringComparison.OrdinalIgnoreCase)
                && !result.Contains(o.WorkOrderId, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(o.WorkOrderId);
            }
        }
        return result;
    }

    private static bool ApplyWorkOrderLinks(
        List<WorkOrderRecord> orders,
        string selfId,
        string? desiredParentId,
        IReadOnlyList<string>? desiredChildIds,
        bool replaceParent,
        bool replaceChildren,
        out string? rejectionReason)
    {
        rejectionReason = null;
        int selfIdx = orders.FindIndex(o => string.Equals(o.WorkOrderId, selfId, StringComparison.OrdinalIgnoreCase));
        if (selfIdx < 0)
        {
            rejectionReason = $"Work order '{selfId}' not found.";
            return false;
        }

        var self = orders[selfIdx];
        string? effectiveParent = replaceParent
            ? (string.IsNullOrWhiteSpace(desiredParentId) ? null : desiredParentId.Trim())
            : self.ParentWorkOrderId;

        var existingChildren = CollectDirectChildIds(orders, self.WorkOrderId);
        var effectiveChildren = replaceChildren
            ? (desiredChildIds ?? Array.Empty<string>())
                .Where(static id => !string.IsNullOrWhiteSpace(id))
                .Select(static id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : existingChildren;

        // Validate newly requested parent (if set and changing).
        if (replaceParent && effectiveParent is not null)
        {
            if (string.Equals(effectiveParent, self.WorkOrderId, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = "A work order cannot be linked as its own parent.";
                return false;
            }

            var parentObj = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, effectiveParent, StringComparison.OrdinalIgnoreCase));
            if (parentObj is null)
            {
                rejectionReason = $"Parent ticket '{effectiveParent}' does not exist.";
                return false;
            }

            if (IsTerminalWorkOrderStatus(parentObj.Status))
            {
                rejectionReason = $"Parent ticket '{parentObj.WorkOrderId}' is already closed or failed ({parentObj.Status}).";
                return false;
            }

            effectiveParent = parentObj.WorkOrderId;
        }

        // Validate children (if replacing).
        var canonicalChildren = new List<string>(effectiveChildren.Count);
        foreach (var childId in effectiveChildren)
        {
            if (string.Equals(childId, self.WorkOrderId, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = "A work order cannot be linked as its own child.";
                return false;
            }

            var childObj = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, childId, StringComparison.OrdinalIgnoreCase));
            if (childObj is null)
            {
                if (replaceChildren)
                {
                    rejectionReason = $"Child ticket '{childId}' does not exist.";
                    return false;
                }
                continue;
            }

            bool isNewChild = !existingChildren.Contains(childObj.WorkOrderId, StringComparer.OrdinalIgnoreCase);
            if (replaceChildren && isNewChild && IsTerminalWorkOrderStatus(childObj.Status))
            {
                rejectionReason = $"Child ticket '{childObj.WorkOrderId}' is already closed or failed ({childObj.Status}).";
                return false;
            }

            canonicalChildren.Add(childObj.WorkOrderId);
        }

        // Reject identical parent and child.
        if (effectiveParent is not null
            && canonicalChildren.Contains(effectiveParent, StringComparer.OrdinalIgnoreCase))
        {
            rejectionReason = $"Ticket '{effectiveParent}' cannot be both parent and child of '{self.WorkOrderId}'.";
            return false;
        }

        // Reject direct or ancestor cycles: walking up from effectiveParent must never hit self or any child of self.
        if (effectiveParent is not null)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { self.WorkOrderId };
            string? cursor = effectiveParent;
            while (!string.IsNullOrWhiteSpace(cursor))
            {
                if (!visited.Add(cursor) || canonicalChildren.Contains(cursor, StringComparer.OrdinalIgnoreCase))
                {
                    rejectionReason = $"Linking '{effectiveParent}' as parent of '{self.WorkOrderId}' would create a cycle.";
                    return false;
                }

                var node = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, cursor, StringComparison.OrdinalIgnoreCase));
                cursor = node?.ParentWorkOrderId;
            }
        }

        // Also ensure no new child is already an ancestor of self.
        foreach (var childId in canonicalChildren)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { childId };
            string? cursor = self.WorkOrderId;
            while (!string.IsNullOrWhiteSpace(cursor))
            {
                if (!visited.Add(cursor))
                {
                    rejectionReason = $"Linking '{childId}' as child of '{self.WorkOrderId}' would create a cycle.";
                    return false;
                }
                var node = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, cursor, StringComparison.OrdinalIgnoreCase));
                cursor = string.Equals(cursor, self.WorkOrderId, StringComparison.OrdinalIgnoreCase)
                    ? effectiveParent
                    : node?.ParentWorkOrderId;
            }
        }

        // Apply parent change & sync old/new parents' LinkedChildWorkOrderIds.
        if (replaceParent)
        {
            if (!string.IsNullOrWhiteSpace(self.ParentWorkOrderId)
                && !string.Equals(self.ParentWorkOrderId, effectiveParent, StringComparison.OrdinalIgnoreCase))
            {
                RemoveChildReferenceFromParent(orders, self.ParentWorkOrderId, self.WorkOrderId);
            }

            if (!string.IsNullOrWhiteSpace(effectiveParent))
            {
                AddChildReferenceToParent(orders, effectiveParent, self.WorkOrderId);
            }

            orders[selfIdx] = orders[selfIdx] with { ParentWorkOrderId = effectiveParent };
        }

        // Apply children changes & sync each child's ParentWorkOrderId.
        if (replaceChildren)
        {
            foreach (var oldChild in existingChildren)
            {
                if (!canonicalChildren.Contains(oldChild, StringComparer.OrdinalIgnoreCase))
                {
                    int oldChildIdx = orders.FindIndex(o => string.Equals(o.WorkOrderId, oldChild, StringComparison.OrdinalIgnoreCase));
                    if (oldChildIdx >= 0 && string.Equals(orders[oldChildIdx].ParentWorkOrderId, self.WorkOrderId, StringComparison.OrdinalIgnoreCase))
                    {
                        orders[oldChildIdx] = orders[oldChildIdx] with { ParentWorkOrderId = null };
                    }
                }
            }

            foreach (var newChild in canonicalChildren)
            {
                int childIdx = orders.FindIndex(o => string.Equals(o.WorkOrderId, newChild, StringComparison.OrdinalIgnoreCase));
                if (childIdx >= 0)
                {
                    var childRec = orders[childIdx];
                    if (!string.IsNullOrWhiteSpace(childRec.ParentWorkOrderId)
                        && !string.Equals(childRec.ParentWorkOrderId, self.WorkOrderId, StringComparison.OrdinalIgnoreCase))
                    {
                        RemoveChildReferenceFromParent(orders, childRec.ParentWorkOrderId, childRec.WorkOrderId);
                    }
                    orders[childIdx] = childRec with { ParentWorkOrderId = self.WorkOrderId };
                }
            }

            orders[selfIdx] = orders[selfIdx] with
            {
                LinkedChildWorkOrderIds = canonicalChildren.Count > 0 ? canonicalChildren : null
            };
        }

        return true;
    }

    private static void AddChildReferenceToParent(List<WorkOrderRecord> orders, string parentId, string childId)
    {
        int pIdx = orders.FindIndex(o => string.Equals(o.WorkOrderId, parentId, StringComparison.OrdinalIgnoreCase));
        if (pIdx < 0) return;

        var list = CollectDirectChildIds(orders, parentId);
        if (!list.Contains(childId, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(childId);
        }
        orders[pIdx] = orders[pIdx] with { LinkedChildWorkOrderIds = list };
    }

    private static void RemoveChildReferenceFromParent(List<WorkOrderRecord> orders, string parentId, string childId)
    {
        int pIdx = orders.FindIndex(o => string.Equals(o.WorkOrderId, parentId, StringComparison.OrdinalIgnoreCase));
        if (pIdx < 0) return;

        var list = CollectDirectChildIds(orders, parentId);
        list.RemoveAll(c => string.Equals(c, childId, StringComparison.OrdinalIgnoreCase));
        orders[pIdx] = orders[pIdx] with { LinkedChildWorkOrderIds = list.Count > 0 ? list : null };
    }

}
