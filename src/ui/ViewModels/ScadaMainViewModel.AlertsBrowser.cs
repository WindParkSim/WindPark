using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Common;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public enum ScadaAlertsBrowserTab
{
    Alerts = 0,
    History = 1,
    Messages = 2
}

public sealed partial class ScadaMainViewModel
{
    private ScadaAlertsBrowserTab _activeBrowserTab = ScadaAlertsBrowserTab.Alerts;
    private MasterHistoryChannelFilter _historyChannelFilter = MasterHistoryChannelFilter.All;
    private bool _historyIncludeOpLog;
    private string _masterHistoryMatchCountDisplay = "0 / 0";
    private int _restorableHistoryCount;
    private long _lastRenderedHistoryVersion = -1L;
    private long _lastRenderedOpLogVersion = -1L;
    private long _lastTrackedLogArrivalVersion = -1L;
    private long _lastRenderedInboxVersion = -1L;
    private IReadOnlyList<EventEnvelope>? _lastRenderedAlertsRef;
    private IReadOnlyList<EventEnvelope>? _lastRenderedMessagesRef;
    private IReadOnlyList<EventEnvelope>? _lastRenderedOpLogHistoryRef;
    private bool _forceHistoryRebuild;
    private bool _historyViewDirty;
    private readonly HashSet<string> _knownSessionEventIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasSeededSessionEvents;
    private int _unreadAlertCount;
    private int _unseenMessageCount;

    public ObservableCollection<AlarmRowItem> ActiveMessages { get; } = new();
    public ICollectionView ActiveMessagesView { get; private set; } = null!;

    public Action<AlarmRowItem>? PopOutAlarmRequested { get; set; }
    public event Action? NewAlertArrived;
    public event Action? NewMessageArrived;

    public RelayCommand SelectAlertsBrowserTabCommand { get; private set; } = null!;
    public RelayCommand SelectHistoryChannelFilterCommand { get; private set; } = null!;
    public RelayCommand ToggleAlertRowExpandCommand { get; private set; } = null!;
    public RelayCommand ShelveOrArchiveRowCommand { get; private set; } = null!;
    public RelayCommand PopOutAlertRowCommand { get; private set; } = null!;
    public RelayCommand NavigateAlertEntityCommand { get; private set; } = null!;
    public RelayCommand BottomBulkBrowserCommand { get; private set; } = null!;

    private void InitializeAlertsBrowserCommandsAndViews()
    {
        UiDispatcher.EnableSynchronization(_collectionSync, ActiveMessages);
        ActiveMessagesView = UiDispatcher.CreateSynchronizedView(ActiveMessages, _collectionSync, _ => true);

        SelectAlertsBrowserTabCommand = new RelayCommand(p =>
        {
            if (p is ScadaAlertsBrowserTab tab)
            {
                ActiveBrowserTab = tab;
            }
            else if (p is string raw && Enum.TryParse<ScadaAlertsBrowserTab>(raw, ignoreCase: true, out var parsed))
            {
                ActiveBrowserTab = parsed;
            }
        });

        SelectHistoryChannelFilterCommand = new RelayCommand(p =>
        {
            if (MasterHistoryRowBuilder.TryParseChannelFilter(p, out var parsed))
            {
                HistoryChannelFilter = parsed;
            }
        });

        ToggleAlertRowExpandCommand = new RelayCommand(p =>
        {
            if (p is AlarmRowItem row)
            {
                ToggleAlertRowExpansion(row);
            }
        });

        ShelveOrArchiveRowCommand = new RelayCommand(p =>
        {
            if (p is AlarmRowItem row)
            {
                ShelveOrArchiveRow(row);
            }
        });

        PopOutAlertRowCommand = new RelayCommand(p =>
        {
            if (p is AlarmRowItem row)
            {
                _audioService?.PlayAckClickCue();
                PopOutAlarmRequested?.Invoke(row);
            }
        });

        NavigateAlertEntityCommand = new RelayCommand(p =>
        {
            if (p is AlarmEntityLinkRequest req && req.Kind != AlarmEntityLinkKind.NONE && !string.IsNullOrWhiteSpace(req.EntityId))
            {
                _audioService?.PlayAckClickCue();
                OpenAlarmEntityRequested?.Invoke(req);
            }
        });

        BottomBulkBrowserCommand = new RelayCommand(
            _ => ExecuteBottomBulkAction(),
            _ => BottomBulkCount > 0);
    }

