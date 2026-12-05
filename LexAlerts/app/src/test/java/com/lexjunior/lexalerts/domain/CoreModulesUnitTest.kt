package com.lexjunior.lexalerts.domain

import com.lexjunior.lexalerts.domain.backup.BackupCodec
import com.lexjunior.lexalerts.domain.backup.BackupDecodeResult
import com.lexjunior.lexalerts.domain.export.DailyClosureExporter
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.DateFilterPreset
import com.lexjunior.lexalerts.domain.model.DateRangeSelection
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.HistoryRetention
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.ScheduleConfig
import com.lexjunior.lexalerts.domain.model.ThemeMode
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceBoostLevel
import com.lexjunior.lexalerts.domain.model.WalletProvider
import java.time.LocalDate
import java.time.ZoneId
import com.lexjunior.lexalerts.domain.parser.PaymentDeduplicator
import com.lexjunior.lexalerts.domain.parser.WalletNotificationParser
import com.lexjunior.lexalerts.domain.schedule.ScheduleEvaluator
import com.lexjunior.lexalerts.domain.security.LanPairingCrypto
import com.lexjunior.lexalerts.domain.security.PinCrypto
import com.lexjunior.lexalerts.domain.update.AppUpdateEvaluator
import com.lexjunior.lexalerts.domain.update.DisabledAppUpdateChecker
import com.lexjunior.lexalerts.domain.update.InstallChannel
import com.lexjunior.lexalerts.domain.update.RemoteUpdateManifest
import com.lexjunior.lexalerts.domain.update.RemoteUpdateManifestParser
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation
import com.lexjunior.lexalerts.network.LanSyncProtocol
import com.lexjunior.lexalerts.network.PairingQrPayload
import com.lexjunior.lexalerts.network.ReplayGuard
import com.lexjunior.lexalerts.network.WireCodec
import com.lexjunior.lexalerts.service.SetupReminderKind
import com.lexjunior.lexalerts.service.SetupReminderNotifier
import com.lexjunior.lexalerts.service.VoiceAnnouncementEngine
import kotlinx.coroutines.runBlocking
import java.io.BufferedReader
import java.io.StringReader
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.DayOfWeek
import java.time.LocalDateTime
import java.time.ZoneOffset

class CoreModulesUnitTest {

    @Test
    fun `deduplicator blocks duplicate fingerprint within window and allows after expiry`() {
        val dedup = PaymentDeduplicator(windowMs = 30_000L)
        assertTrue(dedup.shouldAccept("fp_1", 100_000L))
        assertFalse(dedup.shouldAccept("fp_1", 110_000L))
        assertTrue(dedup.shouldAccept("fp_2", 110_000L))
        assertTrue(dedup.shouldAccept("fp_1", 140_000L))
    }

    @Test
    fun `pin crypto uses random salt and verifies exact pin only`() {
        val d1 = PinCrypto.createDigest("2580")
        val d2 = PinCrypto.createDigest("2580")
        assertNotEquals(d1.saltBase64, d2.saltBase64)
        assertTrue(PinCrypto.verify("2580", d1.hashBase64, d1.saltBase64))
        assertFalse(PinCrypto.verify("2581", d1.hashBase64, d1.saltBase64))
        assertFalse(PinCrypto.isValidPinFormat("123"))
        assertTrue(PinCrypto.isValidPinFormat("123456"))
    }

    @Test
    fun `lan pairing QR round-trip and HMAC signed frames resist tampering`() {
        val payload = PairingQrPayload(
            hostIp = "192.168.1.44",
            port = 48720,
            pin6 = "482910",
            role = DeviceRole.MULTICAJA,
            principalAlias = "Chocodetalles"
        )
        val parsed = PairingQrPayload.parse(payload.toUriString())
        assertNotNull(parsed)
        assertEquals(payload, parsed)

        val secret = LanPairingCrypto.generateSharedSecretHex()
        val frameLine = LanSyncProtocol.buildSignedFrame(
            type = LanSyncProtocol.TYPE_PAYMENT,
            secretHex = secret,
            body = mapOf("amountCents" to "1500", "senderName" to "Ana")
        )
        val frameMap = WireCodec.decodeMap(frameLine).toMutableMap()
        assertTrue(LanSyncProtocol.verifySignedFrame(frameMap, secret))

        frameMap["amountCents"] = "999900"
        assertFalse(LanSyncProtocol.verifySignedFrame(frameMap, secret))
    }

