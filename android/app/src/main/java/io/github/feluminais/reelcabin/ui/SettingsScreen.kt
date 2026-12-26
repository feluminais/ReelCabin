package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.RadioButtonDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.external.ExternalPlayer
import io.github.feluminais.reelcabin.library.AccountProfile
import io.github.feluminais.reelcabin.library.AppTheme
import io.github.feluminais.reelcabin.library.Gestures
import io.github.feluminais.reelcabin.library.PlaybackSettingsActions
import io.github.feluminais.reelcabin.library.PlayerChoice
import io.github.feluminais.reelcabin.library.RenameError
import io.github.feluminais.reelcabin.library.SettingsState
import io.github.feluminais.reelcabin.player.QualityPick
import io.github.feluminais.reelcabin.player.QualitySettings
import io.github.feluminais.reelcabin.ui.library.ConnectionStatus
import io.github.feluminais.reelcabin.ui.library.TabBar
import io.github.feluminais.reelcabin.ui.library.WatchingStatus
import io.github.feluminais.reelcabin.ui.player.canFloatOnHome
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinModeChip
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSwitch
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.theme.ThemeTile
import io.github.feluminais.reelcabin.ui.theme.reelCabinFieldColors
import java.text.DecimalFormat

/**
 * Settings: display theme, player choice, track defaults, playback gestures, server/account info, Sign out,
 * Share log and the credits.
 */
@Composable
public fun SettingsScreen(
    state: SettingsState,
    snackbars: SnackbarHostState,
    onPlayerChange: (PlayerChoice) -> Unit,
    onAnotherPlayerPick: (ExternalPlayer) -> Unit,
    onPickerDismiss: () -> Unit,
    onSignOut: () -> Unit,
    modifier: Modifier = Modifier,
    onThemeChange: (AppTheme) -> Unit = {},
    onRenameStart: () -> Unit = {},
    renameInput: String = "",
    onRenameChange: (String) -> Unit = {},
    onRenameSave: () -> Unit = {},
    onRenameDismiss: () -> Unit = {},
    playback: PlaybackSettingsActions = PlaybackSettingsActions(),
    onShareLog: () -> Unit = {},
    status: ConnectionStatus? = null,
    watching: WatchingStatus? = null,
) {
    var confirming by rememberSaveable { mutableStateOf(false) }
    var pickingTheme by rememberSaveable { mutableStateOf(false) }

    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = { TabBar(stringResource(R.string.tab_settings), status = status, watching = watching) },
        snackbarHost = { SnackbarHost(snackbars) },
    ) { padding ->
        Column(
            Modifier
                .fillMaxSize()
                .padding(padding)
                .consumeWindowInsets(padding)
                .verticalScroll(rememberScrollState())
                .padding(bottom = 24.dp),
        ) {
            DisplaySection(state.theme, onOpenTheme = { pickingTheme = true })
            SectionRule()
            PlayerSection(state, onPlayerChange)
            SectionRule()
            if (state.player != PlayerChoice.AnotherPlayer) {
                Heading(stringResource(R.string.settings_track_defaults))
                TrackDefaults(state.tracks, playback)
                SectionRule()
            }
            PlaybackSection(state.gestures, state.quality, playback)
            SectionRule()
            AccountSection(state, onRenameClick = onRenameStart, onSignOutClick = { confirming = true })
            SectionRule()
            Heading(stringResource(R.string.settings_log))
            ActionRow(stringResource(R.string.settings_share_log), stringResource(R.string.settings_share_log_detail), onShareLog)
            SectionRule()
            Credits()
        }

        if (pickingTheme) {
            ThemePickerDialog(
                current = state.theme,
                onPick = { picked ->
                    pickingTheme = false
                    onThemeChange(picked)
                },
                onDismiss = { pickingTheme = false },
            )
        }

        state.picking?.let { players ->
            PlayerPicker(players, builtIn = false, onPick = { it?.let(onAnotherPlayerPick) }, onDismiss = onPickerDismiss)
        }

        if (state.renaming) {
            RenameDialog(
                state = state,
                input = renameInput,
                onChange = onRenameChange,
                onSave = onRenameSave,
                onDismiss = onRenameDismiss,
            )
        }

        if (confirming) {
            SignOutDialog(
                state,
                onConfirm = {
                    confirming = false
                    onSignOut()
                },
                onDismiss = { confirming = false },
            )
        }
    }
}

