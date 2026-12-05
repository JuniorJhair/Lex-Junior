package com.lexjunior.lexalerts.domain

import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceStyle
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.parser.ParseOutcome
import com.lexjunior.lexalerts.domain.parser.PeruvianSpeechDictionary
import com.lexjunior.lexalerts.domain.parser.RawNotificationInput
import com.lexjunior.lexalerts.domain.parser.SpeechFormatter
import com.lexjunior.lexalerts.domain.parser.WalletNotificationParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class WalletNotificationParserTest {

    private val selfPkg = "com.lexjunior.lexalerts"
    private val allWallets = WalletProvider.allMonitorableIds

    @Test
    fun `parses standard Yape payment notification with sender and decimals`() {
        val outcome = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.innovacxion.yapeapp",
                title = "Yape!",
                text = "Luis Gonzalez te envió un pago por S/ 6.84",
                postTimeMs = 1_700_000_000_000L,
                notificationKey = "0|com.bcp.innovacxion.yapeapp|1|null|101"
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )

        assertTrue(outcome is ParseOutcome.Matched)
        val payment = (outcome as ParseOutcome.Matched).payment
        assertEquals(WalletProvider.YAPE, payment.wallet)
        assertEquals(684L, payment.amountCents)
        assertEquals("Luis Gonzalez", payment.senderName)
        assertEquals("S/ 6.84", payment.formattedAmount)
        assertTrue(payment.verifiedFromSystem)
    }

    @Test
    fun `parses Plin Interbank thousands separator and decimal comma`() {
        val outcome1 = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "pe.com.interbank.mobilebanking",
                title = "¡Plin recibido!",
                text = "Recibiste un Plin de Miguel Sanchez por S/ 1,250.50",
                postTimeMs = 1_700_000_010_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(outcome1 is ParseOutcome.Matched)
        assertEquals(125_050L, (outcome1 as ParseOutcome.Matched).payment.amountCents)
        assertEquals("Miguel Sanchez", outcome1.payment.senderName)

        val outcome2 = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bbva.nxt_peru",
                title = "BBVA Perú",
                text = "Te plinearon S/ 12,50 de Ana Torres",
                postTimeMs = 1_700_000_020_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(outcome2 is ParseOutcome.Matched)
        assertEquals(WalletProvider.PLIN_BBVA, (outcome2 as ParseOutcome.Matched).payment.wallet)
        assertEquals(1250L, outcome2.payment.amountCents)
    }

    @Test
    fun `parses Agora, Scotiabank, BBVA Empresas and accented names`() {
        val agora = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "pe.com.agora.agoraapp",
                title = "Agora",
                text = "Recibiste un pago de Juan Perez por S/ 8.38",
                postTimeMs = 1_700_000_030_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(agora is ParseOutcome.Matched)
        assertEquals(838L, (agora as ParseOutcome.Matched).payment.amountCents)

        val yapeAccented = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.innovacxion.yapeapp",
                title = "¡Yape!",
                text = "María López te yapeó S/ 35.00",
                postTimeMs = 1_700_000_040_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(yapeAccented is ParseOutcome.Matched)
        assertEquals("María López", (yapeAccented as ParseOutcome.Matched).payment.senderName)
        assertEquals(3500L, yapeAccented.payment.amountCents)

        val bbvaEmp = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bbva.empresas.pe",
                title = "BBVA Empresas",
                text = "Abono recibido de Sofía Ñaupari por S/ 240.00",
                postTimeMs = 1_700_000_050_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(bbvaEmp is ParseOutcome.Matched)
        assertEquals(WalletProvider.BBVA_EMPRESAS, (bbvaEmp as ParseOutcome.Matched).payment.wallet)
        assertEquals("Sofía Ñaupari", bbvaEmp.payment.senderName)
    }

    @Test
    fun `parses Lemon Cash incoming soles and rejects Lemon Card or crypto swaps`() {
        val incomingTag = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.applemoncash",
                title = "Lemon Cash",
                text = "Recibiste S/ 48.00 de @carlosperez",
                postTimeMs = 1_700_000_060_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(incomingTag is ParseOutcome.Matched)
        assertEquals(WalletProvider.LEMON_CASH, (incomingTag as ParseOutcome.Matched).payment.wallet)
        assertEquals(4800L, incomingTag.payment.amountCents)
        assertEquals("@carlosperez", incomingTag.payment.senderName)

        val outgoingCard = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.applemoncash",
                title = "Lemon Card",
                text = "Pagaste S/ 20.00 en Tambo",
                postTimeMs = 1_700_000_070_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(outgoingCard is ParseOutcome.Ignored)

        val cryptoSwap = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.applemoncash",
                title = "Lemon Cash",
                text = "Convertiste S/ 100.00 a USDC",
                postTimeMs = 1_700_000_080_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(cryptoSwap is ParseOutcome.Ignored)
    }

    @Test
    fun `rejects outgoing transfers promotions OTPs and group summaries`() {
        val outgoing = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.innovacxion.yapeapp",
                title = "Yape!",
                text = "Yapeaste S/ 25.00 a Bodega Central",
                postTimeMs = 1_700_000_090_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(outgoing is ParseOutcome.Ignored)

        val otp = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.bank.bcp",
                title = "Token Digital BCP",
                text = "Tu codigo de verificacion es 482910 para S/ 100.00",
                postTimeMs = 1_700_000_100_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(otp is ParseOutcome.Ignored)

        val unmonitored = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.whatsapp",
                title = "Estafador",
                text = "Te envió un pago por S/ 500.00",
                postTimeMs = 1_700_000_110_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(unmonitored is ParseOutcome.Ignored)
    }

    @Test
    fun `formats Personal vs Business speech announcements and configurable Yape security code`() {
        val sample = PaymentRecord(
            wallet = WalletProvider.YAPE,
            amountCents = 1550L,
            senderName = "Carlos",
            sourcePackage = "com.bcp.innovacxion.yapeapp",
            deviceAlias = "Principal",
            receivedAtEpochMs = 1_700_000_120_000L,
            verifiedFromSystem = true,
            securityCode = "091",
            fingerprint = "fp"
        )
        val personalWithCode = SpeechFormatter.buildAnnouncementText(
            sample,
            AppSettings(
                usageMode = UsageMode.PERSONAL,
                voiceStyle = VoiceStyle.DETAILED,
                announceYapeSecurityCode = true
            )
        )
        assertFalse(personalWithCode.contains("Mi Negocio"))
        assertEquals(
            "Recibiste 15 soles con 50 céntimos en Yape, de Carlos, código 0 9 1.",
            personalWithCode
        )

        val personalWithoutCode = SpeechFormatter.buildAnnouncementText(
            sample,
            AppSettings(
                usageMode = UsageMode.PERSONAL,
                voiceStyle = VoiceStyle.DETAILED,
                announceYapeSecurityCode = false
            )
        )
        assertEquals(
            "Recibiste 15 soles con 50 céntimos en Yape, de Carlos.",
            personalWithoutCode
        )

        val businessSpeech = SpeechFormatter.buildAnnouncementText(
            sample,
            AppSettings(
                usageMode = UsageMode.BUSINESS,
                businessName = "Chocodetalles",
                voiceStyle = VoiceStyle.DETAILED,
                announceYapeSecurityCode = true
            )
        )
        assertEquals(
            "Pago recibido en Chocodetalles: 15 soles con 50 céntimos en Yape, de Carlos, código 0 9 1.",
            businessSpeech
        )

        val shortSpeech = SpeechFormatter.buildAnnouncementText(
            sample,
            AppSettings(
                usageMode = UsageMode.BUSINESS,
                businessName = "Chocodetalles",
                voiceStyle = VoiceStyle.SHORT,
                announceYapeSecurityCode = true
            )
        )
        assertEquals("Yape, 15 soles con 50 céntimos, de Carlos", shortSpeech)
    }

    @Test
    fun `parses Yape masked surname with asterisks and 3-digit security code without falling back to Cliente`() {
        val realYape = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.innovacxion.yapeapp",
                title = "Confirmación de Pago",
                text = "Junior pac*** te envió un pago por S/ 5.00. El cód. de seguridad es: 482",
                postTimeMs = 1_700_000_200_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(realYape is ParseOutcome.Matched)
        val matched1 = (realYape as ParseOutcome.Matched).payment
        assertEquals("Junior Pac", matched1.senderName)
        assertEquals("482", matched1.securityCode)
        assertEquals(500L, matched1.amountCents)

        val maskedWithPhone = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.innovacxion.yapeapp",
                title = "¡Yape!",
                text = "Yape! Jun*** pac*** (9** *** 123) te envió un pago por S/ 12.50. El código de seguridad es: 091",
                postTimeMs = 1_700_000_210_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(maskedWithPhone is ParseOutcome.Matched)
        val matched2 = (maskedWithPhone as ParseOutcome.Matched).payment
        assertEquals("Jun Pac", matched2.senderName)
        assertEquals("091", matched2.securityCode)
        val maskedAfterDe = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.innovacxion.yapeapp",
                title = "¡Yape!",
                text = "Recibiste un yape de Junior pac*** por S/ 10.00",
                postTimeMs = 1_700_000_220_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(maskedAfterDe is ParseOutcome.Matched)
        assertEquals("Junior Pac", (maskedAfterDe as ParseOutcome.Matched).payment.senderName)

        val securityOtpWithoutIncoming = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.innovacxion.yapeapp",
                title = "Yape!",
                text = "Tu código de seguridad es 849201 para S/ 100.00",
                postTimeMs = 1_700_000_230_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(securityOtpWithoutIncoming is ParseOutcome.Ignored)

        val initialWithSurname = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.applemoncash",
                title = "Lemon Cash",
                text = "Recibiste un pago de J. PACHECO por S/ 18.00",
                postTimeMs = 1_700_000_240_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(initialWithSurname is ParseOutcome.Matched)
        assertEquals("J. Pacheco", (initialWithSurname as ParseOutcome.Matched).payment.senderName)
        assertEquals("J Pacheco", SpeechFormatter.formatSenderForSpeech("J. Pacheco"))
        assertEquals("Carlosperez", SpeechFormatter.formatSenderForSpeech("@carlosperez"))
    }

    @Test
    fun `parses Interbank te ha plineado, BBVA GEMA, Lemon uppercase, Sip, BCP and Izipay`() {
        val ibk = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "pe.com.interbank.mobilebanking",
                title = "Plin Interbank",
                text = "Juan Pérez te ha plineado S/ 20.00",
                postTimeMs = 1_700_000_300_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(ibk is ParseOutcome.Matched)
        assertEquals(WalletProvider.PLIN_INTERBANK, (ibk as ParseOutcome.Matched).payment.wallet)
        assertEquals("Juan Pérez", ibk.payment.senderName)
        assertEquals(2000L, ibk.payment.amountCents)

        val bbvaGema = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bbva.GEMA.global",
                title = "BBVA Empresas",
                text = "Se ha realizado un abono de MARIA QUISPE por S/ 150.00",
                postTimeMs = 1_700_000_310_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(bbvaGema is ParseOutcome.Matched)
        assertEquals(WalletProvider.BBVA_EMPRESAS, (bbvaGema as ParseOutcome.Matched).payment.wallet)
        assertEquals("Maria Quispe", bbvaGema.payment.senderName)

        val lemonCaps = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.applemoncash",
                title = "Lemon Cash",
                text = "Recibiste S/ 25.00 de JUNIOR PACHECO QUISPE vía Yape",
                postTimeMs = 1_700_000_320_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(lemonCaps is ParseOutcome.Matched)
        assertEquals(WalletProvider.LEMON_CASH, (lemonCaps as ParseOutcome.Matched).payment.wallet)
        assertEquals("Junior Pacheco Quispe", lemonCaps.payment.senderName)

        val sip = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "pe.solera.tarjetaoh",
                title = "oh!pay | Recibiste un pago",
                text = "Recibiste un pago de LUCIA RAMOS por S/ 30.00",
                postTimeMs = 1_700_000_330_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(sip is ParseOutcome.Matched)
        assertEquals(WalletProvider.AGORA, (sip as ParseOutcome.Matched).payment.wallet)
        assertEquals("Lucia Ramos", sip.payment.senderName)

        val izipay = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "pe.izipay.apps.izipay",
                title = "izipayYA",
                text = "Cobro exitoso de ROSA DIAZ por S/ 42.00",
                postTimeMs = 1_700_000_340_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(izipay is ParseOutcome.Matched)
        assertEquals(WalletProvider.IZIPAY, (izipay as ParseOutcome.Matched).payment.wallet)
        assertEquals("Rosa Diaz", izipay.payment.senderName)
        assertEquals(4200L, izipay.payment.amountCents)

        val bcpInbox = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.bcp.bank.bcp",
                title = "Notificación BCP",
                text = "Tienes movimientos nuevos",
                textLines = listOf("CARLOS RUIZ te yapeó S/ 15.00"),
                postTimeMs = 1_700_000_350_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(bcpInbox is ParseOutcome.Matched)
        assertEquals(WalletProvider.BCP_MOVIL, (bcpInbox as ParseOutcome.Matched).payment.wallet)
        assertEquals("Carlos Ruiz", bcpInbox.payment.senderName)
        assertEquals(1500L, bcpInbox.payment.amountCents)

        val bimDirect = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.pdp.bim",
                title = "Bim",
                text = "¡LUCIA VEGA te bimeó S/ 18.50!",
                postTimeMs = 1_700_000_360_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(bimDirect is ParseOutcome.Matched)
        assertEquals(WalletProvider.BIM, (bimDirect as ParseOutcome.Matched).payment.wallet)
        assertEquals("Lucia Vega", bimDirect.payment.senderName)
        assertEquals(1850L, bimDirect.payment.amountCents)

        val bimInteroperable = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.pdp.bim",
                title = "¡Recibiste un Bim!",
                text = "Recibiste S/ 45.00 de PEDRO SANCHEZ por Yape a tu Bim",
                postTimeMs = 1_700_000_370_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(bimInteroperable is ParseOutcome.Matched)
        assertEquals(WalletProvider.BIM, (bimInteroperable as ParseOutcome.Matched).payment.wallet)
        assertEquals("Pedro Sanchez", bimInteroperable.payment.senderName)
        assertEquals(4500L, bimInteroperable.payment.amountCents)

        val bimReceivedPhrase = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.pdp.bim",
                title = "Bim",
                text = "Recibiste un Bim de MARIA LOPEZ por S/ 12.00",
                postTimeMs = 1_700_000_375_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(bimReceivedPhrase is ParseOutcome.Matched)
        assertEquals(WalletProvider.BIM, (bimReceivedPhrase as ParseOutcome.Matched).payment.wallet)
        assertEquals("Maria Lopez", bimReceivedPhrase.payment.senderName)
        assertEquals(1200L, bimReceivedPhrase.payment.amountCents)

        val bimOutgoing = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.pdp.bim",
                title = "Bim",
                text = "Bimeaste S/ 22.00 a CARLOS",
                postTimeMs = 1_700_000_380_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(bimOutgoing is ParseOutcome.Ignored)
    }

    @Test
    fun `normalizes Peruvian RENIEC names, general jh rule, Andean surnames, accents, emojis and Yape truncations for speech without altering stored text`() {
        assertTrue(PeruvianSpeechDictionary.exactWordCount() >= 250)

        // 1. Caso exacto del usuario en Lemon/billeteras: conserva nombre real en historial, corrige en voz
        val lemonUser = WalletNotificationParser.parse(
            input = RawNotificationInput(
                packageName = "com.applemoncash",
                title = "Lemon Cash",
                text = "Recibiste S/ 25.00 de JUNIOR JHAIR PACHERREZ NEIRA",
                postTimeMs = 1_700_000_400_000L
            ),
            enabledWalletIds = allWallets,
            deviceAlias = "Principal",
            selfPackageName = selfPkg
        )
        assertTrue(lemonUser is ParseOutcome.Matched)
        val matched = (lemonUser as ParseOutcome.Matched).payment
        assertEquals("Junior Jhair Pacherrez Neira", matched.senderName)
        assertEquals(
            "Recibiste 25 soles en Lemon Cash, de Yúnior Yair Pacherrez Neira.",
            SpeechFormatter.buildAnnouncementText(matched, AppSettings(usageMode = UsageMode.PERSONAL))
        )

        // 2. Regla general jh + vocal y compuestos sin dañar Javier / Julio / Ximena
        assertEquals("Yan Carlos", SpeechFormatter.formatSenderForSpeech("JHAN CARLOS"))
        assertEquals("Yanpol", SpeechFormatter.formatSenderForSpeech("JHANPOOL"))
        assertEquals("Yanpier", SpeechFormatter.formatSenderForSpeech("JHANPIERRE"))
        assertEquals("Yarol Yuliet", SpeechFormatter.formatSenderForSpeech("Jharol Jhuliet"))
        assertEquals("Yarolpol", SpeechFormatter.formatSenderForSpeech("Jharolpool"))
        assertEquals("Javier Julio Ximena", SpeechFormatter.formatSenderForSpeech("JAVIER JULIO XIMENA"))
        assertEquals("Siomara", SpeechFormatter.formatSenderForSpeech("XIOMARA"))

        // 3. Excepciones reales en Perú y anglicismos RENIEC
        assertEquals("Jerson Julio", SpeechFormatter.formatSenderForSpeech("JHERSON JHULIO"))
        assertEquals("Bráyan Máicol Estéfani", SpeechFormatter.formatSenderForSpeech("BRAYAN MICHAEL STHEFANY"))
        assertEquals("Yan Pol Yan Pier", SpeechFormatter.formatSenderForSpeech("Jean Pool Jean Pierre"))
        assertEquals("Yancarlos Yanela", SpeechFormatter.formatSenderForSpeech("GIAN CARLOS GIANELLA"))
        assertEquals("Yamilet Estefano Margot", SpeechFormatter.formatSenderForSpeech("Yamileth Stephano Margott"))

        // 4. Grafías quechuas/aimaras/nikkei y restauración de tildes bancarias en mayúsculas
        assertEquals("Cahuana Cori Colque Cori Kenyi", SpeechFormatter.formatSenderForSpeech("CCAHUANA CCORI CCOLQUE QORI KENJI"))
        assertEquals("Quispe Quevedo Quiroz", SpeechFormatter.formatSenderForSpeech("QUISPE QUEVEDO QUIROZ"))
        assertEquals("Raúl Huamán Calderón", SpeechFormatter.formatSenderForSpeech("RAUL HUAMAN CALDERON"))
        assertEquals("Mónica Chávez Gutiérrez", SpeechFormatter.formatSenderForSpeech("MONICA CHAVEZ GUTIERREZ"))
        assertEquals("María del Águila", SpeechFormatter.formatSenderForSpeech("MARIA DEL AGUILA"))

        // 5. Emojis, razones sociales, abreviaturas con punto vs truncamientos de Yape con ***
        assertEquals("María", SpeechFormatter.formatSenderForSpeech("María 😎🔥"))
        assertEquals("Bodega Don José S A C", SpeechFormatter.formatSenderForSpeech("Bodega Don Jose S.A.C."))
        assertEquals("Ingeniero Carlos Pérez", SpeechFormatter.formatSenderForSpeech("Ing. Carlos Perez"))
        assertEquals("Carlos I N G", SpeechFormatter.formatSenderForSpeech("Carlos Ing***"))
        assertEquals("Rosa D R A", SpeechFormatter.formatSenderForSpeech("Rosa Dra***"))
        assertEquals("Yúnior Pac", SpeechFormatter.formatSenderForSpeech("Junior Pac***"))

        // 6. Excepciones personalizadas tienen máxima prioridad
        assertEquals(
            "Jair Quispe",
            SpeechFormatter.formatSenderForSpeech("Jhair Quispe", customOverrides = mapOf("Jhair" to "Jair"))
        )
    }
}
