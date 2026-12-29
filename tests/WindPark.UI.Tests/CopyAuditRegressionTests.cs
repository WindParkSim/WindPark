using System.Text.RegularExpressions;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.UI;
using WindPark.UI.Helpers;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-150 regression guard ensuring player-facing catalogs, walkthroughs, and dialogs stay free
/// of internal tick/engine jargon, em-dashes, and raw enum leaks.
/// </summary>
[Collection("WpfUi")]
public sealed class CopyAuditRegressionTests
{
    private static readonly Regex ForbiddenJargonRegex = new(
        @"\b(?:next\s+tick|0-tick|reconcil(?:e|ing|ed|es|iation)|unpause)\b|exp/ui-flat-hmi|\b(?:MANUAL_BESS|MANUAL_OFF|MANUAL_GRID|MANUAL_DIESEL|MANUAL_UPS|GRID_STATION_SERVICE|BACKUP_DIESEL_GENERATOR|IDLE_OFF)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static void AssertCleanCopy(string surface, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        Assert.DoesNotContain("\u2014", text);
        Assert.False(
            ForbiddenJargonRegex.IsMatch(text),
            $"Player-facing surface '{surface}' contains forbidden internal jargon: \"{text}\"");
    }

    [Fact]
    public void UpgradeCatalog_ContainsZeroForbiddenJargonOrEmDashes()
    {
        foreach (var item in UpgradeCatalog.All)
        {
            AssertCleanCopy($"UpgradeCatalog:{item.Id}.Name", item.Name);
            AssertCleanCopy($"UpgradeCatalog:{item.Id}.OffshoreName", item.OffshoreName);
            AssertCleanCopy($"UpgradeCatalog:{item.Id}.Effect", item.Effect);
            AssertCleanCopy($"UpgradeCatalog:{item.Id}.LotoSummary", item.LotoSummary);
            foreach (string perk in item.Perks)
            {
                AssertCleanCopy($"UpgradeCatalog:{item.Id}.Perk", perk);
            }
        }
    }

    [Fact]
    public void DispatchCatalog_ContainsZeroForbiddenJargonOrEmDashes()
    {
        var catalog = DispatchCatalog.LoadDefault();
        foreach (var tpl in catalog.DispatchTypes)
        {
            AssertCleanCopy($"DispatchCatalog:{tpl.TemplateId}.DisplayName", tpl.DisplayName);
            AssertCleanCopy($"DispatchCatalog:{tpl.TemplateId}.Description", tpl.Description);
        }
    }

    [Fact]
    public void ScadaMessageDialog_AndWalkthroughCopy_AreClean()
    {
        AssertCleanCopy("WelcomeMessageBody", ScadaMessageDialog.WelcomeMessageBody);
        AssertCleanCopy("WelcomeMessageSignature", ScadaMessageDialog.WelcomeMessageSignature);
        AssertCleanCopy("WelcomeMessagePostscript", ScadaMessageDialog.WelcomeMessagePostscript);
        AssertCleanCopy("DisableAllToursImpactSummary", UiWalkthroughCoordinator.DisableAllToursImpactSummary);

        WpfTestStaRunner.Run(() =>
        {
            var welcome = ScadaMessageDialog.CreateWelcomeDialog();
            AssertCleanCopy("WelcomeDialog.Title", welcome.Title);
            Assert.DoesNotContain("\u2014", welcome.Title);
        });
    }
}
