using System.Globalization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace LexPOS.Core.Services.LexAlerts;

public static partial class LexPosSpeechFormatter
{
    private static readonly Dictionary<string, string> PhraseReplacements = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jean carlos"] = "Yan Carlos",
        ["jean carlo"] = "Yan Carlo",
        ["jean pierre"] = "Yan Pier",
        ["jean pier"] = "Yan Pier",
        ["jean paul"] = "Yan Pol",
        ["jean pool"] = "Yan Pol",
        ["gian carlo"] = "Yancarlo",
        ["gian carlos"] = "Yancarlos",
        ["gian piero"] = "Yanpiero",
        ["del aguila"] = "del Águila",
        ["de la o"] = "de la O"
    };

    private static readonly Dictionary<string, string> DottedAbbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jr"] = "Jirón",
        ["av"] = "Avenida",
        ["sr"] = "Señor",
        ["sra"] = "Señora",
        ["srta"] = "Señorita",
        ["dr"] = "Doctor",
        ["dra"] = "Doctora",
        ["ing"] = "Ingeniero",
        ["lic"] = "Licenciado",
        ["prof"] = "Profesor"
    };

    private static readonly Dictionary<string, string> ExactWordPhonetics = new(StringComparer.OrdinalIgnoreCase)
    {
        ["junior"] = "Yunior",
        ["jhair"] = "Yair",
        ["jhayr"] = "Yair",
        ["jhordan"] = "Yordan",
        ["jhon"] = "Yon",
        ["jhonatan"] = "Yonatan",
        ["jhony"] = "Yoni",
        ["jhoselin"] = "Yoselin",
        ["jhoselyn"] = "Yoselin",
        ["jhuliana"] = "Yuliana",
        ["brayan"] = "Braian",
        ["bryan"] = "Braian",
        ["xiomara"] = "Siomara",
        ["yordy"] = "Yordi",
        ["stiven"] = "Estiven",
        ["stephanie"] = "Estéfani",
        ["stephany"] = "Estéfani",
        ["ccahuana"] = "Cahuana",
        ["ccori"] = "Cori"
    };

    public static string MapWalletDisplayLabel(string? walletId)
    {
        string raw = (walletId ?? string.Empty).Trim().ToLowerInvariant();
        return raw switch
        {
            "yape" => "Yape",
            "plin" or "plin_interbank" => "Plin Interbank",
            "plin_bbva" => "BBVA",
            "bbva_empresas" => "BBVA Empresas",
            "plin_scotiabank" => "Plin Scotiabank",
            "bcp_movil" => "BCP",
            "agora" => "Sip",
            "lemon" or "lemon_cash" => "Lemon Cash",
            "izipay" or "izipay_ya" => "Izipay",
            "manual_cash" => "Efectivo",
            "test_sim" => "Yape de prueba",
            "" => "Yape",
            _ => raw.Replace('_', ' ').ToUpperInvariant()
        };
    }

    public static string MapWalletForSpeech(string? walletId)
    {
        string label = MapWalletDisplayLabel(walletId);
        return label switch
        {
            "BCP" => "Be Ce Pe",
            "BBVA" => "Be Be Ve A",
            "BBVA Empresas" => "Be Be Ve A Empresas",
            _ => label
        };
    }

    public static string FormatSpeechAmount(long amountCents)
    {
        long safe = Math.Max(0L, amountCents);
        long soles = safe / 100L;
        int cents = (int)(safe % 100L);

        if (soles == 0L)
        {
            return cents == 1 ? "1 céntimo" : $"{cents} céntimos";
        }

        string solUnit = soles == 1L ? "sol" : "soles";
        if (cents == 0)
            return $"{soles} {solUnit}";

        string centUnit = cents == 1 ? "céntimo" : "céntimos";
        return $"{soles} {solUnit} con {cents} {centUnit}";
    }

    public static string FormatSenderForSpeech(string? rawSender)
    {
        if (string.IsNullOrWhiteSpace(rawSender))
            return "Cliente";

        var sb = new StringBuilder(rawSender.Length);
        foreach (Rune rune in rawSender.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            if (Rune.IsLetterOrDigit(rune) || Rune.IsWhiteSpace(rune) ||
                cat == UnicodeCategory.NonSpacingMark ||
                (rune.IsBmp && (rune.Value == '.' || rune.Value == '\'' || rune.Value == '-')))
            {
                sb.Append(rune);
            }
            else if (cat == UnicodeCategory.OtherSymbol)
            {
                sb.Append(' ');
            }
        }

        string cleaned = MultiSpaceRegex().Replace(sb.ToString(), " ").Trim(' ', '.', '-');
        if (string.IsNullOrWhiteSpace(cleaned))
            return "Cliente";

        cleaned = DottedAbbrRegex().Replace(cleaned, m =>
            DottedAbbreviations.TryGetValue(m.Groups[1].Value, out string? rep) ? rep : m.Value);

        List<string> words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var result = new List<string>(words.Count);
        for (int i = 0; i < words.Count; i++)
        {
            if (i + 1 < words.Count)
            {
                string pairKey = RemoveDiacritics($"{words[i]} {words[i + 1]}");
                if (PhraseReplacements.TryGetValue(pairKey, out string? pairRep))
                {
                    result.Add(pairRep);
                    i++;
                    continue;
                }
            }

            result.Add(NormalizeWord(words[i]));
        }

        return result.Count == 0 ? "Cliente" : string.Join(' ', result);
    }

    public static (string PlainText, string SapiXml) BuildAnnouncement(
        string walletId,
        long amountCents,
        string senderName,
        string securityCode,
        string voiceStyle = "Balanced",
        bool announceCode = true)
    {
        string walletPlain = MapWalletDisplayLabel(walletId);
        string walletSpeech = MapWalletForSpeech(walletId);
        string amountText = FormatSpeechAmount(amountCents);
        string senderSpeech = FormatSenderForSpeech(senderName);

        string cleanDigits = new string((securityCode ?? string.Empty).Where(char.IsDigit).ToArray());
        string codeText = announceCode && !string.IsNullOrWhiteSpace(cleanDigits)
            ? $", código {string.Join(' ', cleanDigits.ToCharArray())}"
            : string.Empty;

        string style = (voiceStyle ?? "Balanced").Trim();
        string plainText;
        string xmlText;

        if (style.Equals("Short", StringComparison.OrdinalIgnoreCase))
        {
            plainText = $"{walletPlain}, {amountText}, de {senderSpeech}{codeText}.";
            xmlText = $"{EscapeXml(walletSpeech)}. <silence msec=\"120\"/> {EscapeXml(amountText)}, de {EscapeXml(senderSpeech)}{EscapeXml(codeText)}.";
        }
        else if (style.Equals("Detailed", StringComparison.OrdinalIgnoreCase))
        {
            plainText = $"Pago recibido por {walletPlain}. {amountText}, de {senderSpeech}{codeText}.";
            xmlText = $"Pago recibido por {EscapeXml(walletSpeech)}. <silence msec=\"150\"/> {EscapeXml(amountText)}, <silence msec=\"110\"/> de {EscapeXml(senderSpeech)}{EscapeXml(codeText)}.";
        }
        else
        {
            plainText = $"Pago por {walletPlain}. {amountText}, de {senderSpeech}{codeText}.";
            xmlText = $"Pago por {EscapeXml(walletSpeech)}. <silence msec=\"150\"/> {EscapeXml(amountText)}, <silence msec=\"110\"/> de {EscapeXml(senderSpeech)}{EscapeXml(codeText)}.";
        }

        return (plainText, xmlText);
    }

    private static string NormalizeWord(string token)
    {
        string clean = token.Trim('.');
        if (clean.Length == 0) return token;

        string key = RemoveDiacritics(clean);
        if (ExactWordPhonetics.TryGetValue(key, out string? hit))
            return hit;

        string current = clean;
        // jha/jhe/jhi/jho/jhu -> ya/ye/yi/yo/yu (sin afectar Javier/Julio)
        current = JhVowelRegex().Replace(current, m =>
            (char.IsUpper(m.Value[0]) ? "Y" : "y") + m.Groups[1].Value.ToLowerInvariant());

        current = FinalThTtRegex().Replace(current, m => m.Groups[1].Value + "t");
        return current;
    }

    private static string RemoveDiacritics(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().ToLowerInvariant();
    }

    private static string EscapeXml(string s) => SecurityElement.Escape(s) ?? s;

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\b([A-Za-z]{2,4})\.")]
    private static partial Regex DottedAbbrRegex();

    [GeneratedRegex(@"(?i)\bjh([aeiouáéíóú])")]
    private static partial Regex JhVowelRegex();

    [GeneratedRegex(@"(?i)([aeiou])(?:th|tt)\b")]
    private static partial Regex FinalThTtRegex();
}
