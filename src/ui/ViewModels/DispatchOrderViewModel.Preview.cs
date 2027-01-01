using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;

namespace WindPark.UI.ViewModels;

public sealed partial class DispatchOrderViewModel
{
    private void RefreshPreview()
    {
        var snap = _session.CurrentSnapshot;
        var roster = snap.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster(_catalog);
        var weather = snap.WeatherSite;

        (PreviewProviderBadge, PreviewProviderBrush, PreviewProviderBg) = SelectedResponderGroup switch
        {
            DispatchResponderGroup.EXTERNAL_CONTRACTOR => ("Contractor", BlueBrush, BlueBgBrush),
            DispatchResponderGroup.EMERGENCY_SERVICES => ("911 / USCG", RedBrush, RedBgBrush),
            _ => ("Plant Crew", TealBrush, TealBgBrush)
        };

        _previewPages.Clear();
        _currentPageIndex = 0;

        if (!CanDispatch || SelectedTemplate is null)
        {
            PreviewTitle = "Select a target scope, team, and work order template";
            PreviewDescription = "Select a project scope above and click Template... to choose a work order.";
            PreviewLocationLine = "--";
            PreviewOrientationLine = string.Empty;
            _metricCostDisplay = "--";
            _metricCostSubline = string.Empty;
            _metricTimingDisplay = "--";
            _metricTimingSubline = string.Empty;
            DueDateDisplay = "--";
            RebuildLinkedTicketRows();
            NotifyPreviewProperties();
            return;
        }

        PreviewTitle = DispatchPriorityFormatter.FormatTicketTitle(SelectedTemplate);
        PreviewDescription = SelectedTemplate.Description;

        bool expandsPlantWideChildren = SelectedTargetTier == DispatchTargetTier.PLANT_WIDE
            && !string.IsNullOrWhiteSpace(SelectedTemplate.PlantWideChildTemplateId);

        PreviewLocationLine = SelectedTargetTier switch
        {
            DispatchTargetTier.PLANT_WIDE when expandsPlantWideChildren => "PLANT  ›  SITE-WIDE (Master + linked child tickets)",
            DispatchTargetTier.PLANT_WIDE => "PLANT  ›  SITE-WIDE (Facility-wide work order)",
            DispatchTargetTier.CONTROLLER_SUBSYSTEM when SelectedController is not null => $"CTRLS  ›  {SelectedLocation!.LocationId}  ›  {SelectedController.ControllerModuleId}",
            DispatchTargetTier.SENSOR when SelectedSensor is not null => $"SENSR  ›  {SelectedLocation!.LocationId}  ›  {SelectedController?.ControllerModuleId ?? "CTRL"}  ›  {SelectedSensor.SensorId}",
            _ => $"{_selectedProjectScope.ProjectKey}  ›  {SelectedLocation!.CodedDisplayName}"
        };
        PreviewOrientationLine = SelectedTargetTier == DispatchTargetTier.PLANT_WIDE
            ? SiteWideLocation.RelativeOrientationNote
            : SelectedLocation!.RelativeOrientationNote;

        // Safety / LOTO badge + concise single-line detail
        if (SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            PreviewLotoBadge = "EMERGENCY ACCESS";
            PreviewLotoBrush = RedBrush;
            PreviewLotoBg = RedBgBrush;
            _safetyDetailText = "Specific LOC or UNIT required for 911 dispatch";
        }
        else if (SelectedTargetTier == DispatchTargetTier.PLANT_WIDE && SelectedTemplate.RequiresLoto)
        {
            PreviewLotoBadge = "PER-UNIT LOTO";
            PreviewLotoBrush = LotoBrush;
            PreviewLotoBg = LotoBgBrush;
            _safetyDetailText = "Park & LOTO required on each child asset";
        }
        else if (SelectedLocation?.LotoScope == LotoScope.TURBINE && SelectedTemplate.RequiresLoto)
        {
            PreviewLotoBadge = "TURBINE LOTO";
            PreviewLotoBrush = LotoBrush;
            PreviewLotoBg = LotoBgBrush;
            _safetyDetailText = "Requires turbine spin-down, park & LOTO";
        }
        else if (SelectedLocation?.LotoScope == LotoScope.ELECTRICAL_ASSET && SelectedTemplate.RequiresLoto)
        {
            PreviewLotoBadge = "ELECTRICAL LOTO";
            PreviewLotoBrush = LotoBrush;
            PreviewLotoBg = LotoBgBrush;
            _safetyDetailText = "Requires electrical isolation & LOTO";
        }
        else if (SelectedTemplate.NonRecallable)
        {
            PreviewLotoBadge = "NON-RECALLABLE";
            PreviewLotoBrush = AmberBrush;
            PreviewLotoBg = AmberBgBrush;
            _safetyDetailText = "No LOTO • Holds post through completion";
        }
        else
        {
            PreviewLotoBadge = "NO LOTO";
            PreviewLotoBrush = GreyBrush;
            PreviewLotoBg = GreyBgBrush;
            _safetyDetailText = SelectedTemplate.RequiresVehicleExit ? "Field entry • No isolation gate" : "Control room / vehicle access";
        }

        // Child targets for Tier-1 PLANT sweep preview
        List<string> plantChildTargets = expandsPlantWideChildren
            ? ResolvePlantWideChildTargetsForPreview(SelectedTemplate, weather.SiteAccessMode, snap.TurbineFleet.Turbines)
            : new List<string>();
        int multiplier = expandsPlantWideChildren ? Math.Max(1, plantChildTargets.Count) : 1;

        // Cost computation (BL-110 / BL-180: honor EXT-04 Wind Tech & EXT-05 Security Contractor pricing under Contractor team filter)
        bool isExt05Selected = SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
            && SelectedCrewAssignee is { IsAutoAssigned: false } selCrewPreview
            && CrewExperiencePolicy.IsSecurityContractor(selCrewPreview.CrewId)
            && CrewExperiencePolicy.CanSecurityContractorHandleTemplate(SelectedTemplate);
        bool isExt04Selected = !isExt05Selected
            && SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
            && CrewExperiencePolicy.CanContractWindTechHandleTemplate(SelectedTemplate);

        double perUnitCost;
        if (isExt05Selected && CrewExperiencePolicy.IsSecurityTestInspectionTemplate(SelectedTemplate.TemplateId))
        {
            double contractorMult = ResolveContractorDispatchMultiplier(_session.MapId);
            perUnitCost = CrewExperiencePolicy.ComputeSecurityContractorTestInspectionCostUsd(SelectedPriority, contractorMult, ScheduledLeadDays);
        }
        else if (isExt04Selected)
        {
            double contractorMult = ResolveContractorDispatchMultiplier(_session.MapId);
            double contractBase = CrewExperiencePolicy.ComputeContractWindTechJobCostUsd(SelectedTemplate.BaseCostUsd, contractorMult);
            double priMult = SelectedPriority switch
            {
                DispatchPriority.SCHEDULE => DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(ScheduledLeadDays)),
                DispatchPriority.EMERGENCY => DispatchPricingPolicy.EmergencyCostMultiplier,
                _ => DispatchPricingPolicy.NormalCostMultiplier
            };
            perUnitCost = Math.Round(contractBase * priMult, 2);
        }
        else
        {
            perUnitCost = ComputeTemplateCostUsd(SelectedTemplate, SelectedLocation, snap, SelectedPriority, ScheduledLeadDays);
        }
        double estCost = perUnitCost * multiplier;
        string scaleSuffix = expandsPlantWideChildren ? $" ({multiplier} child tickets)" : string.Empty;
        if (string.Equals(SelectedTemplate.TemplateId, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
        {
            var (gallonsNeeded, _) = DispatchPricingPolicy.ComputeDieselRefuelPricing(
                snap.PlantBessGrid.DieselFuelReservePct,
                snap.PlantBessGrid.DieselTankCapacityGal,
                SelectedPriority,
                ScheduledLeadDays);
            scaleSuffix = $" ({gallonsNeeded:N0} gal @ ${DispatchPricingPolicy.DieselBulkPricePerGallonUsd:F2}/gal)";
        }

        if (SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            _metricCostDisplay = "$0";
            _metricCostSubline = "Public Emergency Service (municipal false-dispatch policy)";
            PreviewCostLine = "$0 (Public Emergency Service)";
        }
        else if (estCost <= 0.0 && SelectedResourceType == DispatchResourceType.PLANT_WORKFORCE)
        {
            _metricCostDisplay = "$0";
            _metricCostSubline = SelectedTemplate.NonRecallable
                ? "Plant Workforce Payroll • 3h Non-Recallable Post"
                : $"Plant Workforce Payroll{scaleSuffix}";
            PreviewCostLine = $"$0 ({_metricCostSubline})";
        }
        else
        {
            double extraPct = DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(ScheduledLeadDays) * 100.0;
            string tierDesc = SelectedPriority switch
            {
                DispatchPriority.SCHEDULE => extraPct > 0.0
                    ? $"Scheduled (-20% + -{extraPct:F1}% lead)"
                    : "Scheduled (-20% base discount)",
                DispatchPriority.EMERGENCY => "Immediate (+85% expedite premium)",
                _ => "Normal (+15% standard response)"
            };
            string contractorPrefix = isExt05Selected
                ? "EXT-05 Security Contractor • "
                : (isExt04Selected ? "EXT-04 Contract Tech • " : string.Empty);
            _metricCostDisplay = $"${estCost:N0}";
            _metricCostSubline = contractorPrefix + (string.IsNullOrEmpty(scaleSuffix) ? tierDesc : $"{tierDesc}{scaleSuffix}");
            PreviewCostLine = $"${estCost:N0}{scaleSuffix}  •  {contractorPrefix}{tierDesc}";
        }

        // BL-011 Major-Component Parts & Heavy Crane / Jack-Up Vessel preview
        var logiSpec = MajorComponentLogisticsCatalog.ResolveForOrder(
            SelectedTemplate.TemplateId,
            SelectedTemplate.MappedWorkType,
            SelectedTemplate.MappedSubsystem,
            weather.SiteAccessMode);
        if (logiSpec is not null)
        {
            int etaMin = _expeditedFreight ? logiSpec.ExpeditedDeliveryMinutes : logiSpec.NormalDeliveryMinutes;
            string craneInfo = logiSpec.RequiresHeavyCrane
                ? $" • {logiSpec.CraneAssetLabel} ({logiSpec.CraneMobilizationMinutes / 60.0:F0}h mob, ${logiSpec.DailyStandbyRateUsd:N0}/day standby)"
                : string.Empty;
            PreviewLogisticsLine = $"Major Logistics: {logiSpec.ComponentName} | ETA {etaMin / 60.0:F0}h{craneInfo}";
            ExpediteCheckboxLabel = $"Expedited Freight (+${logiSpec.ExpediteFeeUsd:N0}: cuts ETA {logiSpec.NormalDeliveryMinutes / 60.0:F0}h to {logiSpec.ExpeditedDeliveryMinutes / 60.0:F0}h)";
            PreviewLogisticsVisibility = Visibility.Visible;
        }
        else
        {
            PreviewLogisticsLine = string.Empty;
            PreviewLogisticsVisibility = Visibility.Collapsed;
        }

        // Timing, Duration & Due Date computation (zero stamina-drain coaching!)
        int currentDay = Math.Max(1, weather.DayNumber);
        int currentMin = Math.Clamp(weather.MinuteOfDay, 0, 1439);
        static string FormatDur(int mins) => mins >= 120 ? $"{mins / 60.0:F1} hr" : $"{mins} min";

        if (SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            var localMatch = roster
                .Where(c => c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
                    && !c.IsRemoteMutualAid
                    && c.Status == CrewOperationalStatus.NOMINAL
                    && weather.FreeStreamWindSpeedMps <= c.WeatherWindLimitMps
                    && (SelectedTemplate.EmergencyRole != EmergencyUnitRole.NONE
                        ? c.EmergencyRole == SelectedTemplate.EmergencyRole
                        : c.EmergencyAgency == SelectedTemplate.EmergencyAgency))
                .OrderBy(c => c.BaseEtaMin)
                .FirstOrDefault();

            if (localMatch is not null)
            {
                int eta = localMatch.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER
                    ? localMatch.BaseEtaMin
                    : Math.Max(5, (int)Math.Round(localMatch.BaseEtaMin * Math.Max(1.0, weather.RoadTransitMultiplier)));
                _metricTimingDisplay = $"ETA ~{eta} min";
                _metricTimingSubline = $"Local 911 response • Road x{weather.RoadTransitMultiplier:F2}";
                DueDateDisplay = $"Immediate (~{eta} min ETA)";
                PreviewEtaLine = $"Immediate 911 Response • ETA ~{eta} min (Road x{weather.RoadTransitMultiplier:F2})";
            }
            else
            {
                int remoteEta = DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(snap.WorkEmergency.RemoteEmergencyActiveCount, weather.RoadTransitMultiplier);
                _metricTimingDisplay = $"ETA ~{remoteEta} min";
                _metricTimingSubline = "Regional Mutual Aid Pool overflow";
                DueDateDisplay = $"Immediate (~{remoteEta} min Mutual Aid)";
                PreviewEtaLine = $"Regional Mutual Aid Pool • Next ETA ~{remoteEta} min";
            }
            PreviewCrewAssignmentLine = "Auto Assigned";
            PreviewCrewNoticeBrush = RedBrush;
        }
        else
        {
            var underlyingPool = isExt04Selected
                ? DispatchResourceType.EXTERNAL_CONTRACTOR
                : SelectedTemplate.ResourceType;
            bool isDeskCall = string.Equals(SelectedTemplate.TemplateId, "pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase);
            bool keepFixedDur = SelectedTemplate.MappedWorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
                || CrewExperiencePolicy.IsSecuritySentryTemplate(SelectedTemplate.TemplateId);
            int estWorkMin = keepFixedDur
                ? SelectedTemplate.WorkDurationTicks
                : DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(SelectedTemplate.WorkDurationTicks, SelectedPriority);
            string modeTag = isDeskCall
                ? "Desk Call"
                : (SelectedTemplate.RequiresVehicleExit ? "Field Entry + Pack-Up" : "Vehicle-Only (No PACS)");

            if (SelectedPriority == DispatchPriority.SCHEDULE)
            {
                int targetDay = currentDay + ScheduledLeadDays;
                string timeStr = $"{currentMin / 60:D2}:{currentMin % 60:D2}";
                _metricTimingDisplay = $"Work ~{FormatDur(estWorkMin)}";
                _metricTimingSubline = $"Scheduled {ScheduledLeadDays}d lead • {modeTag}";
                DueDateDisplay = $"Day {targetDay} {timeStr} ({ScheduledLeadDays}d lead)";
                PreviewEtaLine = $"Scheduled Arrival: Day {targetDay} {timeStr} ({ScheduledLeadDays}d lead) • Work ~{FormatDur(estWorkMin)} ({modeTag})";
            }
            else if (SelectedPriority == DispatchPriority.NORMAL)
            {
                if (isDeskCall)
                {
                    _metricTimingDisplay = "~5 min briefing";
                    _metricTimingSubline = "Control-room NWS WFO call (all-weather)";
                    DueDateDisplay = "Today (~5 min)";
                    PreviewEtaLine = "Control-Room NWS WFO Briefing Call: ~5 min (all-weather)";
                }
                else
                {
                    bool isRapidSecurity = SelectedTemplate.NormalPlanningHoursMin == 0 && SelectedTemplate.NormalPlanningHoursMax <= 2;
                    double refStamina = ResolveRefStamina(roster, underlyingPool, snap.WorkEmergency.CrewFatiguePct);
                    var bounds = DispatchPricingPolicy.ComputeMobilizationBounds(
                        underlyingPool,
                        DispatchPriority.NORMAL,
                        refStamina,
                        weather.RoadTransitMultiplier,
                        isRapidSecurity,
                        SelectedTemplate.EffectiveStagingDelayMultiplier);
                    string stageStr = bounds.MaxStagingMin >= 120 ? $"<={bounds.MaxStagingMin / 60.0:F1} hr" : $"<={bounds.MaxStagingMin} min";
                    string onSiteStr = bounds.MaxTotalOnSiteMin >= 120 ? $"<={bounds.MaxTotalOnSiteMin / 60.0:F1} hr" : $"<={bounds.MaxTotalOnSiteMin} min";
                    _metricTimingDisplay = $"On-Site {onSiteStr} • ~{FormatDur(estWorkMin)}";
                    _metricTimingSubline = $"Stage {stageStr} • {modeTag}";
                    DueDateDisplay = $"Today (On-Site {onSiteStr})";
                    PreviewEtaLine = $"Normal Mobilization: Stage {stageStr} • On-Site {onSiteStr} • Work ~{FormatDur(estWorkMin)} ({modeTag})";
                }
            }
            else
            {
                var bounds = DispatchPricingPolicy.ComputeMobilizationBounds(
                    underlyingPool,
                    DispatchPriority.EMERGENCY,
                    plantStaminaPct: 80.0,
                    weather.RoadTransitMultiplier,
                    isRapidSecurity: false,
                    SelectedTemplate.EffectiveStagingDelayMultiplier);
                _metricTimingDisplay = $"On-Site <={FormatDur(bounds.MaxTotalOnSiteMin)} • ~{FormatDur(estWorkMin)}";
                _metricTimingSubline = $"Stage <={FormatDur(bounds.MaxStagingMin)} • {modeTag}";
                DueDateDisplay = $"Immediate (On-Site <={FormatDur(bounds.MaxTotalOnSiteMin)})";
                PreviewEtaLine = $"Immediate Mobilization: Stage <={FormatDur(bounds.MaxStagingMin)} • On-Site <={FormatDur(bounds.MaxTotalOnSiteMin)} • Work ~{FormatDur(estWorkMin)} ({modeTag})";
            }

            if (isExt04Selected)
            {
                var ext04Choice = AvailableCrewAssignees.FirstOrDefault(static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId));
                PreviewCrewAssignmentLine = ext04Choice?.DisplayLabel ?? "EXT-04 - Wind Technician Contractor";
            }
            else if (SelectedResponderGroup is DispatchResponderGroup.PLANT_WORKFORCE or DispatchResponderGroup.EXTERNAL_CONTRACTOR
                && SelectedCrewAssignee is { IsAutoAssigned: false } pinned)
            {
                PreviewCrewAssignmentLine = pinned.DisplayLabel;
            }
            else
            {
                PreviewCrewAssignmentLine = "Auto Assigned";
            }
            PreviewCrewNoticeBrush = TealBrush;
        }

        // Populate multi-ticket preview pages for Tier-1 PLANT Master + Child expansions
        if (expandsPlantWideChildren && plantChildTargets.Count > 0)
        {
            var childTemplate = DispatchCatalog.FindTemplate(SelectedTemplate.PlantWideChildTemplateId, _catalog) ?? SelectedTemplate;
            _previewPages.Add(new PreviewPageEntry(
                PreviewId: "MASTER-PREVIEW",
                RoleBadge: "MASTER",
                ProjectKey: "PLANT",
                ProjectTarget: "SITE-WIDE",
                TitleDisplay: PreviewTitle,
                CostDisplay: _metricCostDisplay,
                CostSubline: _metricCostSubline,
                TimingDisplay: _metricTimingDisplay,
                TimingSubline: $"{plantChildTargets.Count} child tickets generated",
                DescriptionDisplay: PreviewDescription,
                SafetyBadge: PreviewLotoBadge,
                SafetyBrush: PreviewLotoBrush,
                SafetyBg: PreviewLotoBg,
                SafetyDetail: _safetyDetailText));

            for (int i = 0; i < plantChildTargets.Count; i++)
            {
                string childTargetId = plantChildTargets[i];
                var childLoc = _allLocations.FirstOrDefault(l => string.Equals(l.LocationId, childTargetId, StringComparison.OrdinalIgnoreCase));
                string childProjectKey = childLoc?.ProjectKey ?? "UNIT";
                double childCost = ComputeTemplateCostUsd(childTemplate, childLoc, snap, SelectedPriority, ScheduledLeadDays);
                bool childNeedsLoto = childTemplate.RequiresLoto && childLoc?.RequiresLoto == true;
                string childSafety = childNeedsLoto
                    ? (childLoc!.LotoScope == LotoScope.ELECTRICAL_ASSET ? "ELECTRICAL LOTO" : "TURBINE LOTO")
                    : "NO LOTO";
                _previewPages.Add(new PreviewPageEntry(
                    PreviewId: $"CHILD-{i + 1:D2}-{childTargetId}",
                    RoleBadge: $"CHILD {i + 1}",
                    ProjectKey: childProjectKey,
                    ProjectTarget: childTargetId,
                    TitleDisplay: DispatchPriorityFormatter.FormatTicketTitle(childTemplate),
                    CostDisplay: $"${childCost:N0}",
                    CostSubline: childCost <= 0.0 ? "Plant Workforce Payroll" : "Included in Master Sweep Total",
                    TimingDisplay: $"Work ~{FormatDur(childTemplate.WorkDurationTicks)}",
                    TimingSubline: $"Child ticket for {childTargetId}",
                    DescriptionDisplay: childTemplate.Description,
                    SafetyBadge: childSafety,
                    SafetyBrush: childNeedsLoto ? LotoBrush : GreyBrush,
                    SafetyBg: childNeedsLoto ? LotoBgBrush : GreyBgBrush,
                    SafetyDetail: childNeedsLoto ? $"Isolation required on {childTargetId}" : $"No isolation gate on {childTargetId}"));
            }
        }

        RebuildLinkedTicketRows();
        NotifyPreviewProperties();
    }

    private void ApplyActivePreviewPage()
    {
        RebuildLinkedTicketRows();
        NotifyPreviewProperties();
    }

    private void RebuildLinkedTicketRows()
    {
        LinkedTickets.Clear();
        var snap = _session.CurrentSnapshot;
        var orders = snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();

        // If viewing a multi-ticket PLANT sweep preview page, show synthetic Master <-> Child relationships too
        if (_previewPages.Count > 1)
        {
            if (_currentPageIndex == 0)
            {
                for (int i = 1; i < _previewPages.Count; i++)
                {
                    var p = _previewPages[i];
                    LinkedTickets.Add(new TicketLinkedOrderRow(
                        WorkOrderId: p.PreviewId,
                        RelationshipBadge: p.RoleBadge,
                        DirectionText: "is parent of",
                        TargetEntityId: p.ProjectTarget,
                        TitleDisplay: $"{p.ProjectTarget} - {p.TitleDisplay}",
                        StatusDisplay: "PLANNED",
                        StatusBrush: BlueBrush,
                        StatusBg: BlueBgBrush,
                        CanRemove: false,
                        IsNavigable: true));
                }
            }
            else
            {
                var master = _previewPages[0];
                LinkedTickets.Add(new TicketLinkedOrderRow(
                    WorkOrderId: master.PreviewId,
                    RelationshipBadge: "MASTER",
                    DirectionText: "is child of",
                    TargetEntityId: master.ProjectTarget,
                    TitleDisplay: master.TitleDisplay,
                    StatusDisplay: "PLANNED",
                    StatusBrush: BlueBrush,
                    StatusBg: BlueBgBrush,
                    CanRemove: false,
                    IsNavigable: true));
            }
        }

        if (!string.IsNullOrWhiteSpace(_draftParentWorkOrderId))
        {
            var parent = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, _draftParentWorkOrderId, StringComparison.OrdinalIgnoreCase));
            var status = parent is not null
                ? WorkOrderStatusFormatter.Format(parent, snap.PlantBessGrid.PlantEmergencyActive, snap.PlantBessGrid.PlantEmergencyHoldMinutesRemaining)
                : null;
            LinkedTickets.Add(new TicketLinkedOrderRow(
                WorkOrderId: _draftParentWorkOrderId,
                RelationshipBadge: "PARENT",
                DirectionText: "is child of",
                TargetEntityId: parent?.TargetEntityId ?? "--",
                TitleDisplay: parent?.DisplayTitle ?? _draftParentWorkOrderId,
                StatusDisplay: status?.GridLabel ?? "ACTIVE",
                StatusBrush: status?.ForegroundBrush ?? BlueBrush,
                StatusBg: status?.BackgroundBrush ?? BlueBgBrush,
                CanRemove: true,
                IsNavigable: false));
        }

