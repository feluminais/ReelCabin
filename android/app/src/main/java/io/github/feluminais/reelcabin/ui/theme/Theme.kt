package io.github.feluminais.reelcabin.ui.theme

import android.app.Activity
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.WindowCompat
import io.github.feluminais.reelcabin.library.AppTheme

// Palettes kept in step with src/ReelCabin.Desktop/App.axaml.
// ColorScheme mapping:
// - background / surface -> PageBrush
// - surfaceContainerLowest -> FieldBrush
// - surfaceContainerLow -> SidebarBrush / StripBrush
// - surfaceContainer -> PanelBrush
// - surfaceContainerHigh -> ButtonBackground / HoverBrush
// - surfaceContainerHighest / primaryContainer -> SelectedNavBrush
// - primary / onPrimary -> AccentBrush / OnAccentBrush
// - secondary -> LinkTextBrush
// - tertiary -> NavIndicatorBrush
// - outline / outlineVariant -> ButtonBorderBrush / DividerBrush
// - surfaceVariant -> PosterPlaceholderBrush
// - folder, below -> FolderBrush

internal val LightColors: ColorScheme = lightColorScheme(
    primary = Color(0xFF165EB5),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFFD5E5FA),
    onPrimaryContainer = Color(0xFF202731),
    secondary = Color(0xFF104988),
    onSecondary = Color(0xFFFFFFFF),
    secondaryContainer = Color(0xFFE3E8EF),
    onSecondaryContainer = Color(0xFF202731),
    tertiary = Color(0xFF165EB5),
    onTertiary = Color(0xFFFFFFFF),
    background = Color(0xFFF7F8FA),
    onBackground = Color(0xFF202731),
    surface = Color(0xFFF7F8FA),
    onSurface = Color(0xFF202731),
    surfaceVariant = Color(0xFFD5E5FA),
    onSurfaceVariant = Color(0xFF505C6B),
    surfaceContainerLowest = Color(0xFFFFFFFF),
    surfaceContainerLow = Color(0xFFEDF0F4),
    surfaceContainer = Color(0xFFFFFFFF),
    surfaceContainerHigh = Color(0xFFF1F4F8),
    surfaceContainerHighest = Color(0xFFD5E5FA),
    outline = Color(0xFFC1CBD7),
    outlineVariant = Color(0xFFD6DBE2),
    error = Color(0xFFB3261E),
    onError = Color(0xFFFFFFFF),
    errorContainer = Color(0xFFFBE4E2),
    onErrorContainer = Color(0xFF7D1A14),
    scrim = Color(0xFF000000),
)

internal val DarkColors: ColorScheme = darkColorScheme(
    primary = Color(0xFF196BC8),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFF293F58),
    onPrimaryContainer = Color(0xFFF2F5F9),
    secondary = Color(0xFF91C6FF),
    onSecondary = Color(0xFF171A20),
    secondaryContainer = Color(0xFF343C47),
    onSecondaryContainer = Color(0xFFF2F5F9),
    tertiary = Color(0xFF91C6FF),
    onTertiary = Color(0xFF171A20),
    background = Color(0xFF171A20),
    onBackground = Color(0xFFF2F5F9),
    surface = Color(0xFF171A20),
    onSurface = Color(0xFFF2F5F9),
    surfaceVariant = Color(0xFF293F58),
    onSurfaceVariant = Color(0xFFB7C2D1),
    surfaceContainerLowest = Color(0xFF1B2027),
    surfaceContainerLow = Color(0xFF1C2026),
    surfaceContainer = Color(0xFF252A32),
    surfaceContainerHigh = Color(0xFF303741),
    surfaceContainerHighest = Color(0xFF293F58),
    outline = Color(0xFF505D6E),
    outlineVariant = Color(0xFF39414C),
    error = Color(0xFFFFA496),
    onError = Color(0xFF171A20),
    errorContainer = Color(0xFF47201C),
    onErrorContainer = Color(0xFFFFD8D2),
    scrim = Color(0xFF000000),
)