    @Test
    fun `schedule evaluator handles daytime and overnight shifts accurately`() {
        val zone = ZoneOffset.UTC
        val nightCfg = ScheduleConfig(
            enabled = true,
            startHour = 20,
            startMinute = 0,
            endHour = 3,
            endMinute = 0,
            activeDays = setOf(DayOfWeek.FRIDAY)
        )
        val friday23h = LocalDateTime.of(2026, 12, 4, 23, 30).toInstant(zone).toEpochMilli()
        val saturday02h = LocalDateTime.of(2026, 12, 5, 2, 15).toInstant(zone).toEpochMilli()
        val saturday04h = LocalDateTime.of(2026, 12, 5, 4, 0).toInstant(zone).toEpochMilli()
        assertTrue(ScheduleEvaluator.isWithinSchedule(nightCfg, friday23h, zone))
        assertTrue(ScheduleEvaluator.isWithinSchedule(nightCfg, saturday02h, zone))
        assertFalse(ScheduleEvaluator.isWithinSchedule(nightCfg, saturday04h, zone))
    }

    @Test
    fun `daily closure CSV protects against formula injection and computes exact cents`() {
        val payments = listOf(
            PaymentRecord(
                wallet = WalletProvider.YAPE,
                amountCents = 684L,
                senderName = "=CMD|calc",
                sourcePackage = "com.bcp.innovacxion.yapeapp",
                deviceAlias = "Principal",
                receivedAtEpochMs = 1_700_000_000_000L,
                verifiedFromSystem = true,
                fingerprint = "fp_a"
            ),
            PaymentRecord(
                wallet = WalletProvider.LEMON_CASH,
                amountCents = 1316L,
                senderName = "@juan",
                sourcePackage = "com.applemoncash",
                deviceAlias = "Principal",
                receivedAtEpochMs = 1_700_000_010_000L,
                verifiedFromSystem = true,
                fingerprint = "fp_b"
            )
        )

        val summary = DailyClosureExporter.buildSummary("Chocodetalles", "03/12/2026", payments)
        assertEquals(2000L, summary.totalCents)
        assertEquals(2, summary.totalCount)

        val csv = DailyClosureExporter.toCsvUtf8Bom(payments, ZoneOffset.UTC)
        assertTrue(csv.startsWith("\uFEFF"))
        assertTrue(csv.contains("\"'=CMD|calc\""))
        assertTrue(csv.contains("\"'@juan\""))
    }

    @Test
    fun `male voice lookup avoids picking female default and defaults to LexJunior Claro theme`() {
        assertEquals(ThemeMode.LEX_LIGHT, AppSettings().themeMode)
        assertEquals(ThemeMode.LEX_LIGHT, ThemeMode.fromId("unknown"))

        val voices = listOf(
            VoiceAnnouncementEngine.VoiceDescriptor(
                name = "es-us-x-sfb-local",
                language = "es",
                country = "US",
                isOffline = true,
                features = setOf("female")
            ),
            VoiceAnnouncementEngine.VoiceDescriptor(
                name = "es-us-x-esd-local",
                language = "es",
                country = "US",
                isOffline = true,
                features = setOf("male")
            )
        )

        assertEquals(1, VoiceAnnouncementEngine.VoiceSelector.pickExplicitMaleVoiceIndex(voices, "es-us-x-sfb-local"))
        assertNull(VoiceAnnouncementEngine.VoiceSelector.pickExplicitMaleVoiceIndex(listOf(voices[0]), "es-us-x-sfb-local"))
        assertTrue(AppSettings(voiceMutedUntilEpochMs = 2_000L).isVoiceTemporarilyMuted(1_000L))
        assertFalse(AppSettings(voiceMutedUntilEpochMs = 1_000L).isVoiceTemporarilyMuted(2_000L))
    }

