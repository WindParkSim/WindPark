using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.UI.Helpers;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-142: Verifies Spacebar pause/resume works regardless of Button/CheckBox/ComboBox focus,
/// text inputs stay editable, Escape only triggers boot skip on MainWindow, and non-modal child
/// consoles receive full control-room shortcut parity.
/// </summary>
[Collection("WpfUi")]
public sealed class MainWindowKeyboardShortcutsTests
{
    private sealed class ShortcutRecorder
    {
        public int PauseToggles;
        public List<string> Speeds = [];
        public int HelpOpens;
        public int AlarmSilences;
        public int DispatchOpens;
        public int Saves;
        public int AudioMuteToggles;
        public int BootSkips;
        public bool BootHydrating;

        public ControlRoomShortcutActions CreateActions(bool includeBootSkip = true) =>
            new(
                TogglePauseResume: () => PauseToggles++,
                SetSpeed: s => Speeds.Add(s),
                OpenHelp: () => HelpOpens++,
                SilenceAlarms: () => AlarmSilences++,
                OpenDispatch: () => DispatchOpens++,
                SaveNow: () => Saves++,
                ToggleAudioMute: () => AudioMuteToggles++,
                TrySkipBootHydration: includeBootSkip
                    ? () =>
                    {
                        if (!BootHydrating) return false;
                        BootSkips++;
                        BootHydrating = false;
                        return true;
                    }
                    : null);
    }

    [Fact]
    public void Spacebar_TogglesPauseResume_OnNonTextControls_WithoutReActivatingThem()
    {
        WpfTestStaRunner.Run(() =>
        {
            var window = new Window { Width = 300, Height = 200 };
            var panel = new StackPanel();
            var button = new Button { Content = "Speed" };
            int buttonClicks = 0;
            button.Click += (_, _) => buttonClicks++;
            var checkBox = new CheckBox { Content = "Filter", IsChecked = false };
            var combo = new ComboBox { IsEditable = false };
            combo.Items.Add("Item A");
            var grid = new DataGrid();
            var tabItem = new TabItem { Header = "Tab" };
            panel.Children.Add(button);
            panel.Children.Add(checkBox);
            panel.Children.Add(combo);
            panel.Children.Add(grid);
            panel.Children.Add(new TabControl { Items = { tabItem } });
            window.Content = panel;

            var recorder = new ShortcutRecorder();
            ControlRoomKeyboardShortcuts.AttachToChildWindow(window, recorder.CreateActions());

            object[] nonTextTargets = [window, button, checkBox, combo, grid, tabItem];
            foreach (var target in nonTextTargets)
            {
                bool handled = ControlRoomKeyboardShortcuts.TryHandleKeyDown(
                    Key.Space, ModifierKeys.None, target, recorder.CreateActions());
                Assert.True(handled, $"Spacebar must pause/resume when focus is on {target.GetType().Name}.");
            }

            Assert.Equal(nonTextTargets.Length, recorder.PauseToggles);
            Assert.Equal(0, buttonClicks);
            Assert.False(checkBox.IsChecked);

            // Simulate actual WPF PreviewKeyDown routed event on Button to confirm e.Handled blocks Button Click.
            var routed = new KeyEventArgs(Keyboard.PrimaryDevice, new FakePresentationSource(), 0, Key.Space)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent,
                Source = button
            };
            button.RaiseEvent(routed);
            Assert.True(routed.Handled, "PreviewKeyDown handler must mark Spacebar handled on Button.");
            Assert.Equal(0, buttonClicks);
            Assert.Equal(nonTextTargets.Length + 1, recorder.PauseToggles);
            window.Close();
        });
    }

    [Fact]
    public void TextInputControls_BlockAllGlobalShortcuts_SoTypingNeverTriggersActions()
    {
        WpfTestStaRunner.Run(() =>
        {
            var textBox = new TextBox();
            var passwordBox = new PasswordBox();
            var editableCombo = new ComboBox { IsEditable = true };
            var recorder = new ShortcutRecorder();
            var actions = recorder.CreateActions();

            object[] textTargets = [textBox, passwordBox, editableCombo];
            (Key Key, ModifierKeys Mod)[] shortcuts =
            [
                (Key.Space, ModifierKeys.None),
                (Key.D1, ModifierKeys.None),
                (Key.NumPad2, ModifierKeys.None),
                (Key.F1, ModifierKeys.None),
                (Key.F9, ModifierKeys.None),
                (Key.D, ModifierKeys.Control),
                (Key.S, ModifierKeys.Control),
                (Key.M, ModifierKeys.Control)
            ];

            foreach (var target in textTargets)
            {
                Assert.True(ControlRoomKeyboardShortcuts.IsTextInputElement(target));
                foreach (var (key, mod) in shortcuts)
                {
                    Assert.False(
                        ControlRoomKeyboardShortcuts.TryHandleKeyDown(key, mod, target, actions),
                        $"{mod}+{key} must NOT fire while focused on {target.GetType().Name}.");
                }
            }

            Assert.Equal(0, recorder.PauseToggles);
            Assert.Empty(recorder.Speeds);
            Assert.Equal(0, recorder.HelpOpens);
            Assert.Equal(0, recorder.AlarmSilences);
            Assert.Equal(0, recorder.DispatchOpens);
            Assert.Equal(0, recorder.Saves);
            Assert.Equal(0, recorder.AudioMuteToggles);
        });
    }

    [Fact]
    public void AllDocumentedShortcuts_InvokeExpectedActions_AndEscapeSkipsBootOnlyWhenHydrating()
    {
        WpfTestStaRunner.Run(() =>
        {
            var recorder = new ShortcutRecorder { BootHydrating = true };
            var window = new Window();
            var mainActions = recorder.CreateActions(includeBootSkip: true);
            var childActions = recorder.CreateActions(includeBootSkip: false);

            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.Escape, ModifierKeys.None, window, mainActions));
            Assert.Equal(1, recorder.BootSkips);
            Assert.False(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.Escape, ModifierKeys.None, window, mainActions));

            recorder.BootHydrating = true;
            Assert.False(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.Escape, ModifierKeys.None, window, childActions));
            Assert.Equal(1, recorder.BootSkips);

            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.D1, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.D2, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.D3, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.D4, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.NumPad1, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.NumPad2, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.NumPad3, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.NumPad4, ModifierKeys.None, window, childActions));
            Assert.Equal(["1", "10", "50", "100", "1", "10", "50", "100"], recorder.Speeds);

            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.F1, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.F9, ModifierKeys.None, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.D, ModifierKeys.Control, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.S, ModifierKeys.Control, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.M, ModifierKeys.Control, window, childActions));
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.Space, ModifierKeys.None, window, childActions));

            Assert.Equal(1, recorder.HelpOpens);
            Assert.Equal(1, recorder.AlarmSilences);
            Assert.Equal(1, recorder.DispatchOpens);
            Assert.Equal(1, recorder.Saves);
            Assert.Equal(1, recorder.AudioMuteToggles);
            Assert.Equal(1, recorder.PauseToggles);
        });
    }

    private sealed class FakePresentationSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = new DrawingVisual();
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }
}
