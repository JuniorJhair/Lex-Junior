package com.lexjunior.lexalerts.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.lexjunior.lexalerts.domain.model.ThemeMode

@Immutable
data class LexExtendedColors(
    val heroStart: Color,
    val heroEnd: Color,
    val emerald: Color,
    val emeraldSoft: Color,
    val warning: Color,
    val warningSoft: Color,
    val cardBorder: Color,
    val mutedText: Color,
    val chipSelectedBg: Color,
    val chipSelectedText: Color,
    val isDarkSurface: Boolean
)

val LocalLexColors = staticCompositionLocalOf {
    LexExtendedColors(
        heroStart = Color(0xFFEA580C),
        heroEnd = Color(0xFFC2410C),
        emerald = Color(0xFF059669),
        emeraldSoft = Color(0x16059669),
        warning = Color(0xFFD97706),
        warningSoft = Color(0x18D97706),
        cardBorder = Color(0xFFE5E7EB),
        mutedText = Color(0xFF6B7280),
        chipSelectedBg = Color(0xFFFFF1E6),
        chipSelectedText = Color(0xFF9A3412),
        isDarkSurface = false
    )
}

/**
 * LexJunior Claro (Por defecto): Blanco perla limpio, tarjetas puras y Naranja Lex sobrio sin neón ni morado.
 */
private val LexLightScheme = lightColorScheme(
    primary = Color(0xFFEA580C),
    onPrimary = Color.White,
    primaryContainer = Color(0xFFFFF1E6),
    onPrimaryContainer = Color(0xFF9A3412),
    secondary = Color(0xFF059669),
    onSecondary = Color.White,
    secondaryContainer = Color(0xFFFFF1E6),
    onSecondaryContainer = Color(0xFF9A3412),
    tertiary = Color(0xFFC2410C),
    onTertiary = Color.White,
    tertiaryContainer = Color(0xFFFFEDD5),
    onTertiaryContainer = Color(0xFF7C2D12),
    background = Color(0xFFF6F7F9),
    onBackground = Color(0xFF111827),
    surface = Color(0xFFFFFFFF),
    onSurface = Color(0xFF111827),
    surfaceVariant = Color(0xFFF1F3F6),
    onSurfaceVariant = Color(0xFF4B5563),
    surfaceContainerLowest = Color(0xFFFFFFFF),
    surfaceContainerLow = Color(0xFFFFFFFF),
    surfaceContainer = Color(0xFFF3F4F6),
    surfaceContainerHigh = Color(0xFFECEEF2),
    surfaceContainerHighest = Color(0xFFE5E7EB),
    outline = Color(0xFFD1D5DB),
    outlineVariant = Color(0xFFE5E7EB),
    error = Color(0xFFDC2626),
    onError = Color.White
)

private val LexDarkScheme = darkColorScheme(
    primary = Color(0xFFF97316),
    onPrimary = Color.White,
    primaryContainer = Color(0xFF2D1B10),
    onPrimaryContainer = Color(0xFFFDBA74),
    secondary = Color(0xFF10B981),
    onSecondary = Color.White,
    secondaryContainer = Color(0xFF2D1B10),
    onSecondaryContainer = Color(0xFFFDBA74),
    tertiary = Color(0xFFFB923C),
    onTertiary = Color(0xFF1A0D02),
    tertiaryContainer = Color(0xFF281A10),
    onTertiaryContainer = Color(0xFFFED7AA),
    background = Color(0xFF0B0C10),
    onBackground = Color(0xFFF3F4F6),
    surface = Color(0xFF14161D),
    onSurface = Color(0xFFF3F4F6),
    surfaceVariant = Color(0xFF1D202A),
    onSurfaceVariant = Color(0xFF9CA3AF),
    surfaceContainerLowest = Color(0xFF0B0C10),
    surfaceContainerLow = Color(0xFF14161D),
    surfaceContainer = Color(0xFF181B23),
    surfaceContainerHigh = Color(0xFF1F232D),
    surfaceContainerHighest = Color(0xFF272C38),
    outline = Color(0xFF374151),
    outlineVariant = Color(0xFF262A36),
    error = Color(0xFFEF4444),
    onError = Color.White
)

