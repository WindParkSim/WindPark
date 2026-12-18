using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Persistence;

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
    string MapId = "nebraska-great-plains",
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
    private static readonly Brush NominalBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush NominalBg = Freeze(Color.FromRgb(12, 42, 44));
    private static readonly Brush ActiveBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush ActiveBg = Freeze(Color.FromRgb(15, 41, 66));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(148, 163, 184));
    private static readonly Brush NeutralBg = Freeze(Color.FromRgb(22, 32, 44));

    private readonly SaveSlotRepository _repository;
    private readonly string? _activeSlotId;
    private readonly bool _isStartupLaunch;
    private string _statusMessage;

    public GameMenuViewModel(SaveSlotRepository repository, string? activeSlotId, bool isStartupLaunch)
    {
        _repository = repository;
        _activeSlotId = activeSlotId;
        _isStartupLaunch = isStartupLaunch;
        _statusMessage = isStartupLaunch
            ? "Select an existing career slot to resume, or start a new session in an empty slot."
            : $"Active session: {(activeSlotId ?? "unsaved").ToUpperInvariant()}. Autosaves per configured interval and on exit.";
        RefreshSlots();
    }

    public ObservableCollection<SaveSlotCardItem> Slots { get; } = new();
    public Visibility ReturnButtonVisibility => _isStartupLaunch ? Visibility.Collapsed : Visibility.Visible;
    public string HeaderSubtitle => _isStartupLaunch
        ? $"5 Local Career Save Slots  •  Storage: {_repository.SavesDirectory}"
        : $"Manage Save Slots, Start a New Career, or Return to Active Session ({_activeSlotId ?? "slot-1"})";

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public void RefreshSlots()
    {
        Slots.Clear();
        foreach (var meta in _repository.ListAllSlots())
        {
            bool isActive = !string.IsNullOrWhiteSpace(_activeSlotId)
                && string.Equals(meta.SlotId, _activeSlotId, StringComparison.OrdinalIgnoreCase);

            if (meta.IsOccupied)
            {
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
                    SecondaryMetaText: $"Last Saved: {savedLocal}  •  Map: {meta.MapId}",
                    IsOccupied: true,
                    IsCurrentActiveSlot: isActive,
                    PrimaryActionLabel: isActive ? "Return to Session" : "Resume Slot",
                    DeleteVisibility: Visibility.Visible));
            }
            else
            {
                Slots.Add(new SaveSlotCardItem(
                    SlotId: meta.SlotId,
                    SlotBadgeText: $"SLOT {meta.SlotNumber}",
                    StateBadgeText: "EMPTY",
                    AccentBrush: MutedBrush,
                    BadgeBackgroundBrush: NeutralBg,
                    TitleText: "Empty Save Slot",
                    PrimaryMetaText: "No career saved in this slot yet.",
                    SecondaryMetaText: "Click 'Start New Game' to choose from 7 US-State Maps (Great Plains, Desert From-Scratch, Mountain, Canyon, Northern, Aged Coastal, or Offshore).",
                    IsOccupied: false,
                    IsCurrentActiveSlot: false,
                    PrimaryActionLabel: "Start New Game",
                    DeleteVisibility: Visibility.Collapsed));
            }
        }
    }

    public bool DeleteSlot(string slotId)
    {
        bool deleted = _repository.DeleteSlot(slotId);
        if (deleted)
        {
            StatusMessage = $"Deleted save data in {slotId.ToUpperInvariant()}.";
            RefreshSlots();
        }
        return deleted;
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
