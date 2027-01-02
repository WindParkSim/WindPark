using System.Collections.Frozen;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using WindPark.Contracts.Common;

namespace WindPark.Adapters.Catalog;

public sealed record MessageParamDefinition(
    string Name,
    MessageArgKind Kind,
    string? Format = null);

public sealed record MessageCatalogEntry(
    string MessageId,
    string DomainShard,
    EventChannel Channel,
    MessageTemplateSpec Template,
    MessageTemplateSpec? TitleTemplate,
    MessageTemplateSpec? DetailTemplate,
    ImmutableArray<MessageParamDefinition> RequiredParams,
    IReadOnlyDictionary<string, JsonElement>? SampleArgs = null);

/// <summary>
/// Immutable <see cref="FrozenDictionary{TKey,TValue}"/>-backed player message catalog loaded from
/// <c>data/messages/registry/*.json</c> and optional non-default <c>data/messages/locales/&lt;locale&gt;/*.json</c> overlays.
/// Injected into top-level ViewModels (never subscribed per-row to static events).
/// </summary>
public sealed class MessageCatalog
{
    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Lazy<MessageCatalog> DefaultEnUsLazy =
        new(() => LoadFromDisk(MessageTemplateRenderer.DefaultLocale), isThreadSafe: true);

    private static readonly Lazy<MessageCatalog> PseudoLocaleLazy =
        new(() => LoadFromDisk(MessageTemplateRenderer.PseudoLocale), isThreadSafe: true);

    private readonly FrozenDictionary<string, MessageCatalogEntry> _entries;
    private readonly FrozenDictionary<string, string> _localeTerms;

    public MessageCatalog(
        string locale,
        FrozenDictionary<string, MessageCatalogEntry> entries,
        FrozenDictionary<string, string> localeTerms)
    {
        Locale = string.IsNullOrWhiteSpace(locale) ? MessageTemplateRenderer.DefaultLocale : locale.Trim();
        _entries = entries ?? FrozenDictionary<string, MessageCatalogEntry>.Empty;
        _localeTerms = localeTerms ?? FrozenDictionary<string, string>.Empty;
    }

    public static MessageCatalog Default => DefaultEnUsLazy.Value;

    public static MessageCatalog Pseudo => PseudoLocaleLazy.Value;

