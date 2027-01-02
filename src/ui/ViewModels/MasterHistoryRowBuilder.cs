using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.Contracts.Runtime;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public enum MasterHistoryChannelFilter
{
    All = 0,
    Alerts = 1,
    Notices = 2,
    Messages = 3
}

/// <summary>
/// Shared static row builder projecting unified BL-184 <see cref="ScadaSnapshot.MasterHistory"/> envelopes
/// across MainWindow Alerts Browser HISTORY, MainWindow Left-Rail Log, and ReportsDetailWindow History.
/// </summary>
internal static class MasterHistoryRowBuilder
{
    public static AlarmHistoryRowItem BuildRow(
        EventEnvelope ev,
        ScadaSnapshot snapshot,
        MessageCatalog catalog,
        Action<string, string>? onRestore)
    {
        bool canRestore = ev.InboxState is EventInboxState.SHELVED or EventInboxState.ARCHIVED;
        string codeOrTag = ResolveDisplayCodeOrTag(ev);
        string capturedId = ev.EventId;
        string capturedCode = codeOrTag;
        var restoreCmd = new RelayCommand(
            _ => onRestore?.Invoke(capturedId, capturedCode),
            _ => canRestore);

        var card = ScadaAlarmPresentation.FromEventEnvelope(ev, snapshot, canRestore ? restoreCmd : null, catalog);
        var tier = ResolveHistoryPriorityTier(ev, card.IsLoto);
        long disposedTick = ev.Alert?.ShelvedAtTick ?? ev.Message?.ArchivedAtTick ?? 0L;
        string ackClock = string.Empty;
        if (disposedTick > 0)
        {
            var (ackDay, ackMin) = ScadaAlarmPresentation.ResolveEventClock(
                disposedTick,
                snapshot.Tick,
                snapshot.WeatherSite.DayNumber,
                snapshot.WeatherSite.MinuteOfDay);
            ackClock = ScadaAlarmPresentation.FormatLongTimestamp(ackDay, ackMin);
        }

        int sp = card.ShortTimeDisplay.LastIndexOf(' ');
        string shortClock = sp >= 0 && sp + 1 < card.ShortTimeDisplay.Length
            ? card.ShortTimeDisplay[(sp + 1)..]
            : card.ShortTimeDisplay;

        string unitOrSender = ev.Channel == EventChannel.MESSAGE
            ? ScadaEventRouter.ResolveMessageSender(ev, catalog)
            : card.AssetDisplay;
        string inboxBadge = ResolveInboxBadgeText(ev);
        string categoryLabel = ResolveCategoryLabel(ev);
        Brush cardBorderBrush = ResolveCardBorderBrush(ev, tier);
        bool showInLeftRailLog = ShouldShowInLeftRailLog(ev);

        string channelDisplay = ev.Channel switch
        {
            EventChannel.ALERT => "ALERT",
            EventChannel.MESSAGE => "MESSAGE",
            _ => "NOTICE"
        };
        string headerLine = disposedTick > 0
            ? $"{codeOrTag}  •  {channelDisplay} ({ackClock})  •  {unitOrSender}  •  {card.LongTimeDisplay}"
            : $"{codeOrTag}  •  {channelDisplay}  •  {unitOrSender}  •  {card.LongTimeDisplay}";

        return new AlarmHistoryRowItem(
            EventId: ev.EventId,
            RaisedTickDisplay: card.LongTimeDisplay,
            AckTickDisplay: ackClock,
            AlarmCode: codeOrTag,
            Severity: categoryLabel,
            Unit: unitOrSender,
            SensorSource: card.SourceDisplay,
            HeaderLineDisplay: headerLine,
            Summary: card.Summary,
            RowBackgroundBrush: card.Palette.UnreadBackground,
            RowBorderBrush: cardBorderBrush,
            CodeForegroundBrush: card.Palette.UnreadCodeForeground,
            ReactivateCommand: restoreCmd,
            Card: card,
            AcknowledgedAtTick: disposedTick,
            RawEvent: ev,
            Tier: tier,
            ShortTimeDisplay: shortClock,
            Channel: ev.Channel,
            InboxState: ev.InboxState,
            NoticePriority: ev.Notice?.NoticePriority,
            InboxBadgeText: inboxBadge,
            CanRestore: canRestore,
            ShowInLeftRailLog: showInLeftRailLog,
            SequenceId: ev.SequenceId);
    }