    public ScadaAlertsBrowserTab ActiveBrowserTab
    {
        get => _activeBrowserTab;
        set
        {
            if (SetProperty(ref _activeBrowserTab, value))
            {
                // Switching to MESSAGES never auto-opens or auto-reads unread rows.
                ClearExpandedRows();
                if (_selectedAlarm is not null)
                {
                    _selectedAlarm = null;
                    _selectedAlarmId = null;
                    OnPropertyChanged(nameof(SelectedAlarm));
                    OnPropertyChanged(nameof(AlarmDetailVisibility));
                    OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));
                }

                NotifyAlertsBrowserTabChanged();
                if (value == ScadaAlertsBrowserTab.History && _historyViewDirty)
                {
                    RefreshMasterHistoryFilterView();
                }
            }
        }
    }

    public bool IsAlertsBrowserTabActive => _activeBrowserTab == ScadaAlertsBrowserTab.Alerts;
    public bool IsHistoryBrowserTabActive => _activeBrowserTab == ScadaAlertsBrowserTab.History;
    public bool IsMessagesBrowserTabActive => _activeBrowserTab == ScadaAlertsBrowserTab.Messages;

    public Visibility AlertsTabContentVisibility => IsAlertsBrowserTabActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HistoryTabContentVisibility => IsHistoryBrowserTabActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MessagesTabContentVisibility => IsMessagesBrowserTabActive ? Visibility.Visible : Visibility.Collapsed;

    public Visibility AlertsEmptyStateVisibility =>
        IsAlertsBrowserTabActive && GetVisibleAlarmItems().Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MessagesEmptyStateVisibility =>
        IsMessagesBrowserTabActive && ActiveMessages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HistoryEmptyStateVisibility =>
        IsHistoryBrowserTabActive && GetVisibleHistoryRowCount() == 0 ? Visibility.Visible : Visibility.Collapsed;

    public MasterHistoryChannelFilter HistoryChannelFilter
    {
        get => _historyChannelFilter;
        set
        {
            if (SetProperty(ref _historyChannelFilter, value))
            {
                OnPropertyChanged(nameof(IsHistoryFilterAllSelected));
                OnPropertyChanged(nameof(IsHistoryFilterAlertsSelected));
                OnPropertyChanged(nameof(IsHistoryFilterNoticesSelected));
                OnPropertyChanged(nameof(IsHistoryFilterMessagesSelected));
                OnPropertyChanged(nameof(HistoryFilterAllActionState));
                OnPropertyChanged(nameof(HistoryFilterAlertsActionState));
                OnPropertyChanged(nameof(HistoryFilterNoticesActionState));
                OnPropertyChanged(nameof(HistoryFilterMessagesActionState));
                RefreshMasterHistoryFilterView();
            }
        }
    }

    public bool IsHistoryFilterAllSelected => _historyChannelFilter == MasterHistoryChannelFilter.All;
    public bool IsHistoryFilterAlertsSelected => _historyChannelFilter == MasterHistoryChannelFilter.Alerts;
    public bool IsHistoryFilterNoticesSelected => _historyChannelFilter == MasterHistoryChannelFilter.Notices;
    public bool IsHistoryFilterMessagesSelected => _historyChannelFilter == MasterHistoryChannelFilter.Messages;

    public ActionButtonLifecycleState HistoryFilterAllActionState =>
        ActionButtonDispatch.ResolveInstantToggle(IsHistoryFilterAllSelected);
    public ActionButtonLifecycleState HistoryFilterAlertsActionState =>
        ActionButtonDispatch.ResolveInstantToggle(IsHistoryFilterAlertsSelected);
    public ActionButtonLifecycleState HistoryFilterNoticesActionState =>
        ActionButtonDispatch.ResolveInstantToggle(IsHistoryFilterNoticesSelected);
    public ActionButtonLifecycleState HistoryFilterMessagesActionState =>
        ActionButtonDispatch.ResolveInstantToggle(IsHistoryFilterMessagesSelected);

    public bool HistoryIncludeOpLog
    {
        get => _historyIncludeOpLog;
        set
        {
            if (SetProperty(ref _historyIncludeOpLog, value))
            {
                RefreshMasterHistoryFilterView();
            }
        }
    }

    public string MasterHistoryMatchCountDisplay
    {
        get => _masterHistoryMatchCountDisplay;
        private set => SetProperty(ref _masterHistoryMatchCountDisplay, value);
    }

    public bool IsCritFilterButtonSelected => IsAlertsBrowserTabActive && IsCritAlarmFilterActive;
    public bool IsWarnFilterButtonSelected => IsAlertsBrowserTabActive && IsWarnAlarmFilterActive;
    public bool IsAdvFilterButtonSelected => IsAlertsBrowserTabActive && IsAdvAlarmFilterActive;
    public bool IsInfoFilterButtonSelected => IsAlertsBrowserTabActive && IsInfoAlarmFilterActive;
    public bool IsLotoFilterButtonSelected => IsAlertsBrowserTabActive && IsLotoAlarmFilterActive;

    public int ActiveAlertCount => ActiveAlarms.Count;
    public int ActiveMessageCount => ActiveMessages.Count;
    public int HistoryItemCount => _restorableHistoryCount;
    public int UnreadAlertCount { get => _unreadAlertCount; private set => SetProperty(ref _unreadAlertCount, value); }
    public bool HasUnreadAlerts => _unreadAlertCount > 0;
    public Visibility UnreadAlertBadgeVisibility => _unreadAlertCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public int UnseenMessageCount { get => _unseenMessageCount; private set => SetProperty(ref _unseenMessageCount, value); }
    public bool HasUnseenMessages => _unseenMessageCount > 0;
    public Visibility UnseenMessageDotVisibility => _unseenMessageCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UnreadMessageBadgeVisibility => _unseenMessageCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string BottomBulkButtonLabel => _activeBrowserTab switch
    {
        ScadaAlertsBrowserTab.History => "Restore All",
        ScadaAlertsBrowserTab.Messages => "Archive Visible",
        _ => "Shelve Visible"
    };

    public int BottomBulkCount => _activeBrowserTab switch
    {
        ScadaAlertsBrowserTab.History => _restorableHistoryCount,
        ScadaAlertsBrowserTab.Messages => ActiveMessages.Count,
        _ => GetVisibleAlarmItems().Count
    };

    public bool IsHornActive => _audioService is { HasActiveUnsilencedHorn: true, IsIncidentMuted: false };
    public Brush SilenceHornBackgroundBrush => IsHornActive ? ScadaThemeManager.CurrentPalette.AccentWarnBg : ScadaThemeManager.CurrentPalette.BgBtn;
    public Thickness SilenceHornBorderThickness => IsHornActive ? new Thickness(1.5) : new Thickness(1.0);
    public FontWeight SilenceHornFontWeight => IsHornActive ? FontWeights.Bold : FontWeights.SemiBold;

    public bool ThemeWarmChecked => ScadaThemeManager.CurrentMode == UiThemeMode.Warm;

    public void ToggleAlertRowExpansion(AlarmRowItem row)
    {
        bool expandNext = !row.IsExpanded;
        var targetList = row.IsMessage ? ActiveMessages : ActiveAlarms;

        if (!expandNext)
        {
            row.IsExpanded = false;
            if (ReferenceEquals(_selectedAlarm, row))
            {
                _selectedAlarm = null;
                _selectedAlarmId = null;
                OnPropertyChanged(nameof(SelectedAlarm));
                OnPropertyChanged(nameof(AlarmDetailVisibility));
                OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));
            }
            return;
        }

        for (int i = 0; i < targetList.Count; i++)
        {
            if (!ReferenceEquals(targetList[i], row) && targetList[i].IsExpanded)
            {
                targetList[i].IsExpanded = false;
            }
        }

        row.IsExpanded = true;
        _readAlarmEventIds.Add(row.EventId);
        row.MarkRead();
        _session.MarkEventRead(row.EventId);
        _selectedAlarm = row;
        _selectedAlarmId = row.EventId;
        OnPropertyChanged(nameof(SelectedAlarm));
        OnPropertyChanged(nameof(AlarmDetailVisibility));
        OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));
        RefreshAlarmCounts();
    }

    public void ShelveOrArchiveRow(AlarmRowItem row)
    {
        string code = row.AlarmCodeDisplay;
        string eventId = row.EventId;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.ACKNOWLEDGE_ALARM,
            Payload: new Dictionary<string, string> { ["eventId"] = eventId }));
        if (!res.IsValid)
        {
            LastCommandStatus = res.RejectionReason ?? "Command rejected.";
            return;
        }

        _readAlarmEventIds.Add(eventId);
        if (string.Equals(_selectedAlarmId, eventId, StringComparison.Ordinal))
        {
            _selectedAlarm = null;
            _selectedAlarmId = null;
            OnPropertyChanged(nameof(SelectedAlarm));
            OnPropertyChanged(nameof(AlarmDetailVisibility));
            OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));
        }

        _audioService?.NotifyAlarmsAcknowledged([eventId]);
        LastCommandStatus = row.IsMessage
            ? $"Archived message {code} to History."
            : $"Shelved alert {code} to History.";
    }

    public void ExecuteBottomBulkAction()
    {
        switch (_activeBrowserTab)
        {
            case ScadaAlertsBrowserTab.History:
            {
                if (_restorableHistoryCount == 0) return;
                var res = _session.SubmitCommand(new CommandEnvelope(
                    CommandId: NextCommandId(),
                    IssuedAtTick: _session.CurrentSnapshot.Tick,
                    Issuer: CommandIssuer.PLAYER_OPERATOR,
                    TargetEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: null,
                    CommandType: CommandType.REACTIVATE_ALARM,
                    Payload: new Dictionary<string, string> { ["restoreAll"] = "true" }));
                if (res.IsValid)
                {
                    _audioService?.PlayAckClickCue();
                    LastCommandStatus = "Restored all shelved and archived items from History.";
                }
                else
                {
                    LastCommandStatus = res.RejectionReason ?? "Unable to restore items.";
                }
                break;
            }
            case ScadaAlertsBrowserTab.Messages:
            {
                List<string> msgIds;
                lock (_collectionSync)
                {
                    msgIds = ActiveMessages.Select(static m => m.EventId).ToList();
                }
                if (msgIds.Count == 0) return;
                var res = _session.SubmitCommand(new CommandEnvelope(
                    CommandId: NextCommandId(),
                    IssuedAtTick: _session.CurrentSnapshot.Tick,
                    Issuer: CommandIssuer.PLAYER_OPERATOR,
                    TargetEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: null,
                    CommandType: CommandType.ACKNOWLEDGE_ALARM,
                    Payload: new Dictionary<string, string> { ["eventIds"] = string.Join(",", msgIds) }));
                if (!res.IsValid)
                {
                    LastCommandStatus = res.RejectionReason ?? "Unable to archive messages.";
                    return;
                }
                foreach (string id in msgIds) _readAlarmEventIds.Add(id);
                if (_selectedAlarm is { IsMessage: true })
                {
                    _selectedAlarm = null;
                    _selectedAlarmId = null;
                    OnPropertyChanged(nameof(SelectedAlarm));
                }
                _audioService?.NotifyAlarmsAcknowledged(msgIds);
                LastCommandStatus = $"Archived {msgIds.Count} message(s) to History.";
                break;
            }
            default:
                ExecuteAcknowledgeVisibleAlarms();
                break;
        }
    }

    private void ClearExpandedRows()
    {
        for (int i = 0; i < ActiveAlarms.Count; i++)
        {
            if (ActiveAlarms[i].IsExpanded) ActiveAlarms[i].IsExpanded = false;
        }
        for (int i = 0; i < ActiveMessages.Count; i++)
        {
            if (ActiveMessages[i].IsExpanded) ActiveMessages[i].IsExpanded = false;
        }
    }

    private void NotifyAlertsBrowserTabChanged()
    {
        OnPropertyChanged(nameof(IsAlertsBrowserTabActive));
        OnPropertyChanged(nameof(IsHistoryBrowserTabActive));
        OnPropertyChanged(nameof(IsMessagesBrowserTabActive));
        OnPropertyChanged(nameof(AlertsTabContentVisibility));
        OnPropertyChanged(nameof(HistoryTabContentVisibility));
        OnPropertyChanged(nameof(MessagesTabContentVisibility));
        OnPropertyChanged(nameof(IsCritFilterButtonSelected));
        OnPropertyChanged(nameof(IsWarnFilterButtonSelected));
        OnPropertyChanged(nameof(IsAdvFilterButtonSelected));
        OnPropertyChanged(nameof(IsInfoFilterButtonSelected));
        OnPropertyChanged(nameof(IsLotoFilterButtonSelected));
        NotifyAlertsBrowserCountsChanged();
    }

    private int CountMatchingHistoryRowsLocked()
    {
        int visible = 0;
        for (int i = 0; i < AcknowledgedAlarms.Count; i++)
        {
            if (MasterHistoryRowBuilder.MatchesFilter(AcknowledgedAlarms[i], _historyChannelFilter, _historyIncludeOpLog, _alarmsHistoryFilterText))
            {
                visible++;
            }
        }
        return visible;
    }

    private int GetVisibleHistoryRowCount()
    {
        lock (_collectionSync)
        {
            return CountMatchingHistoryRowsLocked();
        }
    }

    private void RefreshMasterHistoryFilterView()
    {
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            int visible;
            int total;
            lock (_collectionSync)
            {
                if (_activeBrowserTab == ScadaAlertsBrowserTab.History)
                {
                    AcknowledgedAlarmsView?.Refresh();
                    _historyViewDirty = false;
                }
                else
                {
                    _historyViewDirty = true;
                }
                visible = CountMatchingHistoryRowsLocked();
                total = AcknowledgedAlarms.Count;
            }
            MasterHistoryMatchCountDisplay = $"{visible} / {total}";
            NotifyAlertsBrowserCountsChanged();
        }, () => _disposed);
    }

    private void NotifyAlertsBrowserCountsChanged()
    {
        OnPropertyChanged(nameof(ActiveAlertCount));
        OnPropertyChanged(nameof(ActiveMessageCount));
        OnPropertyChanged(nameof(HistoryItemCount));
        OnPropertyChanged(nameof(UnreadAlertCount));
        OnPropertyChanged(nameof(HasUnreadAlerts));
        OnPropertyChanged(nameof(UnreadAlertBadgeVisibility));
        OnPropertyChanged(nameof(HasUnseenMessages));
        OnPropertyChanged(nameof(UnseenMessageDotVisibility));
        OnPropertyChanged(nameof(UnreadMessageBadgeVisibility));
        OnPropertyChanged(nameof(BottomBulkButtonLabel));
        OnPropertyChanged(nameof(BottomBulkCount));
        OnPropertyChanged(nameof(AlertsEmptyStateVisibility));
        OnPropertyChanged(nameof(MessagesEmptyStateVisibility));
        OnPropertyChanged(nameof(HistoryEmptyStateVisibility));
        if (UiDispatcher.IsOnOwnerThread(_ownerDispatcher))
        {
            BottomBulkBrowserCommand?.RaiseCanExecuteChanged();
        }
        else
        {
            UiDispatcher.Marshal(
                _ownerDispatcher,
                () => BottomBulkBrowserCommand?.RaiseCanExecuteChanged(),
                () => _disposed);
        }
    }
}
