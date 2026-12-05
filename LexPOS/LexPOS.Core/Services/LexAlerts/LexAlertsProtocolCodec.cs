using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace LexPOS.Core.Services.LexAlerts;

public static class LexAlertsWireCodec
{
    public static string EncodeMap(IEnumerable<KeyValuePair<string, string>> fields)
        => string.Join('\u001F', fields.Select(kv => $"{Escape(kv.Key)}={Escape(kv.Value)}"));

    public static Dictionary<string, string> DecodeMap(string line)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(line)) return result;

        foreach (string entry in line.Split('\u001F'))
        {
            int idx = entry.IndexOf('=');
            if (idx > 0)
            {
                string k = Unescape(entry[..idx]);
                string v = Unescape(entry[(idx + 1)..]);
                result[k] = v;
            }
        }
        return result;
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            switch (ch)
            {
                case '\\': sb.Append(@"\\"); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '=': sb.Append(@"\e"); break;
                case '\u001F': sb.Append(@"\u"); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }

    private static string Unescape(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '\\' && i + 1 < s.Length)
            {
                switch (s[i + 1])
                {
                    case '\\': sb.Append('\\'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'e': sb.Append('='); break;
                    case 'u': sb.Append('\u001F'); break;
                    default: sb.Append(s[i + 1]); break;
                }
                i++;
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }
}

public sealed class LexAlertsReplayGuard
{
    private readonly long _windowMs;
    private readonly int _maxEntries;
    private readonly Dictionary<string, long> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private readonly object _gate = new();

    public LexAlertsReplayGuard(long windowMs = 120_000L, int maxEntries = 1024)
    {
        _windowMs = windowMs;
        _maxEntries = maxEntries;
    }

    public bool Accept(string nonce, long tsMs, long? nowMsOverride = null)
    {
        long nowMs = nowMsOverride ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (string.IsNullOrWhiteSpace(nonce) || Math.Abs(nowMs - tsMs) > _windowMs)
            return false;

        lock (_gate)
        {
            var expired = _seen.Where(kv => nowMs - kv.Value > _windowMs).Select(kv => kv.Key).ToList();
            foreach (string k in expired) _seen.Remove(k);

            if (_seen.ContainsKey(nonce))
                return false;

            _seen[nonce] = nowMs;
            _order.Enqueue(nonce);
            while (_seen.Count > _maxEntries && _order.Count > 0)
            {
                string old = _order.Dequeue();
                _seen.Remove(old);
            }
            return true;
        }
    }
}

public sealed record ParsedPairingQrUri(string HostIp, int Port, string Pin6, string RoleId, string PrincipalAlias);

public static class LexAlertsProtocolCodec
{
    public const int DefaultTcpPort = 48720;
    public const int DefaultDiscoveryUdpPort = 48721;

    public const string TypePairReq = "PAIR_REQ";
    public const string TypePairOk = "PAIR_OK";
    public const string TypePairErr = "PAIR_ERR";
    public const string TypeAuthReq = "AUTH_REQ";
    public const string TypeAuthOk = "AUTH_OK";
    public const string TypeAuthErr = "AUTH_ERR";
    public const string TypePayment = "PAYMENT";
    public const string TypeSyncSince = "SYNC_SINCE";
    public const string TypeBarcode = "BARCODE";
    public const string TypePing = "PING";
    public const string TypePong = "PONG";