@Composable
private fun DisplaySection(theme: AppTheme, onOpenTheme: () -> Unit, modifier: Modifier = Modifier) {
    Column(modifier) {
        Heading(stringResource(R.string.settings_display))
        Row(
            Modifier
                .fillMaxWidth()
                .clickable(onClick = onOpenTheme)
                .padding(horizontal = 16.dp, vertical = 12.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(stringResource(R.string.settings_theme), style = MaterialTheme.typography.bodyLarge)
                Text(themeLabel(theme), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            ThemeTile(theme, size = 24.dp)
            Icon(
                ReelCabinIcons.ChevronRight,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.size(18.dp),
            )
        }
    }
}

@Composable
private fun ThemePickerDialog(current: AppTheme, onPick: (AppTheme) -> Unit, onDismiss: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    Dialog(onDismissRequest = onDismiss) {
        Surface(
            shape = MaterialTheme.shapes.large,
            color = colors.surfaceContainer,
            border = BorderStroke(1.dp, colors.outlineVariant),
        ) {
            Column(Modifier.fillMaxWidth().padding(vertical = 16.dp)) {
                Text(
                    stringResource(R.string.settings_theme),
                    style = MaterialTheme.typography.titleMedium,
                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp),
                )
                Column(
                    Modifier.selectableGroup().padding(horizontal = 10.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(2.dp),
                ) {
                    AppTheme.entries.forEach { option ->
                        ThemeOptionRow(option, selected = option == current, onClick = { onPick(option) })
                    }
                }
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp), horizontalArrangement = Arrangement.End) {
                    ReelCabinTextLink(onClick = onDismiss) { Text(stringResource(R.string.settings_cancel)) }
                }
            }
        }
    }
}

@Composable
private fun ThemeOptionRow(theme: AppTheme, selected: Boolean, onClick: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    Row(
        Modifier
            .fillMaxWidth()
            .clip(MaterialTheme.shapes.small)
            .background(if (selected) colors.surfaceContainerHighest else Color.Transparent)
            .selectable(selected = selected, role = Role.RadioButton, onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 10.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier
                .width(3.dp)
                .height(18.dp)
                .clip(RoundedCornerShape(2.dp))
                .background(if (selected) colors.tertiary else Color.Transparent),
        )
        ThemeTile(theme, size = 22.dp)
        Text(
            themeLabel(theme),
            style = MaterialTheme.typography.bodyLarge,
            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
            modifier = Modifier.weight(1f),
        )
    }
}

@Composable
private fun themeLabel(theme: AppTheme): String = when (theme) {
    AppTheme.Default -> stringResource(
        if (isSystemInDarkTheme()) R.string.settings_theme_default_dark else R.string.settings_theme_default_light,
    )
    AppTheme.Light -> stringResource(R.string.settings_theme_light)
    AppTheme.Dark -> stringResource(R.string.settings_theme_dark)
    AppTheme.StarPlatinum -> stringResource(R.string.settings_theme_star_platinum)
    AppTheme.PurpleHaze -> stringResource(R.string.settings_theme_purple_haze)
    AppTheme.HierophantGreen -> stringResource(R.string.settings_theme_hierophant_green)
}