    @Test
    fun `update evaluator defaults to disabled and prioritizes Play Store over direct web when enabled`() = runBlocking {
        assertEquals(UpdateEvaluation.UpToDate, DisabledAppUpdateChecker().checkForUpdates())

        val manifestWithPlay = RemoteUpdateManifest(
            latestVersionCode = 5,
            latestVersionName = "1.5.0",
            minRequiredVersionCode = 4,
            forceUpdate = true,
            playStoreActive = true,
            playStoreUrl = "https://play.google.com/store/apps/details?id=com.lexjunior.lexalerts",
            directUrl = "https://lexjunior.pages.dev/lexalerts"
        )
        val forcedPlayForDirectBuild = AppUpdateEvaluator.evaluate(
            manifest = manifestWithPlay,
            currentVersionCode = 2,
            isPlayDistribution = false
        )
        assertTrue(forcedPlayForDirectBuild is UpdateEvaluation.ForcedUpdateRequired)
        assertEquals(InstallChannel.PLAY_STORE, (forcedPlayForDirectBuild as UpdateEvaluation.ForcedUpdateRequired).targetChannel)

        val preLaunchManifest = manifestWithPlay.copy(playStoreActive = false)
        val forcedDirectFallback = AppUpdateEvaluator.evaluate(
            manifest = preLaunchManifest,
            currentVersionCode = 2,
            isPlayDistribution = false
        )
        assertTrue(forcedDirectFallback is UpdateEvaluation.ForcedUpdateRequired)
        assertEquals(InstallChannel.DIRECT_WEB, (forcedDirectFallback as UpdateEvaluation.ForcedUpdateRequired).targetChannel)
        assertEquals("https://lexjunior.pages.dev/lexalerts", forcedDirectFallback.actionUrl)
    }

    @Test
    fun `encrypted LAN pairing, anti-replay sealed session, and bounded line reader work securely`() {
        val (clientNonce, pairReqLine) = LanSyncProtocol.buildEncryptedPairRequest("482910", "Caja 2")
        assertFalse(pairReqLine.contains("482910"))

        val pairFields = WireCodec.decodeMap(pairReqLine)
        assertNull(LanSyncProtocol.unwrapEncryptedPairRequest(pairFields, "000000"))
        val unwrappedPair = LanSyncProtocol.unwrapEncryptedPairRequest(pairFields, "482910")
        assertNotNull(unwrappedPair)
        assertEquals(clientNonce, unwrappedPair!!.first)
        assertEquals("Caja 2", unwrappedPair.second)

        val okLine = LanSyncProtocol.buildEncryptedPairOk(
            pin6 = "482910",
            clientNonce = clientNonce,
            payload = mapOf("deviceId" to "dev_123", "sharedSecret" to "abcdef123456")
        )
        assertFalse(okLine.contains("abcdef123456"))
        val okDecoded = LanSyncProtocol.unwrapEncryptedPairOk(WireCodec.decodeMap(okLine), "482910", clientNonce)
        assertEquals("abcdef123456", okDecoded?.get("sharedSecret"))

        val secret = LanPairingCrypto.generateSharedSecretHex()
        val replayGuard = ReplayGuard()
        val sealedLine = LanSyncProtocol.buildSealedSessionFrame(
            type = LanSyncProtocol.TYPE_PAYMENT,
            secretHex = secret,
            body = mapOf("amountCents" to "1550", "senderName" to "Junior Pac")
        )
        assertFalse(sealedLine.contains("Junior Pac"))

        val sealedMap = WireCodec.decodeMap(sealedLine)
        val unwrappedSession = LanSyncProtocol.unwrapSealedSessionFrame(sealedMap, secret, replayGuard)
        assertEquals("Junior Pac", unwrappedSession?.get("senderName"))
        // Exact replay of identical nonce must be rejected
        assertNull(LanSyncProtocol.unwrapSealedSessionFrame(sealedMap, secret, replayGuard))

        // Oversize line rejected safely
        val oversize = BufferedReader(StringReader("A".repeat(100) + "\n"))
        assertNull(WireCodec.readBoundedLine(oversize, maxChars = 64))
    }