    public static ParsedPairingQrUri? ParsePairingUri(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        if (!trimmed.StartsWith("lexalerts://pair", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("lexcaja://pair", StringComparison.OrdinalIgnoreCase))
            return null;

        int qIdx = trimmed.IndexOf('?');
        if (qIdx < 0) return null;
        string query = trimmed[(qIdx + 1)..];
        var p = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            p[WebUtility.UrlDecode(part[..eq])] = WebUtility.UrlDecode(part[(eq + 1)..]);
        }

        string ip = p.TryGetValue("ip", out var ipVal) ? ipVal.Trim() : "";
        int port = p.TryGetValue("port", out var portVal) && int.TryParse(portVal, out var pv) ? pv : 0;
        string pin = p.TryGetValue("pin", out var pinVal) ? pinVal.Trim() : "";
        string role = p.TryGetValue("role", out var roleVal) ? roleVal.Trim() : "";
        string alias = p.TryGetValue("alias", out var alVal) && !string.IsNullOrWhiteSpace(alVal) ? alVal.Trim() : "Principal";

        if (string.IsNullOrEmpty(ip) || port < 1024 || port > 65535 || pin.Length != 6 || !pin.All(char.IsDigit))
            return null;

        return new ParsedPairingQrUri(ip, port, pin, role, alias);
    }

    public static byte[] DeriveKey256(string purpose, string secretOrPin, string saltOrNonce)
        => SHA256.HashData(Encoding.UTF8.GetBytes($"{purpose}|{secretOrPin}|{saltOrNonce}"));