    public static bool TryParseChannelFilter(object? param, out MasterHistoryChannelFilter parsed)
    {
        if (param is MasterHistoryChannelFilter cf)
        {
            parsed = cf;
            return true;
        }

        if (param is string raw && Enum.TryParse(raw, ignoreCase: true, out parsed))
        {
            return true;
        }

        parsed = MasterHistoryChannelFilter.All;
        return false;
    }

    public static bool MatchesFilter(
        AlarmHistoryRowItem row,
        MasterHistoryChannelFilter channelFilter,
        bool includeOpLog,
        string? searchText)
    {
        if (!includeOpLog
            && row.Channel == EventChannel.NOTICE
            && row.NoticePriority == NoticePriority.OP_LOG)
        {
            return false;
        }

        bool channelOk = channelFilter switch
        {
            MasterHistoryChannelFilter.Alerts => row.Channel == EventChannel.ALERT,
            MasterHistoryChannelFilter.Notices => row.Channel == EventChannel.NOTICE,
            MasterHistoryChannelFilter.Messages => row.Channel == EventChannel.MESSAGE,
            _ => true
        };
        if (!channelOk)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(searchText))
        {
            return true;
        }

        string q = searchText.Trim();
        return row.AlarmCode.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.Severity.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.InboxBadgeText.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.Unit.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.SensorSource.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.HeaderLineDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.Summary.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldShowInLeftRailLog(EventEnvelope ev)
    {
        // Left-Rail 304px Log stays calm: operational & milestone Notices (including operator notes, WO lifecycle,
        // LOTO state transitions, construction milestones, plant posture) without rapid OP_LOG button-command chatter
        // and without duplicating ALERTS or MESSAGES inbox feeds.
        if (ev.Channel != EventChannel.NOTICE)
        {
            return false;
        }

        return ev.Notice?.NoticePriority != NoticePriority.OP_LOG;
    }

    public static OperationalLogRowItem BuildLeftRailOperationalLogRow(
        EventEnvelope ev,
        ScadaSnapshot snapshot,
        MessageCatalog catalog)
    {
        var p = ScadaThemeManager.CurrentPalette;
        var (day, min) = ScadaAlarmPresentation.ResolveEventClock(
            ev.Tick,
            snapshot.Tick,
            snapshot.WeatherSite.DayNumber,
            snapshot.WeatherSite.MinuteOfDay);
        string longTime = ScadaAlarmPresentation.FormatLongTimestamp(day, min);
        string shortClock = $"{Math.Clamp(min, 0, 1439) / 60:D2}:{Math.Clamp(min, 0, 1439) % 60:D2}";
        string summary = catalog.FormatSummary(ev);
        string categoryLabel = ResolveCategoryLabel(ev);
        var tier = ResolveHistoryPriorityTier(ev, ev.Alert?.IsLoto == true);
        Brush cardBorderBrush = ResolveCardBorderBrush(ev, tier);
        Brush categoryBrush = (ev.Notice?.NoticeTag) switch
        {
            NoticeTag.OPERATOR_NOTE => p.AccentNominal,
            NoticeTag.PLANT_STATE => p.Priority2Txt,
            NoticeTag.ADJUSTMENT or NoticeTag.WORK_ORDER => p.Priority4Txt,
            _ => p.TextSecondary
        };
        string target = string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "PLANT-WIDE" : ev.TargetEntityId.Trim().ToUpperInvariant();
        string headerLine = $"{longTime}  •  {target}";

        return new OperationalLogRowItem(
            EntryId: ev.EventId,
            CategoryLabel: categoryLabel,
            CategoryBrush: categoryBrush,
            BadgeBackgroundBrush: p.BgWell,
            CardBorderBrush: cardBorderBrush,
            HeaderLineDisplay: headerLine,
            Summary: summary,
            ShowInLeftRailLog: ShouldShowInLeftRailLog(ev),
            ShortClockDisplay: shortClock,
            TargetEntityId: target);
    }

