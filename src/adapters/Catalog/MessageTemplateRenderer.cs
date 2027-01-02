using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using WindPark.Contracts.Common;

namespace WindPark.Adapters.Catalog;

/// <summary>
/// Zero-dependency structured template, CLDR plural, and deterministic pseudo-locale (<c>qps-ploc</c>) renderer (BL-184).
/// Runs strictly at the adapter/UI edge (<c>WindPark.Adapters</c>) so simulation engines never format English prose.
/// </summary>
public static class MessageTemplateRenderer
{
    public const string DefaultLocale = "en-US";
    public const string PseudoLocale = "qps-ploc";

    public static string Render(
        MessageTemplateSpec template,
        ImmutableArray<MessageArg> args,
        FrozenDictionary<string, string> localeTerms,
        string locale = DefaultLocale)
    {
        bool isPseudo = string.Equals(locale, PseudoLocale, StringComparison.OrdinalIgnoreCase);
        string pattern = SelectPluralBranch(template, args, locale);
        if (string.IsNullOrEmpty(pattern))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(pattern.Length + 32);
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c != '{')
            {
                AppendTextChar(sb, c, isPseudo);
                i++;
                continue;
            }

            int closeIdx = pattern.IndexOf('}', i + 1);
            if (closeIdx < 0)
            {
                AppendTextChar(sb, c, isPseudo);
                i++;
                continue;
            }

            ReadOnlySpan<char> rawToken = pattern.AsSpan(i + 1, closeIdx - i - 1);
            int colonIdx = rawToken.IndexOf(':');
            ReadOnlySpan<char> nameSpan = colonIdx >= 0 ? rawToken[..colonIdx] : rawToken;
            ReadOnlySpan<char> fmtSpan = colonIdx >= 0 ? rawToken[(colonIdx + 1)..] : ReadOnlySpan<char>.Empty;

            if (nameSpan.Length > 1 && nameSpan[0] == '@')
            {
                string keyOrParam = nameSpan[1..].ToString();
                string resolvedTerm = ResolveLocaleTerm(keyOrParam, args, localeTerms);
                AppendRenderedValue(sb, resolvedTerm, preserveIdentifier: false, isPseudo: isPseudo);
            }
            else
            {
                string paramName = nameSpan.ToString();
                if (TryFindArg(args, paramName, out var arg))
                {
                    string formatted = FormatArgValue(arg, fmtSpan, isPseudo);
                    bool preserveId = arg.Kind == MessageArgKind.ENTITY_ID;
                    AppendRenderedValue(sb, formatted, preserveIdentifier: preserveId, isPseudo: isPseudo && arg.Kind == MessageArgKind.STRING);
                }
                else
                {
                    // Keep unexpanded token visible so MessageCatalogContractTests catches any missing sample/runtime arg.
                    sb.Append('{').Append(rawToken).Append('}');
                }
            }