internal val StarPlatinumColors: ColorScheme = darkColorScheme(
    primary = Color(0xFF4A5EE8),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFF283378),
    onPrimaryContainer = Color(0xFFEEF0FF),
    secondary = Color(0xFFA3B1FF),
    onSecondary = Color(0xFF0D1024),
    secondaryContainer = Color(0xFF1F2550),
    onSecondaryContainer = Color(0xFFEEF0FF),
    tertiary = Color(0xFFF2C230),
    onTertiary = Color(0xFF0D1024),
    background = Color(0xFF0D1024),
    onBackground = Color(0xFFEEF0FF),
    surface = Color(0xFF0D1024),
    onSurface = Color(0xFFEEF0FF),
    surfaceVariant = Color(0xFF283378),
    onSurfaceVariant = Color(0xFFB3BAE6),
    surfaceContainerLowest = Color(0xFF10132B),
    surfaceContainerLow = Color(0xFF121631),
    surfaceContainer = Color(0xFF191E3E),
    surfaceContainerHigh = Color(0xFF222850),
    surfaceContainerHighest = Color(0xFF283378),
    outline = Color(0xFF3A4380),
    outlineVariant = Color(0xFF2A3160),
    error = Color(0xFFFF7B72),
    onError = Color(0xFF0D1024),
    errorContainer = Color(0xFF4A1B1D),
    onErrorContainer = Color(0xFFFFD6D3),
    scrim = Color(0xFF000000),
)

internal val PurpleHazeColors: ColorScheme = darkColorScheme(
    primary = Color(0xFF9B3DFF),
    onPrimary = Color(0xFFFFFFFF),
    primaryContainer = Color(0xFF1C1030),
    onPrimaryContainer = Color(0xFFF6F0FF),
    secondary = Color(0xFFC59BFF),
    onSecondary = Color(0xFF000000),
    secondaryContainer = Color(0xFF140B22),
    onSecondaryContainer = Color(0xFFF6F0FF),
    tertiary = Color(0xFF9B3DFF),
    onTertiary = Color(0xFFFFFFFF),
    background = Color(0xFF000000),
    onBackground = Color(0xFFF6F0FF),
    surface = Color(0xFF000000),
    onSurface = Color(0xFFF6F0FF),
    surfaceVariant = Color(0xFF1C1030),
    onSurfaceVariant = Color(0xFFA99BC4),
    surfaceContainerLowest = Color(0xFF0A0612),
    surfaceContainerLow = Color(0xFF050208),
    surfaceContainer = Color(0xFF0E0818),
    surfaceContainerHigh = Color(0xFF1A1028),
    surfaceContainerHighest = Color(0xFF1C1030),
    outline = Color(0xFF3A2A58),
    outlineVariant = Color(0xFF251840),
    error = Color(0xFFFF8F80),
    onError = Color(0xFF000000),
    errorContainer = Color(0xFF471B18),
    onErrorContainer = Color(0xFFFFDAD5),
    scrim = Color(0xFF000000),
)

internal val HierophantGreenColors: ColorScheme = darkColorScheme(
    primary = Color(0xFF8EC07C),
    onPrimary = Color(0xFF1D2021),
    primaryContainer = Color(0xFF46403C),
    onPrimaryContainer = Color(0xFFEBDBB2),
    secondary = Color(0xFF8EC07C),
    onSecondary = Color(0xFF1D2021),
    secondaryContainer = Color(0xFF3C3836),
    onSecondaryContainer = Color(0xFFEBDBB2),
    tertiary = Color(0xFF8EC07C),
    onTertiary = Color(0xFF1D2021),
    background = Color(0xFF1D2021),
    onBackground = Color(0xFFEBDBB2),
    surface = Color(0xFF1D2021),
    onSurface = Color(0xFFEBDBB2),
    surfaceVariant = Color(0xFF3C3836),
    onSurfaceVariant = Color(0xFFBDAE93),
    surfaceContainerLowest = Color(0xFF1D2021),
    surfaceContainerLow = Color(0xFF282828),
    surfaceContainer = Color(0xFF32302F),
    surfaceContainerHigh = Color(0xFF3C3836),
    surfaceContainerHighest = Color(0xFF46403C),
    outline = Color(0xFF665C54),
    outlineVariant = Color(0xFF3C3836),
    error = Color(0xFFFF9A3C),
    onError = Color(0xFF1D2021),
    errorContainer = Color(0xFF4B2810),
    onErrorContainer = Color(0xFFFFDEC2),
    scrim = Color(0xFF000000),
)

/** A collection's folder without a color of its own. A Material scheme has no role for it, so each palette is known by its page. */
internal val ColorScheme.folder: Color
    get() = when (background) {
        LightColors.background -> Color(0xFFB6C8DD)
        DarkColors.background -> Color(0xFF405670)
        StarPlatinumColors.background -> Color(0xFF36428A)
        PurpleHazeColors.background -> Color(0xFF2E1F4D)
        HierophantGreenColors.background -> Color(0xFF504945)
        else -> surfaceContainerHighest
    }