        foreach (var childId in _draftChildWorkOrderIds)
        {
            var child = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, childId, StringComparison.OrdinalIgnoreCase));
            var status = child is not null
                ? WorkOrderStatusFormatter.Format(child, snap.PlantBessGrid.PlantEmergencyActive, snap.PlantBessGrid.PlantEmergencyHoldMinutesRemaining)
                : null;
            LinkedTickets.Add(new TicketLinkedOrderRow(
                WorkOrderId: childId,
                RelationshipBadge: "CHILD",
                DirectionText: "is parent of",
                TargetEntityId: child?.TargetEntityId ?? "--",
                TitleDisplay: child?.DisplayTitle ?? childId,
                StatusDisplay: status?.GridLabel ?? "ACTIVE",
                StatusBrush: status?.ForegroundBrush ?? BlueBrush,
                StatusBg: status?.BackgroundBrush ?? BlueBgBrush,
                CanRemove: true,
                IsNavigable: false));
        }

        OnPropertyChanged(nameof(LinkedTicketsCountLabel));
        OnPropertyChanged(nameof(LinkedTicketsEmptyVisibility));

        ParentLinkedTickets.Clear();
        ChildLinkedTickets.Clear();
        foreach (var row in LinkedTickets)
        {
            if (string.Equals(row.DirectionText, "is child of", StringComparison.OrdinalIgnoreCase))
            {
                ParentLinkedTickets.Add(row);
            }
            else
            {
                ChildLinkedTickets.Add(row);
            }
        }
        OnPropertyChanged(nameof(ParentLinksGroupVisibility));
        OnPropertyChanged(nameof(ChildLinksGroupVisibility));
        OnPropertyChanged(nameof(ParentLinksGroupHeader));
        OnPropertyChanged(nameof(ChildLinksGroupHeader));
    }

    private void NotifyPreviewProperties()
    {
        OnPropertyChanged(nameof(BreadcrumbPlantWidePillVisibility));
        OnPropertyChanged(nameof(BreadcrumbPlantWidePillText));
        OnPropertyChanged(nameof(TemplateTriggerVisibility));
        OnPropertyChanged(nameof(TemplateCountSummary));
        OnPropertyChanged(nameof(CanLinkTicketsVisibility));
        OnPropertyChanged(nameof(MultiTicketPagerVisibility));
        OnPropertyChanged(nameof(MultiTicketRoleBadge));
        OnPropertyChanged(nameof(MultiTicketPageCounter));
        OnPropertyChanged(nameof(CanNavigatePrevPage));
        OnPropertyChanged(nameof(CanNavigateNextPage));
        OnPropertyChanged(nameof(DetailProjectKey));
        OnPropertyChanged(nameof(DetailProjectKeyBrush));
        OnPropertyChanged(nameof(DetailProjectKeyBg));
        OnPropertyChanged(nameof(DetailProjectKeyBorder));
        OnPropertyChanged(nameof(DetailProjectTarget));
        OnPropertyChanged(nameof(DetailStatusBadge));
        OnPropertyChanged(nameof(TicketTitleDisplay));
        OnPropertyChanged(nameof(TicketTitleCodeDisplay));
        OnPropertyChanged(nameof(TicketTitleNameDisplay));
        OnPropertyChanged(nameof(TicketDescriptionDisplay));
        OnPropertyChanged(nameof(DescriptionLocationMeta));
        OnPropertyChanged(nameof(DescriptionSiteAccessText));
        OnPropertyChanged(nameof(DescriptionSiteAccessVisibility));
        OnPropertyChanged(nameof(MetricCostDisplay));
        OnPropertyChanged(nameof(MetricCostBrush));
        OnPropertyChanged(nameof(MetricCostSubline));
        OnPropertyChanged(nameof(MetricTimingDisplay));
        OnPropertyChanged(nameof(MetricTimingSubline));
        OnPropertyChanged(nameof(SafetyBadge));
        OnPropertyChanged(nameof(SafetyBrush));
        OnPropertyChanged(nameof(SafetyBg));
        OnPropertyChanged(nameof(SafetyDetailText));
        OnPropertyChanged(nameof(LogisticsSectionVisibility));
        OnPropertyChanged(nameof(LogisticsSummaryText));
        OnPropertyChanged(nameof(CreateExpediteCheckVisibility));
        OnPropertyChanged(nameof(TeamReadOnlyBadge));
        OnPropertyChanged(nameof(TeamReadOnlyBrush));
        OnPropertyChanged(nameof(TeamReadOnlyBg));
        OnPropertyChanged(nameof(PriorityReadOnlyBadge));
        OnPropertyChanged(nameof(PriorityReadOnlyBrush));
        OnPropertyChanged(nameof(PriorityReadOnlyBg));
        OnPropertyChanged(nameof(TicketPriorityAccentBrush));
    }

    private static double ResolveContractorDispatchMultiplier(string? mapId) =>
        WindPark.Adapters.Catalog.MapCatalogAdapter.ResolveEconomyProfileSafe(mapId).ContractorDispatchMultiplier;

    private double ResolveRefStamina(
        IReadOnlyList<CrewUnitState> roster,
        DispatchResourceType pool,
        double fallbackStamina)
    {
        if (pool != DispatchResourceType.PLANT_WORKFORCE) return 80.0;
        if (SelectedCrewAssignee is { IsAutoAssigned: false } pinned)
        {
            var matched = roster.FirstOrDefault(c => string.Equals(c.CrewId, pinned.CrewId, StringComparison.OrdinalIgnoreCase));
            if (matched is not null) return matched.FatiguePct;
        }
        var bestNominal = roster
            .Where(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid && c.Status == CrewOperationalStatus.NOMINAL)
            .OrderByDescending(c => c.FatiguePct)
            .FirstOrDefault();
        return bestNominal?.FatiguePct ?? fallbackStamina;
    }

    private static double ComputeTemplateCostUsd(
        DispatchOrderTemplate template,
        SiteLocationDefinition? location,
        ScadaSnapshot snap,
        DispatchPriority priority,
        int leadDays)
    {
        if (template.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            || string.Equals(template.TemplateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
            || template.MappedWorkType == WorkOrderType.EMERGENCY_SAFETY_INSPECTION)
        {
            return 0.0;
        }

        if (string.Equals(template.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            var racks = snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            var targetRack = location is not null
                ? racks.FirstOrDefault(r => string.Equals(r.RackId, location.LocationId, StringComparison.OrdinalIgnoreCase))
                : null;
            targetRack ??= racks.OrderBy(static r => r.CellHealthPct).FirstOrDefault();
            double initialRackCapex = targetRack is not null && targetRack.InitialCapexUsd > 0.0
                ? targetRack.InitialCapexUsd
                : 240_000.0;
            return ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(initialRackCapex, template.BaseCostUsd);
        }

        if (string.Equals(template.TemplateId, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
        {
            var (_, bulkTotalUsd) = DispatchPricingPolicy.ComputeDieselRefuelPricing(
                snap.PlantBessGrid.DieselFuelReservePct,
                snap.PlantBessGrid.DieselTankCapacityGal,
                priority,
                leadDays);
            return bulkTotalUsd;
        }

        return DispatchPricingPolicy.ComputeEstimatedCostUsd(template, priority, leadDays);
    }

    private static List<string> ResolvePlantWideChildTargetsForPreview(
        DispatchOrderTemplate template,
        SiteAccessMode accessMode,
        IReadOnlyList<TurbineUnitState> turbines)
    {
        var scope = template.PlantWideChildScope ?? PlantWideChildScope.ALL_TURBINES;
        return scope switch
        {
            PlantWideChildScope.ALL_TURBINES => turbines
                .OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
                .Select(static t => t.TurbineId)
                .ToList(),
            PlantWideChildScope.PERIMETER_ZONES => accessMode == SiteAccessMode.OFFSHORE
                ? ["SUB-001", "MET-001", "ADM-001"]
                : (string.Equals(template.TemplateId, "pw-site-grounds-wildlife-survey", StringComparison.OrdinalIgnoreCase)
                    ? ["FNC-001", "FNC-002", "CLV-001", "ROD-001", "MET-001"]
                    : ["GAT-001", "GAT-002", "FNC-001", "FNC-002"]),
            PlantWideChildScope.ALL_ASSETS => turbines
                .OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
                .Select(static t => t.TurbineId)
                .Concat(["SUB-001", "BES-001"])
                .ToList(),
            _ => turbines.Select(static t => t.TurbineId).ToList()
        };
    }

    private sealed record PreviewPageEntry(
        string PreviewId,
        string RoleBadge,
        string ProjectKey,
        string ProjectTarget,
        string TitleDisplay,
        string CostDisplay,
        string CostSubline,
        string TimingDisplay,
        string TimingSubline,
        string DescriptionDisplay,
        string SafetyBadge,
        Brush SafetyBrush,
        Brush SafetyBg,
        string SafetyDetail);

}