            i = closeIdx + 1;
        }

        if (isPseudo)
        {
            return $"[⟪ {sb} ⟫]";
        }

        return sb.ToString();
    }

    public static string PseudoLocalizePlainText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length + 24);
        AppendRenderedValue(sb, text, preserveIdentifier: false, isPseudo: true);
        return $"[⟪ {sb} ⟫]";
    }

    private static string SelectPluralBranch(MessageTemplateSpec spec, ImmutableArray<MessageArg> args, string locale)
    {
        if (!spec.IsPlural)
        {
            return spec.Plain ?? string.Empty;
        }

        long n = 0;
        if (!string.IsNullOrEmpty(spec.CountParam) && TryFindArg(args, spec.CountParam!, out var arg))
        {
            n = arg.Kind switch
            {
                MessageArgKind.INT => arg.IntValue ?? 0L,
                MessageArgKind.NUMBER => (long)Math.Round(arg.NumberValue ?? 0.0),
                _ => 0L
            };
        }

        long absN = Math.Abs(n);
        if (absN == 0 && !string.IsNullOrEmpty(spec.Zero))
        {
            return spec.Zero!;
        }

        string category = ResolveCldrPluralCategory(absN, locale);
        return category switch
        {
            "zero" when !string.IsNullOrEmpty(spec.Zero) => spec.Zero!,
            "one" when !string.IsNullOrEmpty(spec.One) => spec.One!,
            "two" when !string.IsNullOrEmpty(spec.Two) => spec.Two!,
            "few" when !string.IsNullOrEmpty(spec.Few) => spec.Few!,
            "many" when !string.IsNullOrEmpty(spec.Many) => spec.Many!,
            _ => spec.Other ?? spec.One ?? string.Empty
        };
    }

    private static string ResolveCldrPluralCategory(long absN, string locale)
    {
        // Standard Germanic / Romance / English / qps-ploc integer plural rule (1 -> one, else -> other),
        // with clean Slavic/Arabic category hooks when non-default overlays supply two/few/many.
        if (absN == 1)
        {
            return "one";
        }

        if (locale.StartsWith("pl", StringComparison.OrdinalIgnoreCase)
            || locale.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
        {
            long mod10 = absN % 10;
            long mod100 = absN % 100;
            if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14)
            {
                return "few";
            }

            return "many";
        }

        return "other";
    }

    private static string ResolveLocaleTerm(
        string keyOrParam,
        ImmutableArray<MessageArg> args,
        FrozenDictionary<string, string> localeTerms)
    {
        if (TryFindArg(args, keyOrParam, out var arg) && !string.IsNullOrWhiteSpace(arg.StringValue))
        {
            string lookupKey = arg.StringValue!.StartsWith('@') ? arg.StringValue[1..] : arg.StringValue;
            if (localeTerms.TryGetValue(lookupKey, out string? mapped))
            {
                return mapped;
            }

            return lookupKey;
        }

        return localeTerms.TryGetValue(keyOrParam, out string? directTerm) ? directTerm : keyOrParam;
    }

    private static string FormatArgValue(MessageArg arg, ReadOnlySpan<char> fmt, bool isPseudo)
    {
        switch (arg.Kind)
        {
            case MessageArgKind.INT:
            {
                long val = arg.IntValue ?? 0L;
                string raw = FormatInt(val, fmt);
                return isPseudo ? SwapNumberSeparators(raw) : raw;
            }
            case MessageArgKind.NUMBER:
            {
                double val = arg.NumberValue ?? 0.0;
                string raw = FormatNumber(val, fmt);
                return isPseudo ? SwapNumberSeparators(raw) : raw;
            }
            case MessageArgKind.LOCALE_KEY:
            case MessageArgKind.ENTITY_ID:
            case MessageArgKind.STRING:
            default:
                return arg.StringValue ?? string.Empty;
        }
    }

    private static string FormatInt(long val, ReadOnlySpan<char> fmt)
    {
        if (fmt.IsEmpty)
        {
            return val.ToString(CultureInfo.InvariantCulture);
        }

        if (fmt.Equals("usd0", StringComparison.OrdinalIgnoreCase) || fmt.Equals("usd", StringComparison.OrdinalIgnoreCase))
        {
            return val < 0
                ? $"-${Math.Abs(val).ToString("N0", CultureInfo.InvariantCulture)}"
                : $"${val.ToString("N0", CultureInfo.InvariantCulture)}";
        }

        if (fmt.Equals("N0", StringComparison.OrdinalIgnoreCase))
        {
            return val.ToString("N0", CultureInfo.InvariantCulture);
        }

        return val.ToString(fmt.ToString(), CultureInfo.InvariantCulture);
    }

    private static string FormatNumber(double val, ReadOnlySpan<char> fmt)
    {
        if (fmt.IsEmpty)
        {
            return val.ToString("0.##", CultureInfo.InvariantCulture);
        }

        if (fmt.Equals("0", StringComparison.Ordinal))
        {
            return val.ToString("F0", CultureInfo.InvariantCulture);
        }

        if (fmt.Equals("1", StringComparison.Ordinal))
        {
            return val.ToString("F1", CultureInfo.InvariantCulture);
        }

        if (fmt.Equals("2", StringComparison.Ordinal))
        {
            return val.ToString("F2", CultureInfo.InvariantCulture);
        }

        if (fmt.Equals("3", StringComparison.Ordinal))
        {
            return val.ToString("F3", CultureInfo.InvariantCulture);
        }

        if (fmt.Equals("usd0", StringComparison.OrdinalIgnoreCase) || fmt.Equals("usd", StringComparison.OrdinalIgnoreCase))
        {
            return val < 0
                ? $"-${Math.Abs(val).ToString("N0", CultureInfo.InvariantCulture)}"
                : $"${val.ToString("N0", CultureInfo.InvariantCulture)}";
        }

        if (fmt.Equals("usd1", StringComparison.OrdinalIgnoreCase))
        {
            return val < 0
                ? $"-${Math.Abs(val).ToString("F1", CultureInfo.InvariantCulture)}"
                : $"${val.ToString("F1", CultureInfo.InvariantCulture)}";
        }

        if (fmt.Equals("usd2", StringComparison.OrdinalIgnoreCase))
        {
            return val < 0
                ? $"-${Math.Abs(val).ToString("N2", CultureInfo.InvariantCulture)}"
                : $"${val.ToString("N2", CultureInfo.InvariantCulture)}";
        }

        return val.ToString(fmt.ToString(), CultureInfo.InvariantCulture);
    }

    private static string SwapNumberSeparators(string formatted)
    {
        if (formatted.IndexOfAny(['.', ',']) < 0)
        {
            return formatted;
        }

        return string.Create(formatted.Length, formatted, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                span[i] = src[i] switch
                {
                    '.' => ',',
                    ',' => '.',
                    _ => src[i]
                };
            }
        });
    }

    private static void AppendRenderedValue(StringBuilder sb, string text, bool preserveIdentifier, bool isPseudo)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (preserveIdentifier || !isPseudo)
        {
            sb.Append(text);
            return;
        }

        // Preserve embedded canonical uppercase IDs (e.g., TUR-001, WO-0042, GEAR-201) intact inside free strings.
        int i = 0;
        while (i < text.Length)
        {
            if (IsCanonicalUppercaseIdAt(text, i, out int tokenLen))
            {
                sb.Append(text, i, tokenLen);
                i += tokenLen;
                continue;
            }

            AppendTextChar(sb, text[i], isPseudo: true);
            i++;
        }
    }

    private static bool IsCanonicalUppercaseIdAt(string text, int start, out int length)
    {
        length = 0;
        if (start > 0 && char.IsLetterOrDigit(text[start - 1]))
        {
            return false;
        }

        int i = start;
        int letters = 0;
        while (i < text.Length && text[i] is >= 'A' and <= 'Z')
        {
            letters++;
            i++;
        }

        if (letters is < 2 or > 6 || i >= text.Length || text[i] != '-')
        {
            return false;
        }

        i++;
        int tail = 0;
        while (i < text.Length && (char.IsDigit(text[i]) || (text[i] is >= 'A' and <= 'Z') || text[i] == '-'))
        {
            tail++;
            i++;
        }

        if (tail < 1)
        {
            return false;
        }

        if (i < text.Length && char.IsLetter(text[i]))
        {
            return false;
        }

        length = i - start;
        return true;
    }

    private static void AppendTextChar(StringBuilder sb, char c, bool isPseudo)
    {
        if (!isPseudo)
        {
            sb.Append(c);
            return;
        }

        // ~35% deterministic pseudo-locale expansion on vowels.
        switch (c)
        {
            case 'a': sb.Append("áǎ"); break;
            case 'e': sb.Append("éě"); break;
            case 'i': sb.Append("íǐ"); break;
            case 'o': sb.Append("óǒ"); break;
            case 'u': sb.Append("úǔ"); break;
            case 'A': sb.Append("ÁǍ"); break;
            case 'E': sb.Append("ÉĚ"); break;
            case 'I': sb.Append("ÍǏ"); break;
            case 'O': sb.Append("ÓǑ"); break;
            case 'U': sb.Append("ÚǓ"); break;
            default: sb.Append(c); break;
        }
    }

    private static bool TryFindArg(ImmutableArray<MessageArg> args, string key, out MessageArg found)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i].Key, key, StringComparison.Ordinal))
            {
                found = args[i];
                return true;
            }
        }

        found = default;
        return false;
    }
}

public sealed record MessageTemplateSpec(
    string? Plain,
    string? CountParam = null,
    string? Zero = null,
    string? One = null,
    string? Two = null,
    string? Few = null,
    string? Many = null,
    string? Other = null)
{
    public bool IsPlural => !string.IsNullOrEmpty(CountParam);

    public static MessageTemplateSpec FromPlain(string text) => new(text);
}
