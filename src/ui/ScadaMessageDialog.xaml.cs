using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI;

public sealed record MessageBodyBlock(bool IsBullet, string Text);

/// <summary>
/// Reusable framed SCADA narrative / welcome / guided-tutorial modal dialog (UI Style Guide Section 7.6).
/// Displays calm, readable prose and hanging-indent bullet lists inside a standard neutral-framed dark SCADA card
/// with a single right-pinned ALL CAPS dismiss button (never using confirmation Purple PROCEED).
/// </summary>
public partial class ScadaMessageDialog : Window
{
    public const string WelcomeMessageBody =
        "Welcome to WindPark, a full-featured simulation of a utility-grade wind power plant control panel.\n\n" +
        "Harness the power of the wind and run your own facility:\n" +
        "* Monitor Supervisory Control and Data Acquisition (SCADA) alarms across thousands of sensors.\n" +
        "* Dispatch plant crews to tackle realistic events and complex faults.\n" +
        "* Keep an eye on plant finances to capitalize on market dynamics.\n" +
        "* Turn hard-earned funds into mega-sized utility construction projects.\n" +
        "* Command a fleet of realistically modeled wind turbines.\n\n" +
        "Start with the Texas map for a gentle beginning, or ramp up the difficulty to maximum by managing an aging wind power plant in California. " +
        "Unique challenges await your discovery with each new map.";

    public const string WelcomeMessageSignature = "Thank you for playing,\n-WindPark Dev Team";

    public const string WelcomeMessagePostscript = "P.S. WindPark is still in active development. We would love your feedback.";

    private static readonly FontFamily BodyFont = new("Segoe UI");
    private static Brush BodyBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush BulletAccentBrush => ScadaThemeManager.CurrentPalette.AccentSteel;
    private readonly string _messageBody;

    public ScadaMessageDialog(
        string title,
        string messageBody,
        string? eyebrow = null,
        string? signature = null,
        string dismissButtonLabel = "CONTINUE",
        string? windowTitle = null,
        string? footerHint = null,
        string? postscript = null)
    {
        InitializeComponent();
        _messageBody = messageBody;

        Title = string.IsNullOrWhiteSpace(windowTitle) ? $"WindPark — {title}" : windowTitle;
        WP_MSG_TITLE.Text = title;
        PopulateFormattedBody(messageBody);
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => ScadaThemeManager.ThemeChanged -= OnThemeChanged;

        if (string.IsNullOrWhiteSpace(eyebrow))
        {
            WP_MSG_EYEBROW.Visibility = Visibility.Collapsed;
        }
        else
        {
            WP_MSG_EYEBROW.Text = eyebrow.Trim().ToUpperInvariant();
            WP_MSG_EYEBROW.Visibility = Visibility.Visible;
        }

        if (string.IsNullOrWhiteSpace(signature))
        {
            WP_MSG_SIGNATURE.Visibility = Visibility.Collapsed;
        }
        else
        {
            WP_MSG_SIGNATURE.Text = signature;
            WP_MSG_SIGNATURE.Visibility = Visibility.Visible;
        }

        if (string.IsNullOrWhiteSpace(postscript))
        {
            WP_MSG_POSTSCRIPT.Visibility = Visibility.Collapsed;
        }
        else
        {
            WP_MSG_POSTSCRIPT.Text = postscript;
            WP_MSG_POSTSCRIPT.Visibility = Visibility.Visible;
        }

        WP_MSG_FOOTER_HINT.Text = footerHint ?? string.Empty;
        WP_MSG_DISMISS_BTN.Content = string.IsNullOrWhiteSpace(dismissButtonLabel)
            ? "CONTINUE"
            : dismissButtonLabel.Trim().ToUpperInvariant();

        DialogSizeMemory.AttachVariableContentFit(this, WP_MSG_BODY_SCROLL);
    }

    public static ScadaMessageDialog CreateWelcomeDialog() =>
        new(
            title: "Welcome to WindPark",
            messageBody: WelcomeMessageBody,
            eyebrow: "WINDPARK // CONTROL ROOM WELCOME",
            signature: WelcomeMessageSignature,
            dismissButtonLabel: "CONTINUE",
            windowTitle: "WindPark — Welcome",
            footerHint: "Press Enter or click CONTINUE to take command",
            postscript: WelcomeMessagePostscript);

    /// <summary>
    /// Parses plain text containing paragraphs and Markdown-style bullets (<c>* </c> or <c>• </c>)
    /// into ordered rendering blocks so bulleted lists render with proper hanging indentation.
    /// </summary>
    public static IReadOnlyList<MessageBodyBlock> ParseBodyBlocks(string? messageBody)
    {
        if (string.IsNullOrWhiteSpace(messageBody))
        {
            return Array.Empty<MessageBodyBlock>();
        }

        var blocks = new List<MessageBodyBlock>();
        string[] lines = messageBody.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var paragraphLines = new List<string>();

        void FlushParagraph()
        {
            if (paragraphLines.Count == 0) return;
            blocks.Add(new MessageBodyBlock(IsBullet: false, Text: string.Join("\n", paragraphLines)));
            paragraphLines.Clear();
        }

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            if (trimmed.StartsWith("* ", StringComparison.Ordinal) || trimmed.StartsWith("• ", StringComparison.Ordinal))
            {
                FlushParagraph();
                string bulletText = trimmed[2..].Trim();
                if (bulletText.Length > 0)
                {
                    blocks.Add(new MessageBodyBlock(IsBullet: true, Text: bulletText));
                }
            }
            else
            {
                paragraphLines.Add(trimmed);
            }
        }

        FlushParagraph();
        return blocks;
    }

    private void PopulateFormattedBody(string messageBody)
    {
        WP_MSG_BODY_STACK.Children.Clear();
        var blocks = ParseBodyBlocks(messageBody);

        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            bool nextIsBullet = i + 1 < blocks.Count && blocks[i + 1].IsBullet;
            bool isLast = i == blocks.Count - 1;

            if (block.IsBullet)
            {
                var row = new Grid
                {
                    Margin = new Thickness(12, 0, 0, nextIsBullet ? 5 : (isLast ? 8 : 12))
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var dot = new TextBlock
                {
                    Text = "•",
                    FontFamily = BodyFont,
                    FontSize = 14,
                    FontWeight = FontWeights.Bold,
                    Foreground = BulletAccentBrush,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -1, 0, 0)
                };
                Grid.SetColumn(dot, 0);

                var text = new TextBlock
                {
                    Text = block.Text,
                    FontFamily = BodyFont,
                    FontSize = 13,
                    LineHeight = 20,
                    Foreground = BodyBrush,
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(text, 1);

                row.Children.Add(dot);
                row.Children.Add(text);
                WP_MSG_BODY_STACK.Children.Add(row);
            }
            else
            {
                var para = new TextBlock
                {
                    Text = block.Text,
                    FontFamily = BodyFont,
                    FontSize = 13,
                    LineHeight = 20,
                    Foreground = BodyBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, nextIsBullet ? 7 : (isLast ? 8 : 11))
                };
                WP_MSG_BODY_STACK.Children.Add(para);
            }
        }
    }

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => PopulateFormattedBody(_messageBody));
            }
            return;
        }
        PopulateFormattedBody(_messageBody);
    }

    private void DismissButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
