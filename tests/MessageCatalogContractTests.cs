using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using Xunit;

namespace WindPark.Tests;

public sealed class MessageCatalogContractTests
{
    private static readonly int[] PluralBoundaryCounts = [0, 1, 2, 5];

    [Fact]
    public void EveryRegisteredMessageEntry_RendersCleanlyAcrossPluralBoundaries_MaxLength_AndPseudoLocale()
    {
        var enCatalog = MessageCatalog.Default;
        var plocCatalog = MessageCatalog.Pseudo;
        Assert.True(enCatalog.Count >= 10, "Expected baseline message registry entries to load.");

        foreach (var entry in enCatalog.Entries)
        {
            bool hasIntParam = entry.RequiredParams.Any(static p => p.Kind == MessageArgKind.INT);
            int[] countsToTest = entry.Template.IsPlural || (entry.DetailTemplate?.IsPlural ?? false) || hasIntParam
                ? PluralBoundaryCounts
                : [1];

            foreach (int countVal in countsToTest)
            {
                var args = BuildSampleArgs(entry, enCatalog, countVal);
                var ev = new EventEnvelope(
                    eventId: $"test-{entry.MessageId.ToLowerInvariant()}-{countVal}",
                    tick: 100,
                    sourceEngine: EngineId.PLANT_BESS_GRID,
                    targetEntityId: "TUR-001",
                    eventType: "CATALOG_CONTRACT_TEST",
                    visibility: EventVisibility.PLAYER_SCADA,
                    channel: entry.Channel,
                    messageId: entry.MessageId,
                    args: args);

                string renderedEn = enCatalog.FormatSummary(ev);
                Assert.False(string.IsNullOrWhiteSpace(renderedEn), $"{entry.MessageId} rendered empty en-US summary.");
                Assert.DoesNotContain("{", renderedEn, StringComparison.Ordinal);
                Assert.DoesNotContain("}", renderedEn, StringComparison.Ordinal);
                Assert.DoesNotContain("\u2014", renderedEn, StringComparison.Ordinal);
                Assert.True(
                    renderedEn.Length <= 360,
                    $"{entry.MessageId} (count={countVal}) exceeded 360-char SCADA row bound ({renderedEn.Length} chars): {renderedEn}");

                string renderedPloc = plocCatalog.FormatSummary(ev);
                Assert.StartsWith("[⟪ ", renderedPloc, StringComparison.Ordinal);
                Assert.EndsWith(" ⟫]", renderedPloc, StringComparison.Ordinal);
                Assert.DoesNotContain("{", renderedPloc, StringComparison.Ordinal);
                Assert.DoesNotContain("}", renderedPloc, StringComparison.Ordinal);
                Assert.True(
                    renderedPloc.Length <= 540,
                    $"{entry.MessageId} (count={countVal}) exceeded 540-char qps-ploc bound ({renderedPloc.Length} chars).");

                if (entry.TitleTemplate is not null)
                {
                    string? titleEn = enCatalog.FormatTitle(entry.MessageId, args);
                    Assert.False(string.IsNullOrWhiteSpace(titleEn));
                    Assert.DoesNotContain("{", titleEn!, StringComparison.Ordinal);
                    Assert.True(titleEn!.Length <= 120);
                }

                if (entry.DetailTemplate is not null)
                {
                    string? detailEn = enCatalog.FormatDetail(entry.MessageId, args);
                    Assert.False(string.IsNullOrWhiteSpace(detailEn));
                    Assert.DoesNotContain("{", detailEn!, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void PseudoLocale_ExpandsProse_SwapsNumberSeparators_AndPreservesCanonicalEntityIds()
    {
        var spec = new MessageTemplateSpec(
            Plain: null,
            CountParam: "count",
            One: "{unitId}: Curtailment capped {count} unit at {mw:1} MW ({cost:usd0}).",
            Other: "{unitId}: Curtailment capped {count} units at {mw:1} MW ({cost:usd0}).");
        var terms = System.Collections.Frozen.FrozenDictionary<string, string>.Empty;

        var argsOne = ImmutableArray.Create(
            MessageArg.EntityId("unitId", "TUR-004"),
            MessageArg.Int("count", 1),
            MessageArg.Number("mw", 12.5),
            MessageArg.Number("cost", 1250));
        string enOne = MessageTemplateRenderer.Render(spec, argsOne, terms, MessageTemplateRenderer.DefaultLocale);
        Assert.Equal("TUR-004: Curtailment capped 1 unit at 12.5 MW ($1,250).", enOne);

        var argsMany = ImmutableArray.Create(
            MessageArg.EntityId("unitId", "TUR-004"),
            MessageArg.Int("count", 6),
            MessageArg.Number("mw", 12.5),
            MessageArg.Number("cost", 1250));
        string enMany = MessageTemplateRenderer.Render(spec, argsMany, terms, MessageTemplateRenderer.DefaultLocale);
        Assert.Equal("TUR-004: Curtailment capped 6 units at 12.5 MW ($1,250).", enMany);

        string plocMany = MessageTemplateRenderer.Render(spec, argsMany, terms, MessageTemplateRenderer.PseudoLocale);
        Assert.Contains("TUR-004", plocMany, StringComparison.Ordinal);
        Assert.Contains("12,5", plocMany, StringComparison.Ordinal);
        Assert.Contains("$1.250", plocMany, StringComparison.Ordinal);
        Assert.True(plocMany.Length > enMany.Length * 1.25);
    }

    [Fact]
    public void NonDefaultLocaleOverlay_OverridesTranslatedTemplatesAndTerms_WhilePreservingFallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-msg-overlay-{Guid.NewGuid():N}");
        try
        {
            string regDir = Path.Combine(tempDir, "registry");
            string esDir = Path.Combine(tempDir, "locales", "es-ES");
            Directory.CreateDirectory(regDir);
            Directory.CreateDirectory(esDir);

            File.WriteAllText(Path.Combine(regDir, "turbine.json"), """
                {
                  "schemaVersion": "0.1.0",
                  "domainShard": "turbine",
                  "csharpClassSuffix": "Turbine",
                  "ownerEngines": ["TURBINE_SUBSYSTEMS"],
                  "allowedPrefixes": ["TURB"],
                  "localeTerms": { "state.spinning_up": "Spin-Up" },
                  "entries": [
                    {
                      "messageId": "NTC_TURB_SPIN_UP",
                      "channel": "NOTICE",
                      "noticeDefaults": { "noticeTag": "COMMAND", "noticePriority": "OP_LOG", "defaultActorKind": "OPERATOR" },
                      "requiredParams": [
                        { "name": "unitId", "kind": "ENTITY_ID" },
                        { "name": "stateKey", "kind": "LOCALE_KEY" }
                      ],
                      "template": "{unitId}: {@stateKey} activated."
                    },
                    {
                      "messageId": "NTC_TURB_PARKED",
                      "channel": "NOTICE",
                      "noticeDefaults": { "noticeTag": "COMMAND", "noticePriority": "OP_LOG", "defaultActorKind": "OPERATOR" },
                      "requiredParams": [{ "name": "unitId", "kind": "ENTITY_ID" }],
                      "template": "{unitId}: Parked."
                    }
                  ]
                }
                """);

            File.WriteAllText(Path.Combine(esDir, "turbine.json"), """
                {
                  "schemaVersion": "0.1.0",
                  "locale": "es-ES",
                  "domainShard": "turbine",
                  "localeTerms": { "state.spinning_up": "Arranque" },
                  "entries": {
                    "NTC_TURB_SPIN_UP": {
                      "template": "{unitId}: {@stateKey} activado."
                    }
                  }
                }
                """);

            var esCatalog = MessageCatalog.LoadFromDisk("es-ES", tempDir);
            var spinEv = new EventEnvelope(
                eventId: "ev-1",
                tick: 1,
                sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                targetEntityId: "TUR-002",
                eventType: "SPIN_UP",
                visibility: EventVisibility.PLAYER_SCADA,
                channel: EventChannel.NOTICE,
                messageId: "NTC_TURB_SPIN_UP",
                args: ImmutableArray.Create(
                    MessageArg.EntityId("unitId", "TUR-002"),
                    MessageArg.LocaleKey("stateKey", "state.spinning_up")));
            Assert.Equal("TUR-002: Arranque activado.", esCatalog.FormatSummary(spinEv));

            // Unoverridden entry falls back cleanly to authoritative en-US shard.
            var parkEv = new EventEnvelope(
                eventId: "ev-2",
                tick: 2,
                sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                targetEntityId: "TUR-002",
                eventType: "PARKED",
                visibility: EventVisibility.PLAYER_SCADA,
                channel: EventChannel.NOTICE,
                messageId: "NTC_TURB_PARKED",
                args: ImmutableArray.Create(MessageArg.EntityId("unitId", "TUR-002")));
            Assert.Equal("TUR-002: Parked.", esCatalog.FormatSummary(parkEv));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static ImmutableArray<MessageArg> BuildSampleArgs(
        MessageCatalogEntry entry,
        MessageCatalog catalog,
        int overrideIntCount)
    {
        if (entry.RequiredParams.IsEmpty)
        {
            return ImmutableArray<MessageArg>.Empty;
        }

        string firstTermKey = catalog.LocaleTerms.Keys.FirstOrDefault() ?? "sender.scada_ops";
        var builder = ImmutableArray.CreateBuilder<MessageArg>(entry.RequiredParams.Length);

        foreach (var p in entry.RequiredParams)
        {
            JsonElement? sample = null;
            if (entry.SampleArgs is not null && entry.SampleArgs.TryGetValue(p.Name, out var found))
            {
                sample = found;
            }

            switch (p.Kind)
            {
                case MessageArgKind.INT:
                {
                    bool isPluralCount = string.Equals(entry.Template.CountParam, p.Name, StringComparison.Ordinal)
                        || string.Equals(entry.DetailTemplate?.CountParam, p.Name, StringComparison.Ordinal);
                    long val = isPluralCount
                        ? overrideIntCount
                        : (sample is { ValueKind: JsonValueKind.Number } je && je.TryGetInt64(out long sv) ? sv : overrideIntCount);
                    builder.Add(MessageArg.Int(p.Name, val));
                    break;
                }
                case MessageArgKind.NUMBER:
                {
                    double val = sample is { ValueKind: JsonValueKind.Number } je && je.TryGetDouble(out double dv) ? dv : 42.5;
                    builder.Add(MessageArg.Number(p.Name, val));
                    break;
                }
                case MessageArgKind.ENTITY_ID:
                {
                    string val = sample is { ValueKind: JsonValueKind.String } je ? je.GetString() ?? "TUR-001" : "TUR-001";
                    builder.Add(MessageArg.EntityId(p.Name, val));
                    break;
                }
                case MessageArgKind.LOCALE_KEY:
                {
                    string val = sample is { ValueKind: JsonValueKind.String } je ? je.GetString() ?? firstTermKey : firstTermKey;
                    builder.Add(MessageArg.LocaleKey(p.Name, val));
                    break;
                }
                default:
                {
                    string val = sample is { ValueKind: JsonValueKind.String } je ? je.GetString() ?? "Sample" : "Sample";
                    builder.Add(MessageArg.String(p.Name, val));
                    break;
                }
            }
        }

        return builder.ToImmutable();
    }
}