    @Test
    fun `security question digest normalization, CSV tab guard, and encrypted backup round-trip work`() {
        val ansDigest = PinCrypto.createSecurityAnswerDigest("  Lima Perú  ")
        assertTrue(PinCrypto.verifySecurityAnswer("lima peru", ansDigest.hashBase64, ansDigest.saltBase64))
        assertFalse(PinCrypto.verifySecurityAnswer("cusco", ansDigest.hashBase64, ansDigest.saltBase64))

        val payments = listOf(
            PaymentRecord(
                wallet = WalletProvider.YAPE,
                amountCents = 1550L,
                senderName = "\t=CMD|calc",
                sourcePackage = "com.bcp.innovacxion.yapeapp",
                deviceAlias = "Principal",
                receivedAtEpochMs = 1_700_000_000_000L,
                verifiedFromSystem = true,
                securityCode = "482",
                fingerprint = "fp_real_1"
            ),
            PaymentRecord(
                wallet = WalletProvider.TEST_SIMULATION,
                amountCents = 1550L,
                senderName = "Cliente de Prueba",
                sourcePackage = "com.lexjunior.lexalerts",
                deviceAlias = "Principal",
                receivedAtEpochMs = 1_700_000_010_000L,
                verifiedFromSystem = false,
                fingerprint = "fp_sim_ignored"
            )
        )

        val csv = DailyClosureExporter.toCsvUtf8Bom(payments, ZoneOffset.UTC)
        assertTrue(csv.contains("\"'\\t=CMD|calc\"") || csv.contains("\"'\t=CMD|calc\""))

        val encrypted = BackupCodec.encode(
            settings = AppSettings(businessName = "Chocodetalles"),
            payments = payments,
            password = "MiClaveSegura123"
        )
        assertTrue(BackupCodec.isEncryptedPayload(encrypted))
        assertEquals(BackupDecodeResult.NeedsPassword, BackupCodec.decode(encrypted))
        assertTrue(BackupCodec.decode(encrypted, "ClaveIncorrecta") is BackupDecodeResult.Invalid)

        val decoded = BackupCodec.decode(encrypted, "MiClaveSegura123")
        assertTrue(decoded is BackupDecodeResult.Success)
        val ok = (decoded as BackupDecodeResult.Success).backup
        assertEquals("Chocodetalles", ok.settings?.businessName)
        assertEquals(1, ok.payments.size)
        assertEquals("482", ok.payments.first().securityCode)

        val fp1 = WalletNotificationParser.buildFingerprint(WalletProvider.YAPE, 1000L, "Ana", "0|yape|1|null|100", 1_700_000_001_000L, "482")
        val fp2 = WalletNotificationParser.buildFingerprint(WalletProvider.YAPE, 1000L, "Ana", "0|yape|1|null|100", 1_700_000_002_000L, "915")
        assertNotEquals(fp1, fp2)
    }

