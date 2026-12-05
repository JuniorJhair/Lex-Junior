using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32;

namespace LexPOS.Core.Services.LexAlerts;

public sealed record PcVoiceOption(
    string TokenId,
    string DisplayName,
    string CultureHint,
    string Gender,
    bool IsSpanish,
    bool IsOneCore);

public sealed record PcVoiceSettings(
    string VoiceTokenOrAuto = "auto",
    int Rate = 0,
    int Volume = 100,
    bool ChimeEnabled = true,
    string VoiceStyle = "Balanced",
    bool AnnounceSecurityCode = true);

public static class LexPosVoiceEngine
{
    private const int SampleRate = 22_050;
    private const short BitsPerSample = 16;
    private const short Channels = 1;
    private const int SpMemoryFormat22k16Mono = 22;
    private const int SvsfDefault = 0;
    private const int SvsfIsXml = 8;

    private sealed record QueuedSpeech(string PlainText, string SapiXml, PcVoiceSettings Settings);

    private static readonly Channel<QueuedSpeech> Queue = Channel.CreateBounded<QueuedSpeech>(
        new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });

    private static readonly byte[] ChimeWithPreRollPcm = SynthesizeChimeWithPreRollPcm();
    private static readonly object InitLock = new();
    private static bool _workerStarted;
    private static volatile string _lastVoiceStatus = "Listo (esperando primera locución)";

    public static string LastVoiceStatus => _lastVoiceStatus;

    public static IReadOnlyList<PcVoiceOption> GetInstalledVoices()
    {
        var results = new List<PcVoiceOption>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanRoot(string regRootPath, bool isOneCore)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var tokensKey = baseKey.OpenSubKey(regRootPath);
                if (tokensKey == null) return;

                foreach (string childName in tokensKey.GetSubKeyNames())
                {
                    try
                    {
                        using var tokenKey = tokensKey.OpenSubKey(childName);
                        using var attrs = tokenKey?.OpenSubKey("Attributes");
                        string? name = attrs?.GetValue("Name") as string;
                        string? lang = (attrs?.GetValue("Language") as string)?.Trim();
                        string? gender = (attrs?.GetValue("Gender") as string)?.Trim();
                        if (string.IsNullOrWhiteSpace(name))
                            name = tokenKey?.GetValue(null) as string ?? childName;

                        string cleanName = name.Replace(" Desktop", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                        string tokenId = $@"HKEY_LOCAL_MACHINE\{regRootPath}\{childName}";
                        bool isSpanish = IsSpanishLcid(lang);

                        if (seenNames.Add(cleanName + "|" + (lang ?? "")))
                        {
                            results.Add(new PcVoiceOption(
                                TokenId: tokenId,
                                DisplayName: $"{cleanName} ({DescribeLcid(lang)})",
                                CultureHint: DescribeLcid(lang),
                                Gender: string.IsNullOrWhiteSpace(gender) ? "Neutral" : gender,
                                IsSpanish: isSpanish,
                                IsOneCore: isOneCore));
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // Prioridad a voces OneCore (Laura, Helena, Pablo, Sabina, etc.) sobre SAPI clásico heredado (Zira)
        ScanRoot(@"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens", isOneCore: true);
        ScanRoot(@"SOFTWARE\Microsoft\Speech\Voices\Tokens", isOneCore: false);

        return results
            .OrderByDescending(v => v.IsSpanish)
            .ThenByDescending(v => v.IsOneCore)
            .ThenByDescending(v => v.DisplayName.Contains("Laura", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(v => v.DisplayName.Contains("Helena", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(v => v.DisplayName.Contains("Sabina", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(v => v.DisplayName.Contains("Dalia", StringComparison.OrdinalIgnoreCase))
            .ThenBy(v => v.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static PcVoiceOption? ResolvePreferredSpanishVoice(string? requestedTokenOrAuto)
    {
        IReadOnlyList<PcVoiceOption> all = GetInstalledVoices();
        if (!string.IsNullOrWhiteSpace(requestedTokenOrAuto) &&
            !requestedTokenOrAuto.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var exact = all.FirstOrDefault(v =>
                string.Equals(v.TokenId, requestedTokenOrAuto, StringComparison.OrdinalIgnoreCase) ||
                v.DisplayName.Contains(requestedTokenOrAuto, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
        }

        return all.FirstOrDefault(v => v.IsSpanish && v.IsOneCore)
            ?? all.FirstOrDefault(v => v.IsSpanish)
            ?? all.FirstOrDefault();
    }

    public static void EnqueueAnnouncement(string plainText, string sapiXml, PcVoiceSettings? settings = null)
    {
        if (string.IsNullOrWhiteSpace(plainText)) return;
        EnsureWorkerStarted();
        Queue.Writer.TryWrite(new QueuedSpeech(plainText, sapiXml, settings ?? new PcVoiceSettings()));
    }

    public static byte[] BuildPlayableWavWithOptionalChime(byte[] speechPcmBytes, bool includeChime, int volumePercent)
    {
        int clampedVol = Math.Clamp(volumePercent, 10, 100);
        byte[] speechAdjusted = clampedVol == 100
            ? speechPcmBytes
            : ScalePcm16(speechPcmBytes, clampedVol / 100.0);

        byte[] chimePart = includeChime
            ? (clampedVol == 100 ? ChimeWithPreRollPcm : ScalePcm16(ChimeWithPreRollPcm, Math.Min(1.0, clampedVol / 100.0)))
            : Array.Empty<byte>();

        // Ensure even byte alignment for 16-bit PCM
        int chimeLen = chimePart.Length - (chimePart.Length % 2);
        int speechLen = speechAdjusted.Length - (speechAdjusted.Length % 2);
        int totalPcmBytes = chimeLen + speechLen;

        byte[] wav = new byte[44 + totalPcmBytes];
        WriteWavHeader(wav, totalPcmBytes, SampleRate, Channels, BitsPerSample);
        if (chimeLen > 0)
            Buffer.BlockCopy(chimePart, 0, wav, 44, chimeLen);
        if (speechLen > 0)
            Buffer.BlockCopy(speechAdjusted, 0, wav, 44 + chimeLen, speechLen);
        return wav;
    }

    private static void EnsureWorkerStarted()
    {
        if (_workerStarted) return;
        lock (InitLock)
        {
            if (_workerStarted) return;
            _workerStarted = true;
            var staThread = new Thread(RunVoiceWorkerLoop)
            {
                IsBackground = true,
                Name = "LexPOS-Voice-STA"
            };
            if (OperatingSystem.IsWindows())
                staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
        }
    }

    private static void RunVoiceWorkerLoop()
    {
        Type? sapiVoiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
        Type? sapiTokenType = Type.GetTypeFromProgID("SAPI.SpObjectToken");
        Type? sapiStreamType = Type.GetTypeFromProgID("SAPI.SpMemoryStream");

        object? reusableVoice = sapiVoiceType != null ? TryCreateCom(sapiVoiceType) : null;

        while (true)
        {
            QueuedSpeech item;
            try
            {
                item = Queue.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
                break;
            }

            try
            {
                if (sapiVoiceType == null)
                {
                    _lastVoiceStatus = "Motor SAPI no disponible";
                    continue;
                }

                reusableVoice ??= TryCreateCom(sapiVoiceType);
                if (reusableVoice == null)
                {
                    _lastVoiceStatus = "No se pudo iniciar SAPI.SpVoice";
                    continue;
                }

                PcVoiceOption? chosen = ResolvePreferredSpanishVoice(item.Settings.VoiceTokenOrAuto);
                if (chosen != null && sapiTokenType != null)
                {
                    object? tok = TryCreateCom(sapiTokenType);
                    if (tok != null)
                    {
                        try
                        {
                            sapiTokenType.InvokeMember("SetId", BindingFlags.InvokeMethod, null, tok, new object[] { chosen.TokenId });
                            sapiVoiceType.InvokeMember("Voice", BindingFlags.SetProperty, null, reusableVoice, new object[] { tok });
                        }
                        catch { }
                    }
                }

                int sapiRate = Math.Clamp(item.Settings.Rate, -5, 5);
                int sapiVol = Math.Clamp(item.Settings.Volume, 10, 100);
                try { sapiVoiceType.InvokeMember("Rate", BindingFlags.SetProperty, null, reusableVoice, new object[] { sapiRate }); } catch { }
                try { sapiVoiceType.InvokeMember("Volume", BindingFlags.SetProperty, null, reusableVoice, new object[] { sapiVol }); } catch { }

                byte[]? synthesizedPcm = null;
                if (sapiStreamType != null)
                {
                    synthesizedPcm = TrySynthesizeToPcm(
                        sapiVoiceType,
                        reusableVoice,
                        sapiStreamType,
                        item.SapiXml,
                        item.PlainText);
                }

                if (synthesizedPcm != null && synthesizedPcm.Length > 32)
                {
                    byte[] wavBuffer = BuildPlayableWavWithOptionalChime(
                        synthesizedPcm,
                        includeChime: item.Settings.ChimeEnabled,
                        volumePercent: 100); // Volumen ya escalado por SAPI

                    bool ok = PlayWavMemorySync(wavBuffer);
                    _lastVoiceStatus = ok
                        ? $"Voz activa: {chosen?.DisplayName ?? "Predeterminada"}"
                        : "Audio WAV bloqueado; intentando SAPI directo";

                    if (!ok)
                        TrySpeakDirectSapiSync(sapiVoiceType, reusableVoice, item.PlainText);
                }
                else
                {
                    // Fallback directo síncrono si no se pudo abrir SpMemoryStream
                    if (item.Settings.ChimeEnabled)
                    {
                        byte[] chimeOnly = BuildPlayableWavWithOptionalChime(Array.Empty<byte>(), includeChime: true, volumePercent: sapiVol);
                        PlayWavMemorySync(chimeOnly);
                    }
                    TrySpeakDirectSapiSync(sapiVoiceType, reusableVoice, item.PlainText);
                    _lastVoiceStatus = $"Voz directa SAPI: {chosen?.DisplayName ?? "Sistema"}";
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LexPOS Voice] Error: {ex.Message}");
                _lastVoiceStatus = $"Error de audio: {ex.Message}";
                reusableVoice = null;
            }
        }
    }

    private static byte[]? TrySynthesizeToPcm(
        Type sapiVoiceType,
        object voice,
        Type sapiStreamType,
        string sapiXml,
        string plainText)
    {
        try
        {
            object? memStream = TryCreateCom(sapiStreamType);
            if (memStream == null) return null;

            object? format = sapiStreamType.InvokeMember("Format", BindingFlags.GetProperty, null, memStream, null);
            if (format != null)
            {
                try { format.GetType().InvokeMember("Type", BindingFlags.SetProperty, null, format, new object[] { SpMemoryFormat22k16Mono }); } catch { }
            }

            sapiVoiceType.InvokeMember("AudioOutputStream", BindingFlags.SetProperty, null, voice, new object?[] { memStream });
            try
            {
                try
                {
                    sapiVoiceType.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { sapiXml, SvsfIsXml });
                }
                catch
                {
                    sapiVoiceType.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { plainText, SvsfDefault });
                }

                object? raw = sapiStreamType.InvokeMember("GetData", BindingFlags.InvokeMethod, null, memStream, null);
                return raw as byte[];
            }
            finally
            {
                try { sapiVoiceType.InvokeMember("AudioOutputStream", BindingFlags.SetProperty, null, voice, new object?[] { null }); } catch { }
            }
        }
        catch
        {
            return null;
        }
    }

    private static void TrySpeakDirectSapiSync(Type sapiVoiceType, object voice, string plainText)
    {
        try
        {
            sapiVoiceType.InvokeMember("AudioOutputStream", BindingFlags.SetProperty, null, voice, new object?[] { null });
        }
        catch { }

        sapiVoiceType.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { plainText, SvsfDefault });
    }

    private static object? TryCreateCom(Type t)
    {
        try { return Activator.CreateInstance(t); }
        catch { return null; }
    }

    private static byte[] SynthesizeChimeWithPreRollPcm()
    {
        // 280 ms chime suave (dos tonos armónicos Mi5 -> Si5) + 180 ms de silencio pre-roll
        // Total ~460 ms para despertar Bluetooth / altavoces antes de la primera palabra.
        const double chimeSec = 0.28;
        const double preRollSilenceSec = 0.18;
        int chimeSamples = (int)(SampleRate * chimeSec);
        int silenceSamples = (int)(SampleRate * preRollSilenceSec);
        int totalSamples = chimeSamples + silenceSamples;
        byte[] pcm = new byte[totalSamples * 2];

        for (int i = 0; i < chimeSamples; i++)
        {
            double t = (double)i / SampleRate;
            double note1 = t < 0.13 ? Math.Sin(2.0 * Math.PI * 659.25 * t) * Math.Exp(-17.0 * t) : 0.0;
            double note2 = t >= 0.07 ? Math.Sin(2.0 * Math.PI * 987.77 * (t - 0.07)) * Math.Exp(-11.0 * (t - 0.07)) : 0.0;
            int val = (int)Math.Round((note1 * 0.42 + note2 * 0.54) * 16_000.0);
            val = Math.Clamp(val, short.MinValue, short.MaxValue);
            pcm[i * 2] = (byte)(val & 0xFF);
            pcm[i * 2 + 1] = (byte)((val >> 8) & 0xFF);
        }

        return pcm;
    }

    private static byte[] ScalePcm16(byte[] pcm, double gain)
    {
        byte[] outBuf = new byte[pcm.Length];
        for (int i = 0; i + 1 < pcm.Length; i += 2)
        {
            short sample = (short)(pcm[i] | (pcm[i + 1] << 8));
            int scaled = (int)Math.Round(sample * gain);
            scaled = Math.Clamp(scaled, short.MinValue, short.MaxValue);
            outBuf[i] = (byte)(scaled & 0xFF);
            outBuf[i + 1] = (byte)((scaled >> 8) & 0xFF);
        }
        return outBuf;
    }

    private static void WriteWavHeader(byte[] target, int pcmByteCount, int sampleRate, short channels, short bitsPerSample)
    {
        int byteRate = sampleRate * channels * (bitsPerSample / 8);
        short blockAlign = (short)(channels * (bitsPerSample / 8));

        Encoding.ASCII.GetBytes("RIFF", 0, 4, target, 0);
        BitConverter.GetBytes(36 + pcmByteCount).CopyTo(target, 4);
        Encoding.ASCII.GetBytes("WAVE", 0, 4, target, 8);
        Encoding.ASCII.GetBytes("fmt ", 0, 4, target, 12);
        BitConverter.GetBytes(16).CopyTo(target, 16);
        BitConverter.GetBytes((short)1).CopyTo(target, 20); // PCM
        BitConverter.GetBytes(channels).CopyTo(target, 22);
        BitConverter.GetBytes(sampleRate).CopyTo(target, 24);
        BitConverter.GetBytes(byteRate).CopyTo(target, 28);
        BitConverter.GetBytes(blockAlign).CopyTo(target, 32);
        BitConverter.GetBytes(bitsPerSample).CopyTo(target, 34);
        Encoding.ASCII.GetBytes("data", 0, 4, target, 36);
        BitConverter.GetBytes(pcmByteCount).CopyTo(target, 40);
    }

    private static bool IsSpanishLcid(string? langHex)
    {
        if (string.IsNullOrWhiteSpace(langHex)) return false;
        string clean = langHex.Split(';', ',')[0].Trim();
        return clean.EndsWith("0A", StringComparison.OrdinalIgnoreCase);
    }

    private static string DescribeLcid(string? langHex)
    {
        if (string.IsNullOrWhiteSpace(langHex)) return "Sistema";
        string upper = langHex.Split(';', ',')[0].Trim().ToUpperInvariant().TrimStart('0');
        return upper switch
        {
            "C0A" => "Español · España",
            "80A" => "Español · México",
            "280A" => "Español · Perú",
            "2C0A" => "Español · Argentina",
            "240A" => "Español · Colombia",
            "340A" => "Español · Chile",
            "540A" => "Español · EE. UU.",
            "409" => "Inglés · EE. UU.",
            "403" => "Catalán",
            _ => IsSpanishLcid(langHex) ? "Español" : $"Lang {upper}"
        };
    }

    private static bool PlayWavMemorySync(byte[] wavData)
    {
        try
        {
            // SND_MEMORY = 0x0004 | SND_SYNC = 0x0000 | SND_NODEFAULT = 0x0002
            const uint flags = 0x0004u | 0x0000u | 0x0002u;
            var handle = GCHandle.Alloc(wavData, GCHandleType.Pinned);
            try
            {
                return PlaySoundMemory(handle.AddrOfPinnedObject(), IntPtr.Zero, flags);
            }
            finally
            {
                handle.Free();
            }
        }
        catch
        {
            return false;
        }
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySoundMemory(IntPtr pszSound, IntPtr hmod, uint fdwSound);
}