@Composable
private fun PlayerSection(state: SettingsState, onPlayerChange: (PlayerChoice) -> Unit, modifier: Modifier = Modifier) {
    Column(modifier) {
        Heading(stringResource(R.string.settings_player))
        Column(Modifier.selectableGroup().padding(horizontal = 8.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            PlayerChoice.entries.forEach { choice ->
                PlayerOption(
                    choice,
                    selected = choice == state.player,
                    detail = when (choice) {
                        PlayerChoice.BuiltIn -> stringResource(R.string.settings_player_built_in_detail)
                        PlayerChoice.AnotherPlayer -> state.anotherPlayer
                        PlayerChoice.Ask -> null
                    },
                    onClick = { onPlayerChange(choice) },
                )
            }
        }
    }
}

@Composable
private fun AccountSection(
    state: SettingsState,
    onRenameClick: () -> Unit,
    onSignOutClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Column(modifier) {
        Heading(stringResource(R.string.settings_account))
        Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            KeyValueRow(stringResource(R.string.settings_server), state.serverName)
            if (state.address.isNotBlank()) KeyValueRow(stringResource(R.string.settings_server_address), state.address)
            KeyValueRow(stringResource(R.string.settings_signed_in_as), state.accountName)
            state.pendingAccountName?.let { pending ->
                Text(
                    stringResource(R.string.settings_rename_pending, pending),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            FlowRow(
                Modifier.padding(top = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                ReelCabinSecondaryButton(onClick = onRenameClick, enabled = !state.signingOut) {
                    Text(stringResource(R.string.settings_change_name))
                }
                ReelCabinSecondaryButton(onClick = onSignOutClick, enabled = !state.signingOut, danger = true) {
                    Text(stringResource(R.string.settings_sign_out))
                }
            }
        }
    }
}

@Composable
private fun RenameDialog(
    state: SettingsState,
    input: String,
    onChange: (String) -> Unit,
    onSave: () -> Unit,
    onDismiss: () -> Unit,
) {
    val errorText = when (state.renameError) {
        RenameError.Empty -> stringResource(R.string.settings_rename_empty)
        RenameError.TooLong -> pluralStringResource(
            R.plurals.settings_rename_too_long,
            AccountProfile.MAX_NAME_LENGTH,
            AccountProfile.MAX_NAME_LENGTH,
        )
        RenameError.Taken -> stringResource(R.string.settings_rename_taken)
        RenameError.Invalid -> stringResource(R.string.settings_rename_invalid)
        null -> null
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = { Text(stringResource(R.string.settings_rename_title), style = MaterialTheme.typography.titleMedium) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = input,
                    onValueChange = onChange,
                    label = { Text(stringResource(R.string.settings_rename_label)) },
                    singleLine = true,
                    enabled = !state.savingName,
                    isError = errorText != null,
                    colors = reelCabinFieldColors(),
                    modifier = Modifier.fillMaxWidth(),
                )
                if (errorText != null) {
                    Text(
                        errorText,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
            }
        },
        confirmButton = {
            ReelCabinTextLink(onClick = onSave, enabled = !state.savingName) {
                Text(stringResource(if (state.savingName) R.string.settings_rename_saving else R.string.settings_rename_save))
            }
        },
        dismissButton = {
            ReelCabinTextLink(onClick = onDismiss, enabled = !state.savingName) {
                Text(stringResource(R.string.settings_cancel))
            }
        },
    )
}

@Composable
private fun KeyValueRow(label: String, value: String) {
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(16.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(
            label,
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.width(104.dp),
        )
        Text(
            value,
            style = MaterialTheme.typography.bodyLarge,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.weight(1f),
        )
    }
}

/** Asks before signing out. With downloads on the phone, the question says they go too. */
@Composable
private fun SignOutDialog(state: SettingsState, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    val question = if (state.hasDownloads) {
        stringResource(R.string.settings_sign_out_downloads_question)
    } else {
        stringResource(R.string.settings_sign_out_question, state.serverName)
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = { Text(question, style = MaterialTheme.typography.titleMedium) },
        confirmButton = {
            ReelCabinTextLink(onClick = onConfirm, danger = true) {
                Text(stringResource(if (state.hasDownloads) R.string.settings_sign_out_downloads else R.string.settings_sign_out))
            }
        },
        dismissButton = {
            ReelCabinTextLink(onClick = onDismiss) { Text(stringResource(R.string.settings_cancel)) }
        },
    )
}

/** [detail], under the choice: why to pick it, or the name of the app it uses. */
@Composable
private fun PlayerOption(choice: PlayerChoice, selected: Boolean, detail: String?, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    val label = when (choice) {
        PlayerChoice.BuiltIn -> R.string.settings_player_built_in
        PlayerChoice.AnotherPlayer -> R.string.settings_player_another
        PlayerChoice.Ask -> R.string.settings_player_ask
    }
    Row(
        modifier
            .fillMaxWidth()
            .clip(MaterialTheme.shapes.small)
            .background(if (selected) colors.surfaceContainerHighest else Color.Transparent)
            .selectable(selected = selected, role = Role.RadioButton, onClick = onClick)
            .padding(horizontal = 8.dp, vertical = 10.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(
            selected = selected,
            onClick = null,
            colors = RadioButtonDefaults.colors(selectedColor = colors.primary, unselectedColor = colors.onSurfaceVariant),
        )
        Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                stringResource(label),
                style = MaterialTheme.typography.bodyLarge,
                fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
            )
            detail?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant) }
        }
    }
}