    @Test
    fun `wallet recommendations, date range presets, and official support defaults behave as expected`() {
        assertTrue(WalletProvider.YAPE.id in WalletProvider.defaultEnabledIds)
        assertTrue(WalletProvider.PLIN_INTERBANK.id in WalletProvider.defaultEnabledIds)
        assertFalse(WalletProvider.PLIN_SCOTIABANK.isRecommended)
        assertFalse(WalletProvider.AGORA.isRecommended)
        assertFalse(WalletProvider.PLIN_SCOTIABANK.id in WalletProvider.defaultEnabledIds)
        assertFalse(WalletProvider.AGORA.id in WalletProvider.defaultEnabledIds)
        assertTrue(WalletProvider.PLIN_SCOTIABANK.id in WalletProvider.allMonitorableIds)
        assertTrue(WalletProvider.AGORA.id in WalletProvider.allMonitorableIds)

        val defaults = AppSettings()
        assertEquals(HistoryRetention.ALL, defaults.historyRetention)
        assertEquals(WalletProvider.defaultEnabledIds, defaults.enabledWalletIds)
        assertEquals("+51 922 840 585", defaults.directDonationPhone)
        assertEquals("Junior Jhair Pacherrez Neira", defaults.directDonationOwner)
        assertEquals("51922840585", AppSettings.SUPPORT_WHATSAPP_DIGITS)
        assertEquals("juniortopscr7@gmail.com", AppSettings.SUPPORT_EMAIL)
        assertTrue(AppSettings.OFFICIAL_YAPE_QR_PAYLOAD.startsWith("000201"))
        assertTrue(AppSettings.OFFICIAL_YAPE_QR_PAYLOAD.contains("YAPERO"))

        val lima = ZoneId.of("America/Lima")
        val today = LocalDate.of(2026, 12, 3)

        assertNull(DateRangeSelection(DateFilterPreset.ALL).resolveBounds(lima, today))

        val todayBounds = DateRangeSelection(DateFilterPreset.TODAY).resolveBounds(lima, today)!!
        assertEquals(today.atStartOfDay(lima).toInstant().toEpochMilli(), todayBounds.first)
        assertEquals(today.plusDays(1).atStartOfDay(lima).toInstant().toEpochMilli(), todayBounds.second)

        val yesterdayBounds = DateRangeSelection(DateFilterPreset.YESTERDAY).resolveBounds(lima, today)!!
        assertEquals(today.minusDays(1).atStartOfDay(lima).toInstant().toEpochMilli(), yesterdayBounds.first)
        assertEquals(today.atStartOfDay(lima).toInstant().toEpochMilli(), yesterdayBounds.second)

        val twoDaysBounds = DateRangeSelection(DateFilterPreset.DAYS_2).resolveBounds(lima, today)!!
        assertEquals(today.minusDays(1).atStartOfDay(lima).toInstant().toEpochMilli(), twoDaysBounds.first)
        assertEquals(today.plusDays(1).atStartOfDay(lima).toInstant().toEpochMilli(), twoDaysBounds.second)

        val weekBounds = DateRangeSelection(DateFilterPreset.WEEK_7).resolveBounds(lima, today)!!
        assertEquals(today.minusDays(6).atStartOfDay(lima).toInstant().toEpochMilli(), weekBounds.first)

        val fortnightBounds = DateRangeSelection(DateFilterPreset.FORTNIGHT_15).resolveBounds(lima, today)!!
        assertEquals(today.minusDays(14).atStartOfDay(lima).toInstant().toEpochMilli(), fortnightBounds.first)

        val monthBounds = DateRangeSelection(DateFilterPreset.MONTH_30).resolveBounds(lima, today)!!
        assertEquals(today.minusDays(29).atStartOfDay(lima).toInstant().toEpochMilli(), monthBounds.first)

        val yearBounds = DateRangeSelection(DateFilterPreset.YEAR_365).resolveBounds(lima, today)!!
        assertEquals(LocalDate.of(2026, 1, 1).atStartOfDay(lima).toInstant().toEpochMilli(), yearBounds.first)

        val swappedCustom = DateRangeSelection(
            preset = DateFilterPreset.CUSTOM,
            customStartDate = LocalDate.of(2026, 12, 10),
            customEndDate = LocalDate.of(2026, 12, 5)
        )
        val swappedBounds = swappedCustom.resolveBounds(lima, today)!!
        assertEquals(LocalDate.of(2026, 12, 5).atStartOfDay(lima).toInstant().toEpochMilli(), swappedBounds.first)
        assertEquals(LocalDate.of(2026, 12, 11).atStartOfDay(lima).toInstant().toEpochMilli(), swappedBounds.second)

        assertEquals("Todo", DateRangeSelection(DateFilterPreset.ALL).displayLabel(compactAll = true))
        assertEquals("Todo el historial", DateRangeSelection(DateFilterPreset.ALL).displayLabel(compactAll = false))
    }