    public static MessageCatalog ForLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale)
            || string.Equals(locale, MessageTemplateRenderer.DefaultLocale, StringComparison.OrdinalIgnoreCase))
        {
            return Default;
        }

        if (string.Equals(locale, MessageTemplateRenderer.PseudoLocale, StringComparison.OrdinalIgnoreCase))
        {
            return Pseudo;
        }

        return LoadFromDisk(locale.Trim());
    }

    public string Locale { get; }

    public int Count => _entries.Count;

    public IEnumerable<MessageCatalogEntry> Entries => _entries.Values;

    public FrozenDictionary<string, string> LocaleTerms => _localeTerms;

    public bool TryGetEntry(string? messageId, out MessageCatalogEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            entry = null;
            return false;
        }

        return _entries.TryGetValue(messageId, out entry);
    }

    public string ResolveSenderDisplay(string? senderId)
    {
        if (string.IsNullOrWhiteSpace(senderId))
        {
            return "SCADA OPS";
        }

        string trimmed = senderId.Trim();
        if (trimmed.StartsWith('@'))
        {
            string termKey = trimmed[1..];
            if (_localeTerms.TryGetValue(termKey, out string? term))
            {
                return string.Equals(Locale, MessageTemplateRenderer.PseudoLocale, StringComparison.OrdinalIgnoreCase)
                    ? MessageTemplateRenderer.PseudoLocalizePlainText(term)
                    : term;
            }

            return termKey.ToUpperInvariant();
        }

        return trimmed.ToUpperInvariant();
    }

    public string FormatSummary(EventEnvelope ev)
    {
        ArgumentNullException.ThrowIfNull(ev);

        if (!string.IsNullOrWhiteSpace(ev.MessageId) && _entries.TryGetValue(ev.MessageId, out var entry))
        {
            return MessageTemplateRenderer.Render(entry.Template, ev.Args, _localeTerms, Locale);
        }

        if (!string.IsNullOrWhiteSpace(ev.LegacyRawSummary))
        {
            return string.Equals(Locale, MessageTemplateRenderer.PseudoLocale, StringComparison.OrdinalIgnoreCase)
                ? MessageTemplateRenderer.PseudoLocalizePlainText(ev.LegacyRawSummary)
                : ev.LegacyRawSummary;
        }

        return ev.MessageId ?? ev.EventType;
    }

    public string? FormatTitle(string? messageId, ImmutableArray<MessageArg> args = default)
    {
        if (string.IsNullOrWhiteSpace(messageId) || !_entries.TryGetValue(messageId, out var entry) || entry.TitleTemplate is null)
        {
            return null;
        }

        var safeArgs = args.IsDefault ? ImmutableArray<MessageArg>.Empty : args;
        return MessageTemplateRenderer.Render(entry.TitleTemplate, safeArgs, _localeTerms, Locale);
    }

    public string? FormatDetail(string? messageId, ImmutableArray<MessageArg> args = default)
    {
        if (string.IsNullOrWhiteSpace(messageId) || !_entries.TryGetValue(messageId, out var entry) || entry.DetailTemplate is null)
        {
            return null;
        }

        var safeArgs = args.IsDefault ? ImmutableArray<MessageArg>.Empty : args;
        return MessageTemplateRenderer.Render(entry.DetailTemplate, safeArgs, _localeTerms, Locale);
    }

    public static MessageCatalog LoadFromDisk(string locale = MessageTemplateRenderer.DefaultLocale, string? dataMessagesRoot = null)
    {
        string root = dataMessagesRoot ?? LocateMessagesDirectory();
        string registryDir = Path.Combine(root, "registry");
        var entries = new Dictionary<string, MessageCatalogEntry>(StringComparer.Ordinal);
        var terms = new Dictionary<string, string>(StringComparer.Ordinal);

        if (Directory.Exists(registryDir))
        {
            foreach (string shardPath in Directory.EnumerateFiles(registryDir, "*.json").OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(shardPath), new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                var rootEl = doc.RootElement;
                string domainShard = rootEl.TryGetProperty("domainShard", out var ds) && ds.ValueKind == JsonValueKind.String
                    ? ds.GetString() ?? Path.GetFileNameWithoutExtension(shardPath)
                    : Path.GetFileNameWithoutExtension(shardPath);

                if (rootEl.TryGetProperty("localeTerms", out var termsEl) && termsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in termsEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            terms[prop.Name] = prop.Value.GetString() ?? string.Empty;
                        }
                    }
                }

                if (!rootEl.TryGetProperty("entries", out var entriesEl) || entriesEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var item in entriesEl.EnumerateArray())
                {
                    if (!item.TryGetProperty("messageId", out var midEl) || midEl.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string mid = midEl.GetString()!;
                    string chStr = item.TryGetProperty("channel", out var chEl) && chEl.ValueKind == JsonValueKind.String
                        ? chEl.GetString() ?? "ALERT"
                        : "ALERT";
                    Enum.TryParse<EventChannel>(chStr, ignoreCase: true, out var channel);

                    var tpl = ParseTemplateSpec(item.GetProperty("template"));
                    var titleTpl = item.TryGetProperty("titleTemplate", out var tt) && tt.ValueKind != JsonValueKind.Null
                        ? ParseTemplateSpec(tt)
                        : null;
                    var detailTpl = item.TryGetProperty("detailTemplate", out var dt) && dt.ValueKind != JsonValueKind.Null
                        ? ParseTemplateSpec(dt)
                        : null;

                    var reqBuilder = ImmutableArray.CreateBuilder<MessageParamDefinition>();
                    if (item.TryGetProperty("requiredParams", out var rpArr) && rpArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var rp in rpArr.EnumerateArray())
                        {
                            string pName = rp.GetProperty("name").GetString() ?? string.Empty;
                            string pKindStr = rp.GetProperty("kind").GetString() ?? "STRING";
                            Enum.TryParse<MessageArgKind>(pKindStr, ignoreCase: true, out var pKind);
                            string? pFmt = rp.TryGetProperty("format", out var pf) && pf.ValueKind == JsonValueKind.String
                                ? pf.GetString()
                                : null;
                            reqBuilder.Add(new MessageParamDefinition(pName, pKind, pFmt));
                        }
                    }

                    Dictionary<string, JsonElement>? sampleMap = null;
                    if (item.TryGetProperty("sampleArgs", out var saObj) && saObj.ValueKind == JsonValueKind.Object)
                    {
                        sampleMap = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(saObj.GetRawText(), ReadJsonOptions);
                    }

                    entries[mid] = new MessageCatalogEntry(
                        MessageId: mid,
                        DomainShard: domainShard,
                        Channel: channel,
                        Template: tpl,
                        TitleTemplate: titleTpl,
                        DetailTemplate: detailTpl,
                        RequiredParams: reqBuilder.ToImmutable(),
                        SampleArgs: sampleMap);
                }
            }
        }

        // Apply optional non-default locale overlay shards if present on disk.
        if (!string.Equals(locale, MessageTemplateRenderer.DefaultLocale, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(locale, MessageTemplateRenderer.PseudoLocale, StringComparison.OrdinalIgnoreCase))
        {
            string overlayDir = Path.Combine(root, "locales", locale);
            if (Directory.Exists(overlayDir))
            {
                foreach (string overlayPath in Directory.EnumerateFiles(overlayDir, "*.json").OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(overlayPath));
                    var rootEl = doc.RootElement;
                    if (rootEl.TryGetProperty("localeTerms", out var oTerms) && oTerms.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in oTerms.EnumerateObject())
                        {
                            if (prop.Value.ValueKind == JsonValueKind.String)
                            {
                                terms[prop.Name] = prop.Value.GetString() ?? string.Empty;
                            }
                        }
                    }

                    if (rootEl.TryGetProperty("entries", out var oEntries) && oEntries.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in oEntries.EnumerateObject())
                        {
                            if (!entries.TryGetValue(prop.Name, out var baseEntry))
                            {
                                continue;
                            }

                            var val = prop.Value;
                            var nextTpl = val.TryGetProperty("template", out var ot) ? ParseTemplateSpec(ot) : baseEntry.Template;
                            var nextTitle = val.TryGetProperty("titleTemplate", out var ott) && ott.ValueKind != JsonValueKind.Null
                                ? ParseTemplateSpec(ott)
                                : baseEntry.TitleTemplate;
                            var nextDetail = val.TryGetProperty("detailTemplate", out var odt) && odt.ValueKind != JsonValueKind.Null
                                ? ParseTemplateSpec(odt)
                                : baseEntry.DetailTemplate;

                            entries[prop.Name] = baseEntry with
                            {
                                Template = nextTpl,
                                TitleTemplate = nextTitle,
                                DetailTemplate = nextDetail
                            };
                        }
                    }
                }
            }
        }

        return new MessageCatalog(locale, entries.ToFrozenDictionary(StringComparer.Ordinal), terms.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static MessageTemplateSpec ParseTemplateSpec(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            return MessageTemplateSpec.FromPlain(el.GetString() ?? string.Empty);
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            string? ReadOpt(string name) =>
                el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

            return new MessageTemplateSpec(
                Plain: null,
                CountParam: ReadOpt("countParam"),
                Zero: ReadOpt("zero"),
                One: ReadOpt("one"),
                Two: ReadOpt("two"),
                Few: ReadOpt("few"),
                Many: ReadOpt("many"),
                Other: ReadOpt("other"));
        }

        return MessageTemplateSpec.FromPlain(string.Empty);
    }

    private static string LocateMessagesDirectory()
    {
        string baseDir = AppContext.BaseDirectory;
        string packaged = Path.Combine(baseDir, "data", "messages");
        if (Directory.Exists(packaged))
        {
            return packaged;
        }

        var dir = new DirectoryInfo(baseDir);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "data", "messages");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return packaged;
    }
}
