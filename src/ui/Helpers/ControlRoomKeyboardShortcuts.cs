using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace WindPark.UI.Helpers;

public sealed record ControlRoomShortcutActions(
    Action TogglePauseResume,
    Action<string> SetSpeed,
    Action OpenHelp,
    Action SilenceAlarms,
    Action OpenDispatch,
    Action SaveNow,
    Action ToggleAudioMute,
    Func<bool>? TrySkipBootHydration = null,
    Func<bool>? TryAcknowledgeSelectedAlarm = null,
    Action? OpenReportsDetail = null);

/// <summary>
/// Single source of truth for global control-room keyboard shortcuts across MainWindow and
/// non-modal operational child windows (BL-142).
/// </summary>
public static class ControlRoomKeyboardShortcuts
{
    /// <summary>
    /// Returns true only when focus is inside an editable text input control (TextBoxBase,
    /// PasswordBox, or editable ComboBox), including internal visual/logical child elements.
    /// Non-editable ComboBoxes, Buttons, CheckBoxes, DataGrids, and TabItems return false so
    /// Spacebar reliably toggles Pause/Resume without re-triggering the last-clicked control.
    /// </summary>
    public static bool IsTextInputElement(object? element)
    {
        if (element is null)
        {
            return false;
        }

        if (element is TextBoxBase or PasswordBox or ComboBox { IsEditable: true })
        {
            return true;
        }

        if (element is not DependencyObject dep)
        {
            return false;
        }

        var current = dep;
        for (int depth = 0; depth < 24 && current is not null; depth++)
        {
            if (current is TextBoxBase or PasswordBox or ComboBox { IsEditable: true })
            {
                return true;
            }

            DependencyObject? parent = null;
            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                parent = VisualTreeHelper.GetParent(current);
            }
            parent ??= LogicalTreeHelper.GetParent(current);
            current = parent;
        }

        return false;
    }

    public static bool TryHandleKeyDown(
        Key key,
        ModifierKeys modifiers,
        object? focusedElement,
        ControlRoomShortcutActions actions)
    {
        if (IsTextInputElement(focusedElement))
        {
            return false;
        }

        if (key == Key.Escape)
        {
            return actions.TrySkipBootHydration?.Invoke() == true;
        }

        if (modifiers == ModifierKeys.None && key == Key.Back)
        {
            return actions.TryAcknowledgeSelectedAlarm?.Invoke() == true;
        }

        if (modifiers == ModifierKeys.None && key == Key.F1)
        {
            actions.OpenHelp();
            return true;
        }

        if (modifiers == ModifierKeys.None && key == Key.F9)
        {
            actions.SilenceAlarms();
            return true;
        }

        if (modifiers == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.D:
                    actions.OpenDispatch();
                    return true;
                case Key.S:
                    actions.SaveNow();
                    return true;
                case Key.M:
                    actions.ToggleAudioMute();
                    return true;
                case Key.E:
                    if (actions.OpenReportsDetail is not null)
                    {
                        actions.OpenReportsDetail();
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        if (modifiers != ModifierKeys.None)
        {
            return false;
        }

        switch (key)
        {
            case Key.Space:
                actions.TogglePauseResume();
                return true;
            case Key.D1:
            case Key.NumPad1:
                actions.SetSpeed("1");
                return true;
            case Key.D2:
            case Key.NumPad2:
                actions.SetSpeed("10");
                return true;
            case Key.D3:
            case Key.NumPad3:
                actions.SetSpeed("50");
                return true;
            case Key.D4:
            case Key.NumPad4:
                actions.SetSpeed("100");
                return true;
            default:
                return false;
        }
    }

    public static void AttachToChildWindow(Window childWindow, ControlRoomShortcutActions actions)
    {
        var childActions = actions with { TrySkipBootHydration = null, TryAcknowledgeSelectedAlarm = null };

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Handled)
            {
                return;
            }

            object? focused = Keyboard.FocusedElement ?? e.OriginalSource;
            if (TryHandleKeyDown(e.Key, Keyboard.Modifiers, focused, childActions))
            {
                e.Handled = true;
            }
        }

        void OnClosed(object? sender, EventArgs e)
        {
            childWindow.PreviewKeyDown -= OnPreviewKeyDown;
            childWindow.Closed -= OnClosed;
        }

        childWindow.PreviewKeyDown += OnPreviewKeyDown;
        childWindow.Closed += OnClosed;
    }
}
