using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Persistence;

using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public enum GameMenuAction
{
    RETURN_TO_CURRENT,
    RESUME_SLOT,
    NEW_GAME_IN_SLOT,
    EXIT_APP
}

public sealed record GameMenuSelection(
    GameMenuAction Action,
    string SlotId = "slot-1",
    string MapId = "texas-high-plains",
    ulong? CustomSeed = null);

public sealed record SaveSlotCardItem(
    string SlotId,
    string SlotBadgeText,
    string StateBadgeText,
    Brush AccentBrush,
    Brush BadgeBackgroundBrush,
    string TitleText,
    string PrimaryMetaText,
    string SecondaryMetaText,
    bool IsOccupied,
    bool IsCurrentActiveSlot,
    string PrimaryActionLabel,
    Visibility DeleteVisibility);

public sealed class GameMenuViewModel : ObservableBase
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NominalBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush ActiveBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush ActiveBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush NeutralBg => ScadaThemeManager.CurrentPalette.BgToolbar;

    private readonly SaveSlotRepository _repository;
    private readonly string? _activeSlotId;
    private readonly bool _isStartupLaunch;
    private SaveSlotCardItem? _selectedSlot;
    private string? _statusOverrideMessage;

    public GameMenuViewModel(SaveSlotRepository repository, string? activeSlotId, bool isStartupLaunch)
    {
        _repository = repository;
        _activeSlotId = activeSlotId;
        _isStartupLaunch = isStartupLaunch;
        RefreshSlots();
    }

    public ObservableCollection<SaveSlotCardItem> Slots { get; } = new();

    public SaveSlotCardItem? SelectedSlot
    {
        get => _selectedSlot;
        set
        {
            if (SetProperty(ref _selectedSlot, value))
            {
                _statusOverrideMessage = null;
                NotifySelectionStateChanged();
            }
        }
    }

    public bool CanProceed => _selectedSlot is not null;
    public bool CanDeleteSelected => _selectedSlot is { IsOccupied: true };
    public Visibility DeleteSelectedVisibility => CanDeleteSelected ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ReturnButtonVisibility => _isStartupLaunch ? Visibility.Collapsed : Visibility.Visible;

    public string ProceedButtonLabel
    {
        get
        {
            if (_selectedSlot is null)
            {
                return Slots.Any(static s => s.IsOccupied) ? "Load Map" : "Start New Map";
            }

            return _selectedSlot.IsOccupied ? "Load Map" : "Start New Map";
        }
    }

    public string ProceedButtonToolTip
    {
        get
        {
            if (_selectedSlot is null)
            {
                return "Select a save card above to enable this action.";
            }

            if (_selectedSlot.IsCurrentActiveSlot)
            {
                return $"Return to active session ({_selectedSlot.TitleText}).";
            }

            return _selectedSlot.IsOccupied
                ? $"Load saved career ({_selectedSlot.TitleText})."
                : "Open the US-state map selector to start a new wind power plant career.";
        }
    }

    public string HeaderSubtitle => _isStartupLaunch
        ? "Click anywhere on a save card below to select it, then click Start New Map or Load Map."
        : $"Active session: {(_activeSlotId ?? "unsaved").ToUpperInvariant()}. Select any save card below to switch careers or start a new wind power plant.";

    public string StatusMessage
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_statusOverrideMessage))
            {
                return _statusOverrideMessage;
            }

            if (_selectedSlot is null)
            {
                return "Click anywhere on a save card above to select it, then click Start New Map or Load Map.";
            }

            if (_selectedSlot.IsCurrentActiveSlot)
            {
                return $"Selected: {_selectedSlot.TitleText} (Active Session). Click Load Map to return to the control room.";
            }

            if (_selectedSlot.IsOccupied)
            {
                return $"Selected: {_selectedSlot.TitleText}. Click Load Map to resume this career.";
            }

            return "Selected: New Wind Power Plant. Click Start New Map to choose a US-state map.";
        }
        set
        {
            _statusOverrideMessage = value;
            OnPropertyChanged();
        }
    }

    public void RefreshSlots()
    {
        var all = _repository.ListAllSlots();
        var orderedOccupied = all
            .Where(static m => m.IsOccupied)
            .OrderByDescending(m => !string.IsNullOrWhiteSpace(_activeSlotId)
                && string.Equals(m.SlotId, _activeSlotId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var trailingEmpty = all.FirstOrDefault(static m => !m.IsOccupied);

        Slots.Clear();
        foreach (var meta in orderedOccupied)
        {
            bool isActive = !string.IsNullOrWhiteSpace(_activeSlotId)
                && string.Equals(meta.SlotId, _activeSlotId, StringComparison.OrdinalIgnoreCase);

            int mins = Math.Clamp(meta.MinuteOfDay, 0, 1439);
            string savedLocal = DateTimeOffset.TryParse(meta.SavedAtIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
                ? dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : meta.SavedAtIso;

            Slots.Add(new SaveSlotCardItem(
                SlotId: meta.SlotId,
                SlotBadgeText: $"SLOT {meta.SlotNumber}",
                StateBadgeText: isActive ? "ACTIVE" : "SAVED",
                AccentBrush: isActive ? ActiveBrush : NominalBrush,
                BadgeBackgroundBrush: isActive ? ActiveBg : NominalBg,
                TitleText: meta.MapTitle,
                PrimaryMetaText: $"Day {meta.DayNumber} {mins / 60:D2}:{mins % 60:D2} (T+{meta.CurrentTick:D4})  •  Cash: ${meta.CashBalanceUsd:N0}  •  Avail: {meta.PlantAvailabilityPct:F1}% ({meta.TurbineCount} units)",
                SecondaryMetaText: isActive
                    ? $"Last Saved: {savedLocal}  •  Active session (click anywhere to select, or click Return to Game)."
                    : $"Last Saved: {savedLocal}  •  Click anywhere on this card to select it, then click Load Map.",
                IsOccupied: true,
                IsCurrentActiveSlot: isActive,
                PrimaryActionLabel: "Load Map",
                DeleteVisibility: Visibility.Visible));
        }

        if (trailingEmpty is not null)
        {
            Slots.Add(new SaveSlotCardItem(
                SlotId: trailingEmpty.SlotId,
                SlotBadgeText: "+ NEW",
                StateBadgeText: "EMPTY",
                AccentBrush: MutedBrush,
                BadgeBackgroundBrush: NeutralBg,
                TitleText: "New Wind Power Plant",
                PrimaryMetaText: "Start a fresh career across 8 US-state maps (Great Plains, Desert From-Scratch, Mountain, Canyon, Northern, Aged Coastal, or Offshore).",
                SecondaryMetaText: "Click anywhere on this card to select it, then click Start New Map.",
                IsOccupied: false,
                IsCurrentActiveSlot: false,
                PrimaryActionLabel: "Start New Map",
                DeleteVisibility: Visibility.Collapsed));
        }

        // Start unselected so players deliberately click a card -> Purple highlight -> active Purple action button.
        _selectedSlot = null;
        OnPropertyChanged(nameof(SelectedSlot));
        NotifySelectionStateChanged();
    }

    public bool DeleteSlot(string slotId)
    {
        bool deleted = _repository.DeleteSlot(slotId);
        if (deleted)
        {
            RefreshSlots();
            _statusOverrideMessage = $"Deleted save data in {slotId.ToUpperInvariant()}.";
            OnPropertyChanged(nameof(StatusMessage));
        }
        return deleted;
    }

    private void NotifySelectionStateChanged()
    {
        OnPropertyChanged(nameof(CanProceed));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(DeleteSelectedVisibility));
        OnPropertyChanged(nameof(ProceedButtonLabel));
        OnPropertyChanged(nameof(ProceedButtonToolTip));
        OnPropertyChanged(nameof(StatusMessage));
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