// Shape radii kept in step with App.axaml: controls 6 dp, panels 10 dp, overlays 12 dp.
internal val ReelCabinShapes: Shapes = Shapes(
    extraSmall = RoundedCornerShape(4.dp),
    small = RoundedCornerShape(6.dp),
    medium = RoundedCornerShape(10.dp),
    large = RoundedCornerShape(12.dp),
    extraLarge = RoundedCornerShape(12.dp),
)

internal val ReelCabinTypography: Typography = Typography(
    headlineSmall = TextStyle(
        fontWeight = FontWeight.SemiBold,
        fontSize = 24.sp,
        lineHeight = 30.sp,
        letterSpacing = (-0.2).sp,
    ),
    titleLarge = TextStyle(
        fontWeight = FontWeight.SemiBold,
        fontSize = 21.sp,
        lineHeight = 27.sp,
        letterSpacing = (-0.1).sp,
    ),
    titleMedium = TextStyle(
        fontWeight = FontWeight.SemiBold,
        fontSize = 17.sp,
        lineHeight = 22.sp,
    ),
    titleSmall = TextStyle(
        fontWeight = FontWeight.SemiBold,
        fontSize = 14.sp,
        lineHeight = 20.sp,
    ),
    bodyLarge = TextStyle(
        fontWeight = FontWeight.Normal,
        fontSize = 15.sp,
        lineHeight = 21.sp,
    ),
    bodyMedium = TextStyle(
        fontWeight = FontWeight.Normal,
        fontSize = 14.sp,
        lineHeight = 20.sp,
    ),
    bodySmall = TextStyle(
        fontWeight = FontWeight.Normal,
        fontSize = 12.sp,
        lineHeight = 16.sp,
    ),
    labelLarge = TextStyle(
        fontWeight = FontWeight.SemiBold,
        fontSize = 14.sp,
        lineHeight = 18.sp,
    ),
    labelMedium = TextStyle(
        fontWeight = FontWeight.Medium,
        fontSize = 12.sp,
        lineHeight = 16.sp,
    ),
    labelSmall = TextStyle(
        fontWeight = FontWeight.Medium,
        fontSize = 11.sp,
        lineHeight = 14.sp,
    ),
)

/** Four color bands (page, panel, accent, highlight) used to draw a theme's tile in Settings. */
internal data class ThemeSwatch(val page: Color, val panel: Color, val accent: Color, val highlight: Color)

internal fun themeSwatchOf(scheme: ColorScheme): ThemeSwatch {
    val highlight = when {
        scheme.tertiary != scheme.primary -> scheme.tertiary
        scheme.secondary != scheme.primary -> scheme.secondary
        else -> scheme.onSurface
    }
    return ThemeSwatch(scheme.background, scheme.surfaceContainer, scheme.primary, highlight)
}

internal fun colorSchemeFor(theme: AppTheme, systemDark: Boolean): ColorScheme = when (theme) {
    AppTheme.Default -> if (systemDark) DarkColors else LightColors
    AppTheme.Light -> LightColors
    AppTheme.Dark -> DarkColors
    AppTheme.StarPlatinum -> StarPlatinumColors
    AppTheme.PurpleHaze -> PurpleHazeColors
    AppTheme.HierophantGreen -> HierophantGreenColors
}

/** ReelCabin's theme, following [theme] (and the phone's dark mode when [AppTheme.Default]). */
@Composable
public fun ReelCabinTheme(theme: AppTheme = AppTheme.Default, content: @Composable () -> Unit) {
    val systemDark = isSystemInDarkTheme()
    val colors = colorSchemeFor(theme, systemDark)
    val isLight = colors.background.luminance() > LIGHT_LUMINANCE
    val view = LocalView.current
    if (!view.isInEditMode) {
        SideEffect {
            val window = (view.context as? Activity)?.window ?: return@SideEffect
            val controller = WindowCompat.getInsetsController(window, view)
            controller.isAppearanceLightStatusBars = isLight
            controller.isAppearanceLightNavigationBars = isLight
        }
    }
    MaterialTheme(
        colorScheme = colors,
        shapes = ReelCabinShapes,
        typography = ReelCabinTypography,
        content = content,
    )
}

/**
 * Keeps the player's controls dark over a film: retains the active named dark palette (Star Platinum, Purple Haze,
 * Hierophant Green, Dark) and substitutes ReelCabin Dark when the app is in Light mode.
 */
@Composable
public fun PlayerTheme(content: @Composable () -> Unit) {
    val current = MaterialTheme.colorScheme
    val colors = if (current.background.luminance() > LIGHT_LUMINANCE) DarkColors else current
    MaterialTheme(
        colorScheme = colors,
        shapes = ReelCabinShapes,
        typography = ReelCabinTypography,
        content = content,
    )
}

private const val LIGHT_LUMINANCE = 0.5f