    @Test
    fun `finish for today auto-resume calculation and setup reminder cooldown rules work accurately`() {
        val lima = ZoneId.of("America/Lima")

        val nightTimeMs = LocalDateTime.of(2026, 12, 3, 22, 30).atZone(lima).toInstant().toEpochMilli()
        val expectedNextMorningMs = LocalDateTime.of(2026, 12, 4, 8, 0).atZone(lima).toInstant().toEpochMilli()
        assertEquals(
            expectedNextMorningMs,
            ScheduleEvaluator.computeNextResumeEpochMs(ScheduleConfig(enabled = false), nightTimeMs, lima)
        )

        val earlyMorningMs = LocalDateTime.of(2026, 12, 4, 2, 0).atZone(lima).toInstant().toEpochMilli()
        assertEquals(
            expectedNextMorningMs,
            ScheduleEvaluator.computeNextResumeEpochMs(ScheduleConfig(enabled = false), earlyMorningMs, lima)
        )

        val rightBeforeEightMs = LocalDateTime.of(2026, 12, 4, 7, 30).atZone(lima).toInstant().toEpochMilli()
        val dayAfterMorningMs = LocalDateTime.of(2026, 12, 5, 8, 0).atZone(lima).toInstant().toEpochMilli()
        assertEquals(
            dayAfterMorningMs,
            ScheduleEvaluator.computeNextResumeEpochMs(ScheduleConfig(enabled = false), rightBeforeEightMs, lima)
        )

        val mondayOnlyConfig = ScheduleConfig(
            enabled = true,
            startHour = 9,
            startMinute = 30,
            activeDays = setOf(DayOfWeek.MONDAY)
        )
        val thursdayNightMs = LocalDateTime.of(2026, 12, 3, 20, 0).atZone(lima).toInstant().toEpochMilli()
        val nextMondayMs = LocalDateTime.of(2026, 12, 7, 9, 30).atZone(lima).toInstant().toEpochMilli()
        assertEquals(
            nextMondayMs,
            ScheduleEvaluator.computeNextResumeEpochMs(mondayOnlyConfig, thursdayNightMs, lima)
        )

        val baseTime = 1_700_000_000_000L
        val incompleteSettings = AppSettings(
            onboardingCompleted = false,
            firstSeenEpochMs = baseTime
        )
        assertEquals(
            SetupReminderKind.NONE,
            SetupReminderNotifier.determineReminderKind(
                settings = incompleteSettings,
                notificationsAllowed = false,
                listenerGranted = false,
                nowMs = baseTime + SetupReminderNotifier.MIN_GRACE_AFTER_FIRST_SEEN_MS + 1_000L
            )
        )
        assertEquals(
            SetupReminderKind.NONE,
            SetupReminderNotifier.determineReminderKind(
                settings = incompleteSettings,
                notificationsAllowed = true,
                listenerGranted = false,
                nowMs = baseTime + 5L * 60 * 1_000L
            )
        )
        val firstReminderTime = baseTime + SetupReminderNotifier.MIN_GRACE_AFTER_FIRST_SEEN_MS + 1_000L
        assertEquals(
            SetupReminderKind.INCOMPLETE_SETUP,
            SetupReminderNotifier.determineReminderKind(
                settings = incompleteSettings,
                notificationsAllowed = true,
                listenerGranted = false,
                nowMs = firstReminderTime
            )
        )
        assertEquals(
            SetupReminderKind.NONE,
            SetupReminderNotifier.determineReminderKind(
                settings = incompleteSettings.copy(lastSetupReminderEpochMs = firstReminderTime),
                notificationsAllowed = true,
                listenerGranted = false,
                nowMs = firstReminderTime + 2L * 60 * 60 * 1_000L
            )
        )

        val completedLostListener = AppSettings(
            onboardingCompleted = true,
            monitorEnabled = true,
            usageMode = UsageMode.PERSONAL
        )
        assertEquals(
            SetupReminderKind.LOST_LISTENER,
            SetupReminderNotifier.determineReminderKind(
                settings = completedLostListener,
                notificationsAllowed = true,
                listenerGranted = false,
                nowMs = firstReminderTime
            )
        )
        assertEquals(
            SetupReminderKind.NONE,
            SetupReminderNotifier.determineReminderKind(
                settings = completedLostListener.copy(
                    usageMode = UsageMode.BUSINESS,
                    deviceRole = DeviceRole.SATELLITE
                ),
                notificationsAllowed = true,
                listenerGranted = false,
                nowMs = firstReminderTime
            )
        )
    }

