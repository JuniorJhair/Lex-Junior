package com.lexjunior.lexalerts.domain.model

enum class WalletProvider(
    val id: String,
    val displayName: String,
    val shortBadge: String,
    val speechLabel: String,
    val accentHex: Long,
    val packageNames: List<String>,
    val isSelectableWallet: Boolean = true,
    val isRecommended: Boolean = true,
    val recommendationNote: String = ""
) {
    YAPE(
        id = "yape",
        displayName = "Yape",
        shortBadge = "YAPE",
        speechLabel = "Yape",
        accentHex = 0xFF7C3AED,
        packageNames = listOf("com.bcp.innovacxion.yapeapp")
    ),
    PLIN_INTERBANK(
        id = "plin_interbank",
        displayName = "Plin Interbank",
        shortBadge = "PLIN IBK",
        speechLabel = "Plin Interbank",
        accentHex = 0xFF0891B2,
        packageNames = listOf("pe.com.interbank.mobilebanking")
    ),
    PLIN_BBVA(
        id = "plin_bbva",
        displayName = "Plin / BBVA",
        shortBadge = "BBVA",
        speechLabel = "BBVA",
        accentHex = 0xFF2563EB,
        packageNames = listOf("com.bbva.nxt_peru")
    ),
    BBVA_EMPRESAS(
        id = "bbva_empresas",
        displayName = "BBVA Empresas",
        shortBadge = "BBVA EMP",
        speechLabel = "BBVA Empresas",
        accentHex = 0xFF1D4ED8,
        packageNames = listOf("com.bbva.GEMA.global", "com.bbva.netcash.pe", "com.bbva.empresas.pe")
    ),
    PLIN_SCOTIABANK(
        id = "plin_scotiabank",
        displayName = "Plin Scotiabank",
        shortBadge = "SCOTIA",
        speechLabel = "Plin Scotiabank",
        accentHex = 0xFFDC2626,
        packageNames = listOf("pe.com.scotiabank.blpm.android.client"),
        isRecommended = false,
        recommendationNote = "Las notificaciones push de esta app bancaria pueden no llegar o demorar varias horas."
    ),
    BCP_MOVIL(
        id = "bcp_movil",
        displayName = "BCP Banca Móvil",
        shortBadge = "BCP",
        speechLabel = "BCP",
        accentHex = 0xFFEA580C,
        packageNames = listOf("com.bcp.bank.bcp")
    ),
    AGORA(
        id = "agora",
        displayName = "Agora / Sip",
        shortBadge = "SIP",
        speechLabel = "Sip",
        accentHex = 0xFF0284C7,
        packageNames = listOf("pe.solera.tarjetaoh", "pe.com.agora.agoraapp"),
        isRecommended = false,
        recommendationNote = "Las notificaciones de esta billetera pueden demorar o no emitirse al instante en segundo plano."
    ),
    LEMON_CASH(
        id = "lemon_cash",
        displayName = "Lemon Cash Perú",
        shortBadge = "LEMON",
        speechLabel = "Lemon Cash",
        accentHex = 0xFF16A34A,
        packageNames = listOf("com.applemoncash")
    ),
    BIM(
        id = "bim",
        displayName = "Bim",
        shortBadge = "BIM",
        speechLabel = "Bim",
        accentHex = 0xFF7B1FA2,
        packageNames = listOf("com.pdp.bim"),
        isRecommended = true
    ),
    IZIPAY(
        id = "izipay",
        displayName = "Izipay / izipayYA",
        shortBadge = "IZIPAY",
        speechLabel = "Izipay",
        accentHex = 0xFFE11D48,
        packageNames = listOf("pe.com.izipay", "pe.izipay.apps", "pe.izipay.apps.izipay")
    ),
    MANUAL_CASH(
        id = "manual_cash",
        displayName = "Efectivo / Caja",
        shortBadge = "EFECTIVO",
        speechLabel = "Efectivo",
        accentHex = 0xFF059669,
        packageNames = emptyList(),
        isSelectableWallet = false
    ),
    TEST_SIMULATION(
        id = "test_sim",
        displayName = "Prueba Lex Alerts",
        shortBadge = "PRUEBA",
        speechLabel = "Yape de prueba",
        accentHex = 0xFFEA580C,
        packageNames = emptyList(),
        isSelectableWallet = false
    );

    companion object {
        val monitorableWallets: List<WalletProvider>
            get() = entries.filter { it.isSelectableWallet }

        val allMonitorableIds: Set<String>
            get() = monitorableWallets.map { it.id }.toSet()

        val defaultEnabledIds: Set<String>
            get() = monitorableWallets.filter { it.isRecommended }.map { it.id }.toSet()

        fun fromId(id: String): WalletProvider =
            entries.firstOrNull { it.id == id } ?: YAPE

        fun findByPackage(packageName: String): WalletProvider? =
            entries.firstOrNull { wallet ->
                wallet.packageNames.any { it.equals(packageName, ignoreCase = true) }
            }
    }
}