private val GraphiteScheme = darkColorScheme(
    primary = Color(0xFFD97706),
    onPrimary = Color.White,
    primaryContainer = Color(0xFF292217),
    onPrimaryContainer = Color(0xFFFDE68A),
    secondary = Color(0xFF10B981),
    onSecondary = Color.White,
    secondaryContainer = Color(0xFF292217),
    onSecondaryContainer = Color(0xFFFDE68A),
    tertiary = Color(0xFFF59E0B),
    onTertiary = Color(0xFF1F1606),
    tertiaryContainer = Color(0xFF262118),
    onTertiaryContainer = Color(0xFFFEF3C7),
    background = Color(0xFF111317),
    onBackground = Color(0xFFF1F5F9),
    surface = Color(0xFF191C23),
    onSurface = Color(0xFFF1F5F9),
    surfaceVariant = Color(0xFF222630),
    onSurfaceVariant = Color(0xFF94A3B8),
    surfaceContainerLowest = Color(0xFF111317),
    surfaceContainerLow = Color(0xFF191C23),
    surfaceContainer = Color(0xFF1E222B),
    surfaceContainerHigh = Color(0xFF262B36),
    surfaceContainerHighest = Color(0xFF2E3442),
    outline = Color(0xFF3F4756),
    outlineVariant = Color(0xFF2D3340),
    error = Color(0xFFEF4444),
    onError = Color.White
)

private val LexTypography = Typography(
    headlineMedium = TextStyle(
        fontSize = 24.sp,
        fontWeight = FontWeight.Bold,
        letterSpacing = (-0.4).sp
    ),
    titleLarge = TextStyle(
        fontSize = 19.sp,
        fontWeight = FontWeight.Bold,
        letterSpacing = (-0.2).sp
    ),
    titleMedium = TextStyle(
        fontSize = 15.sp,
        fontWeight = FontWeight.SemiBold
    ),
    bodyMedium = TextStyle(
        fontSize = 14.sp,
        lineHeight = 20.sp
    ),
    labelLarge = TextStyle(
        fontSize = 13.sp,
        fontWeight = FontWeight.SemiBold
    )
)

@Composable
fun LexAlertsTheme(
    themeMode: ThemeMode,
    content: @Composable () -> Unit
) {
    val colorScheme = when (themeMode) {
        ThemeMode.LEX_LIGHT -> LexLightScheme
        ThemeMode.LEX_DARK -> LexDarkScheme
        ThemeMode.GRAPHITE -> GraphiteScheme
    }

    val extended = when (themeMode) {
        ThemeMode.LEX_LIGHT -> LexExtendedColors(
            heroStart = Color(0xFFEA580C),
            heroEnd = Color(0xFFC2410C),
            emerald = Color(0xFF059669),
            emeraldSoft = Color(0x16059669),
            warning = Color(0xFFD97706),
            warningSoft = Color(0x18D97706),
            cardBorder = Color(0xFFE5E7EB),
            mutedText = Color(0xFF6B7280),
            chipSelectedBg = Color(0xFFFFF1E6),
            chipSelectedText = Color(0xFF9A3412),
            isDarkSurface = false
        )
        ThemeMode.LEX_DARK -> LexExtendedColors(
            heroStart = Color(0xFFC2410C),
            heroEnd = Color(0xFF9A3412),
            emerald = Color(0xFF10B981),
            emeraldSoft = Color(0x2010B981),
            warning = Color(0xFFF59E0B),
            warningSoft = Color(0x20F59E0B),
            cardBorder = Color(0xFF262A36),
            mutedText = Color(0xFF9CA3AF),
            chipSelectedBg = Color(0xFF2D1B10),
            chipSelectedText = Color(0xFFFDBA74),
            isDarkSurface = true
        )
        ThemeMode.GRAPHITE -> LexExtendedColors(
            heroStart = Color(0xFF334155),
            heroEnd = Color(0xFF1E293B),
            emerald = Color(0xFF10B981),
            emeraldSoft = Color(0x2010B981),
            warning = Color(0xFFF59E0B),
            warningSoft = Color(0x20F59E0B),
            cardBorder = Color(0xFF2D3340),
            mutedText = Color(0xFF94A3B8),
            chipSelectedBg = Color(0xFF292217),
            chipSelectedText = Color(0xFFFDE68A),
            isDarkSurface = true
        )
    }

    CompositionLocalProvider(LocalLexColors provides extended) {
        MaterialTheme(
            colorScheme = colorScheme,
            typography = LexTypography,
            content = content
        )
    }
}