    @Test
    fun `bim peru wallet is registered and enabled by default`() {
        assertEquals(WalletProvider.BIM, WalletProvider.findByPackage("com.pdp.bim"))
        assertTrue(WalletProvider.BIM.id in WalletProvider.defaultEnabledIds)
        assertTrue(WalletProvider.BIM.id in WalletProvider.allMonitorableIds)
        assertEquals("Bim", WalletProvider.BIM.speechLabel)
    }

    @Test
    fun `audio boost dsp protects headphones, parses wav pcm, and soft limits peaks`() {
        assertEquals(
            850,
            VoiceAnnouncementEngine.AudioBoostDsp.computeEffectiveGainMb(
                boostLevel = VoiceBoostLevel.TURBO_MARKET,
                headphonesConnected = false,
                protectHeadphones = true
            )
        )
        assertEquals(
            0,
            VoiceAnnouncementEngine.AudioBoostDsp.computeEffectiveGainMb(
                boostLevel = VoiceBoostLevel.MAX_BOOTH,
                headphonesConnected = true,
                protectHeadphones = true
            )
        )
        assertEquals(
            1300,
            VoiceAnnouncementEngine.AudioBoostDsp.computeEffectiveGainMb(
                boostLevel = VoiceBoostLevel.MAX_BOOTH,
                headphonesConnected = true,
                protectHeadphones = false
            )
        )

        // Construir WAV PCM 16-bit mono mínimo (4 muestras: -20000, 0, 20000, 32000)
        val pcmSamples = shortArrayOf(-20_000, 0, 20_000, 32_000)
        val dataSize = pcmSamples.size * 2
        val wav = ByteArray(44 + dataSize)
        fun writeAscii(off: Int, text: String) {
            text.forEachIndexed { idx, c -> wav[off + idx] = c.code.toByte() }
        }
        fun writeIntLE(off: Int, v: Int) {
            wav[off] = (v and 0xFF).toByte()
            wav[off + 1] = ((v shr 8) and 0xFF).toByte()
            wav[off + 2] = ((v shr 16) and 0xFF).toByte()
            wav[off + 3] = ((v shr 24) and 0xFF).toByte()
        }
        fun writeShortLE(off: Int, v: Int) {
            wav[off] = (v and 0xFF).toByte()
            wav[off + 1] = ((v shr 8) and 0xFF).toByte()
        }
        writeAscii(0, "RIFF")
        writeIntLE(4, 36 + dataSize)
        writeAscii(8, "WAVE")
        writeAscii(12, "fmt ")
        writeIntLE(16, 16)
        writeShortLE(20, 1) // PCM
        writeShortLE(22, 1) // Mono
        writeIntLE(24, 22_050)
        writeIntLE(28, 44_100)
        writeShortLE(32, 2)
        writeShortLE(34, 16)
        writeAscii(36, "data")
        writeIntLE(40, dataSize)
        pcmSamples.forEachIndexed { idx, s -> writeShortLE(44 + idx * 2, s.toInt()) }

        val parsed = VoiceAnnouncementEngine.AudioBoostDsp.parseWavPcm(wav)
        assertNotNull(parsed)
        assertEquals(22_050, parsed!!.sampleRate)
        assertEquals(1, parsed.channels)
        assertEquals(dataSize, parsed.pcmBytes.size)
        assertNull(VoiceAnnouncementEngine.AudioBoostDsp.parseWavPcm(byteArrayOf(1, 2, 3)))

        val limited = VoiceAnnouncementEngine.AudioBoostDsp.applySoftLimiterGain(parsed.pcmBytes, 1.50f)
        assertEquals(dataSize, limited.size)
        val firstLimited = ((limited[0].toInt() and 0xFF) or (limited[1].toInt() shl 8)).toShort().toInt()
        val lastLimited = ((limited[6].toInt() and 0xFF) or (limited[7].toInt() shl 8)).toShort().toInt()
        assertTrue(firstLimited < -20_000)
        assertTrue(lastLimited in 25_000..32_000)
    }