    public static ScadaPriorityTier ResolveHistoryPriorityTier(EventEnvelope ev, bool isLoto)
    {
        if (ev.Channel == EventChannel.MESSAGE)
        {
            return (ev.Message?.Urgency) switch
            {
                MessageUrgency.URGENT => ScadaPriorityTier.Critical,
                MessageUrgency.PRIORITY => ScadaPriorityTier.Warning,
                _ => ScadaPriorityTier.Info
            };
        }

        if (ev.Channel == EventChannel.NOTICE)
        {
            return ScadaPriorityTier.Info;
        }

        return ScadaEventRouter.ResolvePriorityTier(ev, isLoto);
    }

    public static string ResolveDisplayCodeOrTag(EventEnvelope ev)
    {
        if (ev.Channel == EventChannel.ALERT)
        {
            return string.IsNullOrWhiteSpace(ev.AlarmCode) ? "ALERT" : ev.AlarmCode.Trim().ToUpperInvariant();
        }

        if (ev.Channel == EventChannel.MESSAGE)
        {
            return !string.IsNullOrWhiteSpace(ev.Message?.ReferenceCode)
                ? ev.Message!.ReferenceCode!.Trim().ToUpperInvariant()
                : "MSG";
        }

        return (ev.Notice?.NoticeTag) switch
        {
            NoticeTag.COMMAND => "COMMAND",
            NoticeTag.ADJUSTMENT => "ADJUST",
            NoticeTag.WORK_ORDER => "WORK ORD",
            NoticeTag.CONSTRUCTION => "PROJECT",
            NoticeTag.PLANT_STATE => "PLANT",
            NoticeTag.AUTOMATION => "AUTO",
            NoticeTag.OPERATOR_NOTE => "OP NOTE",
            _ => "SYSTEM"
        };
    }

    public static string ResolveCategoryLabel(EventEnvelope ev)
    {
        if (ev.Channel == EventChannel.ALERT)
        {
            return ev.Severity.ToString();
        }

        if (ev.Channel == EventChannel.MESSAGE)
        {
            return (ev.Message?.Urgency) switch
            {
                MessageUrgency.URGENT => "MSG • URGENT",
                MessageUrgency.PRIORITY => "MSG • PRIORITY",
                _ => "MESSAGE"
            };
        }

        return (ev.Notice?.NoticeTag) switch
        {
            NoticeTag.COMMAND => "COMMAND",
            NoticeTag.ADJUSTMENT => "ADJUST",
            NoticeTag.WORK_ORDER => "WORK ORDER",
            NoticeTag.CONSTRUCTION => "PROJECT",
            NoticeTag.PLANT_STATE => "POSTURE",
            NoticeTag.AUTOMATION => "AUTOMATION",
            NoticeTag.OPERATOR_NOTE => "OP NOTE",
            _ => "SYSTEM"
        };
    }

    public static string ResolveInboxBadgeText(EventEnvelope ev) =>
        ev.Channel switch
        {
            EventChannel.ALERT => ev.InboxState == EventInboxState.SHELVED ? "SHELVED" : "ACTIVE",
            EventChannel.MESSAGE => ev.InboxState == EventInboxState.ARCHIVED ? "ARCHIVED" : "INBOX",
            _ => (ev.Notice?.NoticePriority) switch
            {
                NoticePriority.OP_LOG => "OP LOG",
                NoticePriority.MILESTONE_NOTE => "MILESTONE",
                _ => "NOTICE"
            }
        };

    private static Brush ResolveCardBorderBrush(EventEnvelope ev, ScadaPriorityTier tier)
    {
        var p = ScadaThemeManager.CurrentPalette;
        if (ev.Channel == EventChannel.NOTICE)
        {
            return (ev.Notice?.NoticeTag) switch
            {
                NoticeTag.OPERATOR_NOTE => p.AccentNominal,
                NoticeTag.PLANT_STATE => p.Priority2Bg,
                NoticeTag.ADJUSTMENT or NoticeTag.WORK_ORDER => p.Priority4Bg,
                _ => p.BorderMajor
            };
        }

        return tier switch
        {
            ScadaPriorityTier.Critical => p.Priority1Bg,
            ScadaPriorityTier.Warning => p.Priority2Bg,
            ScadaPriorityTier.Advisory => p.Priority3Bg,
            ScadaPriorityTier.Loto => p.LotoBadgeBg,
            _ => p.Priority4Bg
        };
    }
}