@Composable
private fun PlaybackSection(
    gestures: Gestures,
    quality: QualitySettings,
    actions: PlaybackSettingsActions,
    modifier: Modifier = Modifier,
) {
    Column(modifier) {
        Heading(stringResource(R.string.settings_playback))
        SkipChoice(gestures.skipSeconds, actions.onSkipChange)
        HoldSpeedChoice(gestures.holdSpeed, actions.onHoldSpeedChange)
        SwitchRow(stringResource(R.string.settings_swipes), checked = gestures.swipes, onChange = actions.onSwipesChange) {
            SwipeSketch(on = gestures.swipes, description = stringResource(R.string.settings_swipes_detail))
        }
        SwitchRow(
            stringResource(R.string.settings_horizontal_seek),
            checked = gestures.horizontalSeek,
            onChange = actions.onHorizontalSeekChange,
        ) {
            Text(
                stringResource(R.string.settings_horizontal_seek_detail),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        SwitchRow(
            stringResource(R.string.settings_chapters),
            checked = gestures.chapters,
            onChange = actions.onChaptersChange,
        ) {
            Text(
                stringResource(R.string.settings_chapters_detail),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        SwitchRow(
            stringResource(R.string.settings_end_skips_credits),
            checked = gestures.endSkipsCredits,
            onChange = actions.onEndSkipsCreditsChange,
        )
        SwitchRow(
            stringResource(R.string.settings_volume_boost),
            checked = gestures.volumeBoost,
            onChange = actions.onVolumeBoostChange,
        ) {
            Text(
                stringResource(R.string.settings_volume_boost_detail),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        QualityDefaults(quality, actions)
        if (canFloatOnHome(LocalContext.current)) {
            SwitchRow(
                stringResource(R.string.settings_float_on_home),
                checked = gestures.floatOnHome,
                onChange = actions.onFloatOnHomeChange,
            )
        }
        SwitchRow(
            stringResource(R.string.settings_chat_bubbles),
            checked = gestures.chatBubbles,
            onChange = actions.onChatBubblesChange,
        ) {
            Text(
                stringResource(R.string.settings_chat_bubbles_detail),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

/** The switch for the player's quality button, and under it what films start at while it is on. */
@Composable
private fun QualityDefaults(quality: QualitySettings, actions: PlaybackSettingsActions, modifier: Modifier = Modifier) {
    Column(modifier) {
        SwitchRow(stringResource(R.string.settings_quality), checked = quality.shown, onChange = actions.onQualityShownChange) {
            Text(
                stringResource(R.string.settings_quality_detail),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        if (quality.shown) {
            QualityChoice(stringResource(R.string.settings_quality_at_home), quality.atHome, actions.onQualityAtHomeChange)
            QualityChoice(stringResource(R.string.settings_quality_away), quality.away, actions.onQualityAwayChange)
        }
    }
}

/** [title] over one boxed tab per quality. */
@Composable
private fun QualityChoice(title: String, pick: String, onChange: (String) -> Unit, modifier: Modifier = Modifier) {
    Column(modifier.padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(title, style = MaterialTheme.typography.bodyLarge)
        FlowRow(
            Modifier.selectableGroup(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            QualityPick.DEFAULTS.forEach { choice ->
                val label = when (choice) {
                    QualityPick.AUTO -> stringResource(R.string.player_quality_auto)
                    QualityPick.ORIGINAL -> stringResource(R.string.player_quality_original)
                    // The id of a lower quality is its name.
                    else -> choice
                }
                ReelCabinModeChip(label, selected = choice == pick, onClick = { onChange(choice) })
            }
        }
    }
}

/** "Double-tap skip" over one boxed tab per length. */
@Composable
private fun SkipChoice(seconds: Int, onChange: (Int) -> Unit, modifier: Modifier = Modifier) {
    Column(modifier.padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(stringResource(R.string.settings_skip), style = MaterialTheme.typography.bodyLarge)
        Row(Modifier.selectableGroup(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Gestures.SKIP_CHOICES.forEach { choice ->
                ReelCabinModeChip(
                    label = stringResource(R.string.settings_skip_seconds, choice),
                    selected = choice == seconds,
                    onClick = { onChange(choice) },
                )
            }
        }
    }
}

/** "Hold-to-speed" over one boxed tab per speed. */
@Composable
private fun HoldSpeedChoice(speed: Double, onChange: (Double) -> Unit, modifier: Modifier = Modifier) {
    val format = DecimalFormat("0.##")
    Column(modifier.padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(stringResource(R.string.settings_hold_speed), style = MaterialTheme.typography.bodyLarge)
        FlowRow(
            Modifier.selectableGroup(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Gestures.HOLD_SPEED_CHOICES.forEach { choice ->
                ReelCabinModeChip(
                    label = stringResource(R.string.player_speed_value, format.format(choice)),
                    selected = choice == speed,
                    onClick = { onChange(choice) },
                )
            }
        }
    }
}

/** Where posters, ratings and descriptions come from, in the words TMDB and IMDb ask for. */
@Composable
internal fun Credits(modifier: Modifier = Modifier) {
    Column(modifier) {
        Heading(stringResource(R.string.credits))
        Column(Modifier.padding(horizontal = 16.dp, vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Image(painterResource(R.drawable.tmdb_logo), contentDescription = stringResource(R.string.credits_tmdb_logo))
            for (credit in listOf(R.string.credits_tmdb, R.string.credits_imdb, R.string.credits_wikipedia)) {
                Text(
                    stringResource(credit),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}

/** A switch named by [title], with [content] under the name and the switch centred beside it. */
@Composable
private fun SwitchRow(
    title: String,
    checked: Boolean,
    onChange: (Boolean) -> Unit,
    modifier: Modifier = Modifier,
    content: (@Composable () -> Unit)? = null,
) {
    Column(
        modifier
            .fillMaxWidth()
            .toggleable(value = checked, role = Role.Switch, onValueChange = onChange)
            .padding(horizontal = 16.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        val name = @Composable { Text(title, style = MaterialTheme.typography.bodyLarge) }
        if (content != null) name()
        Row(horizontalArrangement = Arrangement.spacedBy(16.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.weight(1f)) { (content ?: name)() }
            ReelCabinSwitch(checked = checked, onCheckedChange = null)
        }
    }
}

/** A row that does [onClick], named by [title] with [detail] under it. */
@Composable
internal fun ActionRow(title: String, detail: String, onClick: () -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 12.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(title, style = MaterialTheme.typography.bodyLarge)
            Text(detail, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Icon(
            ReelCabinIcons.ChevronRight,
            contentDescription = null,
            tint = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.size(18.dp),
        )
    }
}

@Composable
private fun Heading(text: String, modifier: Modifier = Modifier) {
    Text(
        text,
        style = MaterialTheme.typography.titleMedium,
        color = MaterialTheme.colorScheme.onSurface,
        modifier = modifier.padding(start = 16.dp, end = 16.dp, top = 16.dp, bottom = 8.dp),
    )
}

@Composable
private fun SectionRule(modifier: Modifier = Modifier) {
    ReelCabinRule(modifier.padding(start = 16.dp, end = 16.dp, top = 16.dp))
}