    @Test
    fun `remote update manifest parser validates urls, sha256, and evaluates direct apk fields`() {
        val sampleHash = "a".repeat(64)
        val json = """
            {
              "latestVersionCode": 3,
              "latestVersionName": "1.2.0",
              "minRequiredVersionCode": 1,
              "forceUpdate": false,
              "playStoreActive": false,
              "playStoreUrl": "https://play.google.com/store/apps/details?id=com.lexjunior.lexalerts",
              "directUrl": "./#lex-alerts",
              "apkDownloadUrl": "./downloads/LexAlerts-v1.2.0.apk",
              "sha256": "$sampleHash",
              "fileSizeBytes": 2841200,
              "releaseNotes": "Incluye Bim y Volumen Turbo.\nMejoras de estabilidad."
            }
        """.trimIndent()

        val manifest = RemoteUpdateManifestParser.parseJson(json)
        assertNotNull(manifest)
        assertEquals(3, manifest!!.latestVersionCode)
        assertEquals("1.2.0", manifest.latestVersionName)
        assertEquals(sampleHash, manifest.sha256)
        assertEquals(2_841_200L, manifest.fileSizeBytes)
        assertTrue(manifest.releaseNotes.contains("\n"))

        val evalDirect = AppUpdateEvaluator.evaluate(
            manifest = manifest,
            currentVersionCode = 2,
            isPlayDistribution = false
        )
        assertTrue(evalDirect is UpdateEvaluation.OptionalUpdate)
        val opt = evalDirect as UpdateEvaluation.OptionalUpdate
        assertEquals("https://lexjunior.pages.dev/downloads/LexAlerts-v1.2.0.apk", opt.apkDownloadUrl)
        assertEquals(sampleHash, opt.sha256)
        assertEquals(3, opt.latestVersionCode)

        val evalPlay = AppUpdateEvaluator.evaluate(
            manifest = manifest,
            currentVersionCode = 2,
            isPlayDistribution = true
        )
        assertTrue(evalPlay is UpdateEvaluation.OptionalUpdate)
        assertEquals("", (evalPlay as UpdateEvaluation.OptionalUpdate).apkDownloadUrl)

        val forcedManifestJson = json.replace("\"minRequiredVersionCode\": 1,", "\"minRequiredVersionCode\": 3,")
            .replace("\"forceUpdate\": false,", "\"forceUpdate\": true,")
        val forcedManifest = RemoteUpdateManifestParser.parseJson(forcedManifestJson)!!
        val evalForced = AppUpdateEvaluator.evaluate(
            manifest = forcedManifest,
            currentVersionCode = 2,
            isPlayDistribution = false
        )
        assertTrue(evalForced is UpdateEvaluation.ForcedUpdateRequired)
        assertEquals(
            "https://lexjunior.pages.dev/downloads/LexAlerts-v1.2.0.apk",
            (evalForced as UpdateEvaluation.ForcedUpdateRequired).apkDownloadUrl
        )
        assertEquals(sampleHash, evalForced.sha256)

        assertTrue(RemoteUpdateManifestParser.isAllowedUpdateUrl("https://lexjunior.pages.dev/downloads/LexAlerts-v1.1.0.apk"))
        assertTrue(RemoteUpdateManifestParser.isAllowedUpdateUrl("https://raw.githubusercontent.com/JuniorJhair/Lex-Junior/master/website/updates/lexalerts.json"))
        assertFalse(RemoteUpdateManifestParser.isAllowedUpdateUrl("http://lexjunior.pages.dev/downloads/LexAlerts.apk"))
        assertFalse(RemoteUpdateManifestParser.isAllowedUpdateUrl("https://evil.example.com/LexAlerts.apk"))

        val merged = RemoteUpdateManifestParser.pickStrongerManifest(manifest, forcedManifest)
        assertTrue(merged?.forceUpdate == true)

        val helloHash = RemoteUpdateManifestParser.computeSha256Hex("lex".toByteArray())
        assertTrue(RemoteUpdateManifestParser.isValidSha256Match(helloHash, helloHash.uppercase()))
        assertFalse(RemoteUpdateManifestParser.isValidSha256Match(helloHash, "bad"))
    }
}
