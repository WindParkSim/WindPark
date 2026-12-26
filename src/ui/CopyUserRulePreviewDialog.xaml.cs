using System.Windows;
using System.Windows.Media;
using WindPark.UI.Theme;

namespace WindPark.UI;

public sealed record CopyRuleTargetRow(
    string SensorId,
    string SensorName,
    string StatusBadge,
    Brush TextBrush,
    Brush BadgeBorderBrush,
    Brush BadgeTextBrush,
    Brush RowBgBrush);

public partial class CopyUserRulePreviewDialog : Window
{
    public string SubtitleText { get; }
    public int TotalCount { get; }
    public int CopyCount { get; }
    public int SkipCount { get; }
    public bool CanProceed => CopyCount > 0;
    public Visibility EmptyVisibility => TotalCount == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ListVisibility => TotalCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public IReadOnlyList<CopyRuleTargetRow> Rows { get; }

    public CopyUserRulePreviewDialog(
        string subtitleText,
        IReadOnlyList<(string SensorId, string SensorName, bool AlreadyExists)> targets)
    {
        InitializeComponent();

        var pal = ScadaThemeManager.CurrentPalette;
        SubtitleText = subtitleText;
        TotalCount = targets.Count;
        CopyCount = targets.Count(static t => !t.AlreadyExists);
        SkipCount = targets.Count - CopyCount;

        var rows = new List<CopyRuleTargetRow>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            Brush rowBg = (i % 2 == 1) ? pal.BgPanel : Brushes.Transparent;
            rows.Add(new CopyRuleTargetRow(
                SensorId: t.SensorId,
                SensorName: t.SensorName,
                StatusBadge: t.AlreadyExists ? "SKIP (EXISTS)" : "WILL COPY",
                TextBrush: t.AlreadyExists ? pal.TextSecondary : pal.TextPrimary,
                BadgeBorderBrush: t.AlreadyExists ? pal.BorderMajor : pal.AccentNominal,
                BadgeTextBrush: t.AlreadyExists ? pal.TextSecondary : pal.AccentNominal,
                RowBgBrush: rowBg));
        }
        Rows = rows;

        DataContext = this;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
