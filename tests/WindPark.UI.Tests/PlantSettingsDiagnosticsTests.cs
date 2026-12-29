using System.Windows.Controls;
using WindPark.Persistence;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class PlantSettingsDiagnosticsTests
{
    [Fact]
    public void PlantSettingsViewModel_DiagnosticsExport_DefaultsSaveSlotUnchecked_AndReportsBothChannels()
    {
        bool? capturedAttachSave = null;
        string? reportedStatus = null;

        var vm = new PlantSettingsViewModel(
            session: null,
            reportStatus: msg => reportedStatus = msg,
            settingsStore: null,
            onDebugModeChanged: null,
            exportDiagnosticsHandler: attachSave =>
            {
                capturedAttachSave = attachSave;
                return new DiagnosticBundleResult(
                    Succeeded: true,
                    ZipFilePath: @"C:\Temp\WindPark-Diagnostics-test.zip",
                    IncludedFileCount: 4,
                    ZipSizeBytes: 2048,
                    SummaryMessage: $"Diagnostic bundle exported. Attach at {DiagnosticSanitizer.IssuesUrl} or email {DiagnosticSanitizer.MaintainersEmail}.");
            });

        // Default opt-in toggle MUST start unchecked (privacy-first).
        Assert.False(vm.IncludeActiveSaveSlotInDiagnostics);
        Assert.False(vm.CanIncludeActiveSaveSlot);
        Assert.Contains(DiagnosticSanitizer.IssuesUrl, vm.DiagnosticBundleStatusHint, StringComparison.Ordinal);
        Assert.Contains(DiagnosticSanitizer.MaintainersEmail, vm.DiagnosticBundleStatusHint, StringComparison.Ordinal);

        Assert.True(vm.ExportDiagnosticBundleCommand.CanExecute(null));
        vm.ExportDiagnosticBundleCommand.Execute(null);

        Assert.Equal(false, capturedAttachSave);
        Assert.NotNull(reportedStatus);
        Assert.Contains(DiagnosticSanitizer.IssuesUrl, reportedStatus!, StringComparison.Ordinal);
        Assert.Contains(DiagnosticSanitizer.MaintainersEmail, reportedStatus!, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlRoomHelpWindow_ExposesExportDiagnosticBundleButton()
    {
        WpfTestStaRunner.Run(() =>
        {
            var help = new ControlRoomHelpWindow();
            var exportBtn = Assert.IsType<Button>(help.FindName("WP_HELP_EXPORT_DIAG_BTN"));
            Assert.Equal("Export Diagnostic Bundle...", exportBtn.Content);

            var footerStatus = Assert.IsType<TextBlock>(help.FindName("WP_HELP_FOOTER_STATUS"));
            Assert.Contains("github.com/WindParkSim/WindPark/issues", footerStatus.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(DiagnosticSanitizer.MaintainersEmail, footerStatus.Text, StringComparison.OrdinalIgnoreCase);
        });
    }
}
