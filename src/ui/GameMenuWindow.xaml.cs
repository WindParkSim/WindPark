using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class GameMenuWindow : Window
{
    private readonly GameMenuViewModel _viewModel;
    private readonly bool _isStartupLaunch;
    private readonly ScadaAudioService _audioService;
    private readonly bool _ownsAudioService;
    private readonly ISimulationSessionHost? _activeSession;
    private readonly Action<bool>? _onDebugModeChanged;
    private bool _pendingFirstRunWelcome;

    public GameMenuWindow(
        SaveSlotRepository repository,
        string? activeSlotId = null,
        bool isStartupLaunch = true,
        ScadaAudioService? audioService = null,
        ISimulationSessionHost? activeSession = null,
        Action<bool>? onDebugModeChanged = null,
        bool showFirstRunWelcome = false)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "GameMenuWindow");

        _isStartupLaunch = isStartupLaunch;
        _ownsAudioService = audioService is null;
        _audioService = audioService ?? new ScadaAudioService();
        _activeSession = activeSession;
        _onDebugModeChanged = onDebugModeChanged;
        _pendingFirstRunWelcome = showFirstRunWelcome && isStartupLaunch;
        _viewModel = new GameMenuViewModel(repository, activeSlotId, isStartupLaunch);
        DataContext = _viewModel;

        // Pre-warm map presets, shared turbine/event/wrench catalogs, and upgrade catalog in the background
        // while the player views save slots so Map Selector and career launch open instantaneously.
        _ = WindPark.Adapters.Catalog.MapCatalogAdapter.PrewarmCatalogAsync();

        if (_pendingFirstRunWelcome)
        {
            ContentRendered += OnStartupContentRendered;
        }

        ScadaThemeManager.ThemeChanged += OnThemeChanged;

        Closed += (_, _) =>
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            if (_ownsAudioService)
            {
                _audioService.Dispose();
            }
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) _viewModel.RefreshTheme();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(() => _viewModel.RefreshTheme());
    }

    private void OnStartupContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnStartupContentRendered;
        if (!_pendingFirstRunWelcome)
        {
            return;
        }

        _pendingFirstRunWelcome = false;

        try
        {
            var settings = _audioService.SettingsStore.Load();
            if (settings.Startup.HasSeenWelcomeMessage)
            {
                return;
            }

            settings.Startup.HasSeenWelcomeMessage = true;
            _audioService.SettingsStore.Save(settings);
        }
        catch
        {
            // Never block startup menu if local settings persistence fails.
        }

        var welcomeDialog = ScadaMessageDialog.CreateWelcomeDialog();
        welcomeDialog.Owner = this;
        welcomeDialog.ShowDialog();
    }

    public GameMenuSelection Result { get; private set; } = new(GameMenuAction.EXIT_APP);

    private void SlotList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.SelectedSlot is not null)
        {
            e.Handled = true;
            ExecuteSelectedSlotAction(_viewModel.SelectedSlot);
        }
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedSlot is null)
        {
            return;
        }
        ExecuteSelectedSlotAction(_viewModel.SelectedSlot);
    }

    private void ExecuteSelectedSlotAction(SaveSlotCardItem card)
    {
        if (card.IsCurrentActiveSlot)
        {
            Result = new GameMenuSelection(GameMenuAction.RETURN_TO_CURRENT, card.SlotId);
            DialogResult = true;
            Close();
            return;
        }

        if (card.IsOccupied)
        {
            Result = new GameMenuSelection(GameMenuAction.RESUME_SLOT, card.SlotId);
            DialogResult = true;
            Close();
            return;
        }

        var selector = new MapSelectorDialog
        {
            Owner = this
        };
        if (selector.ShowDialog() == true)
        {
            Result = new GameMenuSelection(
                GameMenuAction.NEW_GAME_IN_SLOT,
                card.SlotId,
                selector.SelectedMapId,
                selector.SelectedWorldSeed);
            DialogResult = true;
            Close();
        }
    }

    private void DeleteSelectedSlot_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedSlot is not { IsOccupied: true } card)
        {
            return;
        }

        var confirm = new ConfirmActionDialog(
            title: "CONFIRM SAVE SLOT DELETION",
            targetLine: $"DELETE {card.SlotBadgeText}  ->  {card.TitleText}",
            impactSummary: $"Delete saved career data for {card.SlotBadgeText} ({card.PrimaryMetaText}). Action is permanent.",
            isHighRisk: true)
        {
            Owner = this
        };

        if (confirm.ShowDialog() == true)
        {
            _viewModel.DeleteSlot(card.SlotId);
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var settingsWindow = new SettingsWindow(_audioService, initialSectionId: "audio", activeSession: _activeSession, onDebugModeChanged: _onDebugModeChanged)
        {
            Owner = this
        };
        settingsWindow.ShowDialog();
        _viewModel.RefreshSlots();
    }

    private void ReturnButton_Click(object sender, RoutedEventArgs e)
    {
        Result = new GameMenuSelection(GameMenuAction.RETURN_TO_CURRENT);
        DialogResult = true;
        Close();
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        Result = new GameMenuSelection(GameMenuAction.EXIT_APP);
        DialogResult = !_isStartupLaunch;
        Close();
    }
}