    public static string GenerateNonceHex(int byteCount = 8)
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(Math.Clamp(byteCount, 8, 32))).ToLowerInvariant();

    public static string EncryptAesGcm(byte[] key32, string plaintext, string aad = "")
    {
        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] cipherPlusTag = new byte[plainBytes.Length + 16];
        Span<byte> cipherSpan = cipherPlusTag.AsSpan(0, plainBytes.Length);
        Span<byte> tagSpan = cipherPlusTag.AsSpan(plainBytes.Length, 16);

        using var aes = new AesGcm(key32, 16);
        byte[]? aadBytes = string.IsNullOrEmpty(aad) ? null : Encoding.UTF8.GetBytes(aad);
        aes.Encrypt(iv, plainBytes, cipherSpan, tagSpan, aadBytes);

        return $"{ToBase64Url(iv)}.{ToBase64Url(cipherPlusTag)}";
    }

    public static string? DecryptAesGcm(byte[] key32, string sealedText, string aad = "")
    {
        int dot = sealedText.IndexOf('.');
        if (dot <= 0 || dot >= sealedText.Length - 1) return null;
        try
        {
            byte[] iv = FromBase64Url(sealedText[..dot]);
            byte[] cipherPlusTag = FromBase64Url(sealedText[(dot + 1)..]);
            if (iv.Length != 12 || cipherPlusTag.Length < 16) return null;

            int cipherLen = cipherPlusTag.Length - 16;
            byte[] plain = new byte[cipherLen];
            using var aes = new AesGcm(key32, 16);
            byte[]? aadBytes = string.IsNullOrEmpty(aad) ? null : Encoding.UTF8.GetBytes(aad);
            aes.Decrypt(iv, cipherPlusTag.AsSpan(0, cipherLen), cipherPlusTag.AsSpan(cipherLen, 16), plain, aadBytes);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return null;
        }
    }

    public static string SignMessage(string secretHex, string canonicalPayload)
    {
        byte[] key = Convert.FromHexString(secretHex);
        using var hmac = new HMACSHA256(key);
        byte[] mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(canonicalPayload));
        return ToBase64Url(mac);
    }

    public static bool VerifyMessage(string secretHex, string canonicalPayload, string signature)
    {
        try
        {
            string expected = SignMessage(secretHex, canonicalPayload);
            byte[] a = Encoding.UTF8.GetBytes(expected);
            byte[] b = Encoding.UTF8.GetBytes(signature);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch
        {
            return false;
        }
    }

    public static string BuildSignedFrame(
        string type,
        string secretHex,
        IReadOnlyDictionary<string, string> body,
        long? tsOverrideMs = null)
    {
        string ts = (tsOverrideMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).ToString();
        string nonce = GenerateNonceHex(8);
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = type,
            ["ts"] = ts,
            ["nonce"] = nonce
        };
        foreach (var kv in body) map[kv.Key] = kv.Value;

        string canonical = string.Join('&', map.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        map["sig"] = SignMessage(secretHex, canonical);
        return LexAlertsWireCodec.EncodeMap(map);
    }

    public static bool VerifySignedFrame(
        IReadOnlyDictionary<string, string> fields,
        string secretHex,
        LexAlertsReplayGuard? replayGuard = null,
        long? nowMsOverride = null)
    {
        if (!fields.TryGetValue("sig", out var sig) || string.IsNullOrEmpty(sig))
            return false;

        string canonical = string.Join('&',
            fields.Where(kv => kv.Key != "sig")
                  .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                  .Select(kv => $"{kv.Key}={kv.Value}"));

        if (!VerifyMessage(secretHex, canonical, sig))
            return false;

        if (replayGuard != null)
        {
            if (!fields.TryGetValue("ts", out var tsRaw) || !long.TryParse(tsRaw, out long ts))
                return false;
            if (!fields.TryGetValue("nonce", out var nonce) || !replayGuard.Accept(nonce, ts, nowMsOverride))
                return false;
        }
        return true;
    }

    public static string BuildSealedSessionFrame(
        string type,
        string secretHex,
        IReadOnlyDictionary<string, string> body,
        long? tsOverrideMs = null)
    {
        byte[] encKey = DeriveKey256("lexalerts-lan-enc", secretHex, "v2");
        string encodedBody = LexAlertsWireCodec.EncodeMap(body);
        string cipher = EncryptAesGcm(encKey, encodedBody, aad: type);
        return BuildSignedFrame(type, secretHex, new Dictionary<string, string> { ["enc"] = cipher }, tsOverrideMs);
    }

    public static Dictionary<string, string>? UnwrapSealedSessionFrame(
        IReadOnlyDictionary<string, string> fields,
        string secretHex,
        LexAlertsReplayGuard? replayGuard,
        long? nowMsOverride = null)
    {
        if (!VerifySignedFrame(fields, secretHex, replayGuard, nowMsOverride))
            return null;
        if (!fields.TryGetValue("type", out var type) || !fields.TryGetValue("enc", out var cipher))
            return null;

        byte[] encKey = DeriveKey256("lexalerts-lan-enc", secretHex, "v2");
        string? plain = DecryptAesGcm(encKey, cipher, aad: type);
        return plain == null ? null : LexAlertsWireCodec.DecodeMap(plain);
    }

    public static (string ClientNonce, string Frame) BuildEncryptedPairRequest(string pin6, string alias)
    {
        string clientNonce = GenerateNonceHex(16);
        byte[] pinKey = DeriveKey256("lexalerts-pair", pin6.Trim(), clientNonce);
        string cleanAlias = string.IsNullOrWhiteSpace(alias) ? "Lex POS PC" : alias.Trim();
        string inner = LexAlertsWireCodec.EncodeMap(new Dictionary<string, string>
        {
            ["alias"] = cleanAlias,
            ["proof"] = $"PAIR_V2|{clientNonce}"
        });
        string cipher = EncryptAesGcm(pinKey, inner, aad: TypePairReq);
        string frame = LexAlertsWireCodec.EncodeMap(new Dictionary<string, string>
        {
            ["type"] = TypePairReq,
            ["cnonce"] = clientNonce,
            ["enc"] = cipher
        });
        return (clientNonce, frame);
    }

    public static Dictionary<string, string>? UnwrapEncryptedPairOk(
        IReadOnlyDictionary<string, string> fields,
        string pin6,
        string clientNonce)
    {
        if (!fields.TryGetValue("type", out var t) || t != TypePairOk) return null;
        if (!fields.TryGetValue("enc", out var cipher)) return null;
        byte[] pinKey = DeriveKey256("lexalerts-pair", pin6.Trim(), clientNonce);
        string? plain = DecryptAesGcm(pinKey, cipher, aad: TypePairOk);
        return plain == null ? null : LexAlertsWireCodec.DecodeMap(plain);
    }

    private static string ToBase64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static byte[] FromBase64Url(string s)
    {
        string padded = s.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}
