using System.Text;
using LexPOS.Core.Services.LexAlerts;
using Xunit;

namespace LexPOS.Tests;

public sealed class LexPosSpeechFormatterTests
{
    [Fact]
    public void MapWalletDisplayLabel_CoversAllElevenAndroidProviders()
    {
        Assert.Equal("Yape", LexPosSpeechFormatter.MapWalletDisplayLabel("yape"));
        Assert.Equal("Plin Interbank", LexPosSpeechFormatter.MapWalletDisplayLabel("plin_interbank"));
        Assert.Equal("BBVA", LexPosSpeechFormatter.MapWalletDisplayLabel("plin_bbva"));
        Assert.Equal("BBVA Empresas", LexPosSpeechFormatter.MapWalletDisplayLabel("bbva_empresas"));
        Assert.Equal("Plin Scotiabank", LexPosSpeechFormatter.MapWalletDisplayLabel("plin_scotiabank"));
        Assert.Equal("BCP", LexPosSpeechFormatter.MapWalletDisplayLabel("bcp_movil"));
        Assert.Equal("Sip", LexPosSpeechFormatter.MapWalletDisplayLabel("agora"));
        Assert.Equal("Lemon Cash", LexPosSpeechFormatter.MapWalletDisplayLabel("lemon_cash"));
        Assert.Equal("Izipay", LexPosSpeechFormatter.MapWalletDisplayLabel("izipay"));
        Assert.Equal("Efectivo", LexPosSpeechFormatter.MapWalletDisplayLabel("manual_cash"));
        Assert.Equal("Yape de prueba", LexPosSpeechFormatter.MapWalletDisplayLabel("test_sim"));
    }

    [Fact]
    public void FormatSpeechAmount_ProducesNaturalSpanishSolesAndCentimos()
    {
        Assert.Equal("1 sol", LexPosSpeechFormatter.FormatSpeechAmount(100));
        Assert.Equal("15 soles", LexPosSpeechFormatter.FormatSpeechAmount(1500));
        Assert.Equal("15 soles con 50 céntimos", LexPosSpeechFormatter.FormatSpeechAmount(1550));
        Assert.Equal("50 céntimos", LexPosSpeechFormatter.FormatSpeechAmount(50));
        Assert.Equal("1 céntimo", LexPosSpeechFormatter.FormatSpeechAmount(1));
    }

    [Fact]
    public void FormatSenderForSpeech_NormalizesPeruvianNamesAndAbbreviations()
    {
        Assert.Equal("Yunior Yair", LexPosSpeechFormatter.FormatSenderForSpeech("Junior Jhair"));
        Assert.Equal("Yan Carlos Pacherrez", LexPosSpeechFormatter.FormatSenderForSpeech("Jean Carlos Pacherrez"));
        Assert.Equal("Ingeniero Yon", LexPosSpeechFormatter.FormatSenderForSpeech("Ing. Jhon"));
        Assert.Equal("Cliente", LexPosSpeechFormatter.FormatSenderForSpeech("🎉***"));
    }

    [Fact]
    public void BuildAnnouncement_FormatsStylesPauseAndSecurityCode()
    {
        var (plain, xml) = LexPosSpeechFormatter.BuildAnnouncement("yape", 1550, "Junior Jhair", "482", "Balanced", announceCode: true);
        Assert.Equal("Pago por Yape. 15 soles con 50 céntimos, de Yunior Yair, código 4 8 2.", plain);
        Assert.Contains("<silence msec=\"150\"/>", xml);

        var (shortPlain, _) = LexPosSpeechFormatter.BuildAnnouncement("bcp_movil", 2000, "Ana", "111", "Short", announceCode: false);
        Assert.Equal("BCP, 20 soles, de Ana.", shortPlain);

        var (_, bcpXml) = LexPosSpeechFormatter.BuildAnnouncement("bcp_movil", 2000, "Ana", "", "Balanced", announceCode: true);
        Assert.Contains("Be Ce Pe", bcpXml);
    }

    [Fact]
    public void BuildPlayableWavWithOptionalChime_ProducesValidRiffPcm22kMono()
    {
        byte[] dummySpeech = new byte[400];
        byte[] withChime = LexPosVoiceEngine.BuildPlayableWavWithOptionalChime(dummySpeech, includeChime: true, volumePercent: 100);
        byte[] noChime = LexPosVoiceEngine.BuildPlayableWavWithOptionalChime(dummySpeech, includeChime: false, volumePercent: 100);

        Assert.Equal("RIFF", Encoding.ASCII.GetString(withChime, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(withChime, 8, 4));
        Assert.Equal((short)1, BitConverter.ToInt16(withChime, 22));
        Assert.Equal(22050, BitConverter.ToInt32(withChime, 24));
        Assert.Equal((short)16, BitConverter.ToInt16(withChime, 34));
        Assert.True(withChime.Length > noChime.Length + 10000);
        Assert.Equal(44 + dummySpeech.Length, noChime.Length);
    }

    [Fact]
    public void VoiceCatalog_FindsInstalledSpanishVoicesOnWindows()
    {
        var voices = LexPosVoiceEngine.GetInstalledVoices();
        Assert.NotEmpty(voices);
        Assert.Contains(voices, v => v.IsSpanish);
    }
}
