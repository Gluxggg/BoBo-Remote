package com.bobo.remote.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

// Dot Screen warm archival paper & ink palette (#F3EFE6 / #E8E2D4 / #3A3A3A / #2B2B2B / #1A1A1A)
val BoBoBlue = Color(0xFF1A1A1A)
val BoBoBlueDark = Color(0xFF2B2B2B)
val BoBoSurfaceBg = Color(0xFFF3EFE6)
val BoBoCardWhite = Color(0xFFFAF7F0)
val BoBoInkDark = Color(0xFF1A1A1A)
val BoBoInkMuted = Color(0xFF7D766A)
val BoBoSuccess = Color(0xFF266347)
val BoBoWarning = Color(0xFF9A5B13)
val BoBoDanger = Color(0xFFA63429)

private val BoBoLightColors = lightColorScheme(
    primary = BoBoBlue,
    onPrimary = Color(0xFFF3EFE6),
    primaryContainer = Color(0xFFE8E2D4),
    onPrimaryContainer = Color(0xFF1A1A1A),
    secondary = Color(0xFF3A3A3A),
    onSecondary = Color(0xFFF3EFE6),
    background = BoBoSurfaceBg,
    onBackground = BoBoInkDark,
    surface = BoBoCardWhite,
    onSurface = BoBoInkDark,
    surfaceVariant = Color(0xFFE8E2D4),
    onSurfaceVariant = BoBoInkMuted,
    outline = Color(0xFFDDD5C5),
    error = BoBoDanger
)

@Composable
fun BoBoTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = BoBoLightColors,
        content = content
    )
}
