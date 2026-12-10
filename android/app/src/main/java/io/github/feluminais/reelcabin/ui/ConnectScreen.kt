package io.github.feluminais.reelcabin.ui

import android.content.Context
import android.content.Intent
import android.provider.Settings
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.connect.AndroidLocalNetwork
import io.github.feluminais.reelcabin.connect.ConnectEvent
import io.github.feluminais.reelcabin.connect.ConnectHandoff
import io.github.feluminais.reelcabin.connect.ConnectMessage
import io.github.feluminais.reelcabin.connect.ConnectStep
import io.github.feluminais.reelcabin.connect.ConnectViewModel
import io.github.feluminais.reelcabin.connect.Form
import io.github.feluminais.reelcabin.connect.FoundServer
import io.github.feluminais.reelcabin.connect.HandoffPhase
import io.github.feluminais.reelcabin.connect.Nearby
import io.github.feluminais.reelcabin.connect.Notice
import io.github.feluminais.reelcabin.ui.connect.InviteSection
import io.github.feluminais.reelcabin.ui.connect.NearbySection
import io.github.feluminais.reelcabin.ui.connect.NoticeView
import io.github.feluminais.reelcabin.ui.connect.noticeText
import io.github.feluminais.reelcabin.ui.theme.FocusClearContainer
import io.github.feluminais.reelcabin.ui.theme.ReelCabinButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinMark
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.theme.WellShape
import io.github.feluminais.reelcabin.ui.theme.reelCabinFieldColors
import kotlinx.coroutines.flow.onSubscription

/** Joining a library: a nearby server and its code, or an invite. Then a password. */
// An invite is always a QR code, so the scanner looks for nothing else.
private val ScanQrOnly = GmsBarcodeScannerOptions.Builder()
    .setBarcodeFormats(Barcode.FORMAT_QR_CODE)
    .build()

/** Visual stage of the Connect flow, including the brief confirmation beat after scanning or submitting an invite. */
private enum class VisualStage(val order: Int) {
    Loading(0),
    Start(1),
    Code(2),
    Handoff(3),
    NewPassword(4),
    KnownPassword(4),
}

internal data class ConnectUiState(
    val step: ConnectStep,
    val nearby: Nearby,
    val form: Form,
    val busy: Boolean,
    val notice: Notice?,
    val serverName: String?,
    val handoff: ConnectHandoff?,
)

internal class ConnectCallbacks(
    val onPick: (FoundServer) -> Unit = {},
    val onSearch: () -> Unit = {},
    val onInviteChange: (String) -> Unit = {},
    val onScan: () -> Unit = {},
    val onCodeChange: (String) -> Unit = {},
    val onPasswordChange: (String) -> Unit = {},
    val onRepeatChange: (String) -> Unit = {},
    val onContinue: () -> Unit = {},
    val onBack: () -> Unit = {},
    val onDeleteDownloads: () -> Unit = {},
    val onOpenSettings: () -> Unit = {},
)

@Composable
public fun ConnectScreen(viewModel: ConnectViewModel, modifier: Modifier = Modifier) {
    val step by viewModel.step.collectAsStateWithLifecycle()
    val nearby by viewModel.nearby.collectAsStateWithLifecycle()
    val form by viewModel.form.collectAsStateWithLifecycle()
    val busy by viewModel.busy.collectAsStateWithLifecycle()
    val notice by viewModel.notice.collectAsStateWithLifecycle()
    val serverName by viewModel.serverName.collectAsStateWithLifecycle()
    val handoff by viewModel.handoff.collectAsStateWithLifecycle()

    val context = LocalContext.current
    val haptic = LocalHapticFeedback.current
    val askLocalNetwork = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        viewModel.onLocalNetworkAnswer(granted)
    }
    LaunchedEffect(viewModel) {
        // Opened once listening, so the first ask can't be sent before anyone hears it.
        viewModel.events.onSubscription { viewModel.onOpened() }.collect { event ->
            when (event) {
                ConnectEvent.AskLocalNetwork -> askLocalNetwork.launch(AndroidLocalNetwork.PERMISSION)
            }
        }
    }

    val canGoBack = step in listOf(ConnectStep.Code, ConnectStep.NewPassword, ConnectStep.KnownPassword) && handoff == null
    BackHandler(enabled = canGoBack && !busy) { viewModel.onBack() }
    // Local network access may have been allowed in Settings while away.
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { viewModel.onResumed() }

    ConnectContent(
        state = ConnectUiState(step, nearby, form, busy, notice, serverName, handoff),
        callbacks = ConnectCallbacks(
            onPick = viewModel::onPick,
            onSearch = viewModel::onSearch,
            onInviteChange = viewModel::onInviteChanged,
            onScan = {
                scanInvite(
                    context = context,
                    onScanned = { scanned ->
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        viewModel.onInviteScanned(scanned)
                    },
                    onFailed = viewModel::onScanFailed,
                )
            },
            onCodeChange = viewModel::onCodeChanged,
            onPasswordChange = viewModel::onPasswordChanged,
            onRepeatChange = viewModel::onRepeatChanged,
            onContinue = viewModel::onContinue,
            onBack = viewModel::onBack,
            onDeleteDownloads = viewModel::onDeleteDownloads,
            onOpenSettings = {
                context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, "package:${context.packageName}".toUri()))
            },
        ),
        modifier = modifier,
    )
}

@Composable
internal fun ConnectContent(state: ConnectUiState, callbacks: ConnectCallbacks, modifier: Modifier = Modifier) {
    val stage = visualStageOf(state.step, state.handoff)
    val canGoBack = state.step in listOf(ConnectStep.Code, ConnectStep.NewPassword, ConnectStep.KnownPassword) && state.handoff == null

    Scaffold(modifier, containerColor = MaterialTheme.colorScheme.background) { padding ->
        FocusClearContainer(
            Modifier
                .padding(padding)
                .consumeWindowInsets(padding)
                .imePadding(),
        ) {
            if (stage == VisualStage.Loading) {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator(strokeWidth = 2.5.dp)
                }
                return@FocusClearContainer
            }
            Column(
                Modifier
                    .fillMaxSize()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 24.dp, vertical = 28.dp),
                verticalArrangement = Arrangement.spacedBy(20.dp),
            ) {
                ConnectHeader(stage, viaCode = state.form.code.isNotBlank())
                AnimatedContent(
                    targetState = stage,
                    transitionSpec = { stepTransition(initialState, targetState) },
                    label = "connect step",
                ) { active ->
                    StageBody(active, state, callbacks)
                }
                if (stage != VisualStage.Handoff) {
                    state.notice?.let { NoticeView(noticeText(it.message, state.serverName)) }
                    BusySlot(busy = state.busy)
                    Actions(
                        step = state.step,
                        notice = state.notice,
                        busy = state.busy,
                        canGoBack = canGoBack,
                        onContinue = callbacks.onContinue,
                        onBack = callbacks.onBack,
                        onDeleteDownloads = callbacks.onDeleteDownloads,
                    )
                }
            }
        }
    }
}

@Composable
private fun StageBody(stage: VisualStage, state: ConnectUiState, callbacks: ConnectCallbacks) {
    when (stage) {
        VisualStage.Handoff -> state.handoff?.let { HandoffView(it) }
        VisualStage.Start -> StartSections(state, callbacks)
        VisualStage.Code, VisualStage.NewPassword, VisualStage.KnownPassword -> StepFields(state, callbacks)
        VisualStage.Loading -> Unit
    }
}

@Composable
private fun ConnectHeader(stage: VisualStage, viaCode: Boolean, modifier: Modifier = Modifier) {
    val (current, total) = when (stage) {
        VisualStage.Start -> 1 to 2
        VisualStage.Code -> 2 to 3
        VisualStage.Handoff, VisualStage.NewPassword, VisualStage.KnownPassword -> if (viaCode) 3 to 3 else 2 to 2
        VisualStage.Loading -> 1 to 2
    }
    Column(modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            ReelCabinMark(size = 26.dp)
            Text(stringResource(R.string.app_name), style = MaterialTheme.typography.titleMedium)
            Spacer(Modifier.weight(1f))
            Text(
                stringResource(R.string.connect_step_of, current, total),
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        StepBar(current = current, total = total)
        Text(stringResource(R.string.connect_title), style = MaterialTheme.typography.headlineSmall)
    }
}

@Composable
private fun StepBar(current: Int, total: Int, modifier: Modifier = Modifier) {
    Row(modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        for (i in 1..total) {
            val lit = i <= current
            Box(
                Modifier
                    .weight(1f)
                    .height(3.dp)
                    .clip(RoundedCornerShape(2.dp))
                    .background(if (lit) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outlineVariant),
            )
        }
    }
}

/** Shown between reading a QR code / invite and asking for a password so the handoff is unmistakable. */
@Composable
private fun HandoffView(handoff: ConnectHandoff, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    Column(
        modifier
            .fillMaxWidth()
            .padding(vertical = 32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        if (handoff.fromQrScan) {
            Row(
                Modifier
                    .clip(WellShape)
                    .background(colors.surfaceContainerHigh)
                    .padding(horizontal = 12.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Icon(ReelCabinIcons.CheckCircle, contentDescription = null, tint = colors.secondary, modifier = Modifier.size(16.dp))
                Text(stringResource(R.string.connect_qr_scanned), style = MaterialTheme.typography.labelMedium, color = colors.onSurface)
            }
        }
        AnimatedContent(
            targetState = handoff.phase,
            transitionSpec = {
                (fadeIn(tween(PHASE_MS)) + scaleIn(tween(PHASE_MS), initialScale = 0.85f)) togetherWith fadeOut(tween(PHASE_MS))
            },
            label = "handoff icon",
        ) { phase ->
            when (phase) {
                HandoffPhase.Connecting -> Box(Modifier.size(64.dp), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator(Modifier.size(60.dp), strokeWidth = 2.5.dp, color = colors.primary)
                    ReelCabinMark(size = 28.dp)
                }
                HandoffPhase.Accepted -> Box(
                    Modifier
                        .size(64.dp)
                        .clip(CircleShape)
                        .background(colors.primary),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(ReelCabinIcons.CheckCircle, contentDescription = null, tint = colors.onPrimary, modifier = Modifier.size(32.dp))
                }
            }
        }
        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(4.dp)) {
            val headline = when (handoff.phase) {
                HandoffPhase.Connecting -> stringResource(R.string.connect_connecting_to, handoff.serverName)
                HandoffPhase.Accepted -> handoff.serverName
            }
            Text(headline, style = MaterialTheme.typography.titleLarge, textAlign = TextAlign.Center)
            if (handoff.phase == HandoffPhase.Accepted) {
                Text(
                    stringResource(R.string.connect_invite_accepted),
                    style = MaterialTheme.typography.bodyMedium,
                    color = colors.secondary,
                    textAlign = TextAlign.Center,
                )
            }
        }
    }
}

/** The first step: servers found nearby, a hairline, then an invite to scan or paste. */
@Composable
private fun StartSections(state: ConnectUiState, callbacks: ConnectCallbacks, modifier: Modifier = Modifier) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(20.dp)) {
        NearbySection(
            nearby = state.nearby,
            enabled = !state.busy,
            onPick = callbacks.onPick,
            onSearch = callbacks.onSearch,
            onOpenSettings = callbacks.onOpenSettings,
        )
        ReelCabinRule()
        InviteSection(
            invite = state.form.invite,
            enabled = !state.busy,
            onInviteChange = callbacks.onInviteChange,
            onScan = callbacks.onScan,
            onSubmit = callbacks.onContinue,
        )
    }
}

private fun scanInvite(context: Context, onScanned: (String) -> Unit, onFailed: () -> Unit) {
    GmsBarcodeScanning.getClient(context, ScanQrOnly)
        .startScan()
        .addOnSuccessListener { code -> code.rawValue?.let(onScanned) }
        .addOnFailureListener { onFailed() }
}

@Composable
private fun StepFields(state: ConnectUiState, callbacks: ConnectCallbacks, modifier: Modifier = Modifier) {
    val name = state.serverName.orEmpty()
    val focusManager = LocalFocusManager.current
    val (title, note) = when (state.step) {
        ConnectStep.Code -> R.string.connect_code_title to stringResource(R.string.connect_code_note, name)
        ConnectStep.NewPassword -> R.string.connect_new_password_title to stringResource(R.string.connect_new_password_note, name)
        else -> R.string.connect_known_password_title to stringResource(R.string.connect_known_password_note, name)
    }
    Column(modifier, verticalArrangement = Arrangement.spacedBy(14.dp)) {
        if (name.isNotBlank()) ServerWell(name)
        Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(stringResource(title), style = MaterialTheme.typography.titleMedium)
            Text(note, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (state.step == ConnectStep.Code) {
            OutlinedTextField(
                value = state.form.code,
                onValueChange = callbacks.onCodeChange,
                enabled = !state.busy,
                singleLine = true,
                shape = MaterialTheme.shapes.small,
                colors = reelCabinFieldColors(),
                textStyle = MaterialTheme.typography.bodyLarge.copy(fontFamily = FontFamily.Monospace),
                label = { Text(stringResource(R.string.connect_code_field)) },
                placeholder = { Text(stringResource(R.string.connect_code_placeholder)) },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { callbacks.onContinue() }),
                modifier = Modifier.fillMaxWidth(),
            )
        } else {
            val isNew = state.step == ConnectStep.NewPassword
            PasswordField(
                value = state.form.password,
                label = R.string.connect_password_field,
                busy = state.busy,
                imeAction = if (isNew) ImeAction.Next else ImeAction.Done,
                onImeAction = { if (isNew) focusManager.moveFocus(FocusDirection.Down) else callbacks.onContinue() },
                onChange = callbacks.onPasswordChange,
            )
            if (isNew) {
                PasswordField(
                    value = state.form.repeat,
                    label = R.string.connect_repeat_field,
                    busy = state.busy,
                    imeAction = ImeAction.Done,
                    onImeAction = callbacks.onContinue,
                    onChange = callbacks.onRepeatChange,
                )
            }
        }
    }
}

/** Tinted well showing which server the code or password belongs to. */
@Composable
private fun ServerWell(serverName: String, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .clip(WellShape)
            .background(MaterialTheme.colorScheme.surfaceContainerHigh)
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        ReelCabinMark(size = 20.dp)
        Text(serverName, style = MaterialTheme.typography.titleSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun PasswordField(
    value: String,
    label: Int,
    busy: Boolean,
    imeAction: ImeAction,
    onImeAction: () -> Unit,
    onChange: (String) -> Unit,
    modifier: Modifier = Modifier,
) {
    var shown by rememberSaveable { mutableStateOf(false) }
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        enabled = !busy,
        singleLine = true,
        shape = MaterialTheme.shapes.small,
        colors = reelCabinFieldColors(),
        label = { Text(stringResource(label)) },
        visualTransformation = if (shown) VisualTransformation.None else PasswordVisualTransformation(),
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = imeAction),
        keyboardActions = KeyboardActions(onNext = { onImeAction() }, onDone = { onImeAction() }),
        trailingIcon = {
            IconButton(onClick = { shown = !shown }, enabled = !busy) {
                Icon(
                    imageVector = if (shown) ReelCabinIcons.Hide else ReelCabinIcons.Show,
                    contentDescription = stringResource(if (shown) R.string.connect_hide_password else R.string.connect_show_password),
                )
            }
        },
        modifier = modifier.fillMaxWidth(),
    )
}

/** Reserved 3 dp slot so the buttons below don't jump when a request starts or finishes. */
@Composable
private fun BusySlot(busy: Boolean, modifier: Modifier = Modifier) {
    Box(modifier.fillMaxWidth().height(3.dp)) {
        if (busy) {
            LinearProgressIndicator(
                Modifier.fillMaxWidth().height(3.dp).clip(RoundedCornerShape(2.dp)),
                color = MaterialTheme.colorScheme.primary,
                trackColor = MaterialTheme.colorScheme.outlineVariant,
            )
        }
    }
}

@Composable
private fun Actions(
    step: ConnectStep,
    notice: Notice?,
    busy: Boolean,
    canGoBack: Boolean,
    onContinue: () -> Unit,
    onBack: () -> Unit,
    onDeleteDownloads: () -> Unit,
    modifier: Modifier = Modifier,
) {
    // Another account's downloads go before this one is saved: the main button deletes them.
    val deletes = notice?.message == ConnectMessage.OtherDownloads || notice?.message == ConnectMessage.NotDeleted
    val label = when {
        deletes -> R.string.connect_delete_downloads
        notice?.canRetry == true -> R.string.connect_retry
        step == ConnectStep.Start || step == ConnectStep.Code -> R.string.connect_continue
        else -> R.string.connect_connect
    }
    Row(
        modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(12.dp, Alignment.End),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (canGoBack) ReelCabinTextLink(onClick = onBack, enabled = !busy) { Text(stringResource(R.string.connect_back)) }
        ReelCabinButton(onClick = if (deletes) onDeleteDownloads else onContinue, enabled = !busy) { Text(stringResource(label)) }
    }
}

private fun visualStageOf(step: ConnectStep, handoff: ConnectHandoff?): VisualStage = when {
    handoff != null -> VisualStage.Handoff
    step == ConnectStep.Loading -> VisualStage.Loading
    step == ConnectStep.Start -> VisualStage.Start
    step == ConnectStep.Code -> VisualStage.Code
    step == ConnectStep.NewPassword -> VisualStage.NewPassword
    else -> VisualStage.KnownPassword
}

private fun stepTransition(from: VisualStage, to: VisualStage) = if (to.order >= from.order) {
    (slideInHorizontally(tween(STEP_MS)) { it / SLIDE_DIVISOR } + fadeIn(tween(STEP_MS))) togetherWith
        (slideOutHorizontally(tween(STEP_MS)) { -it / SLIDE_DIVISOR } + fadeOut(tween(FADE_OUT_MS)))
} else {
    (slideInHorizontally(tween(STEP_MS)) { -it / SLIDE_DIVISOR } + fadeIn(tween(STEP_MS))) togetherWith
        (slideOutHorizontally(tween(STEP_MS)) { it / SLIDE_DIVISOR } + fadeOut(tween(FADE_OUT_MS)))
}

private const val STEP_MS = 260
private const val FADE_OUT_MS = 180
private const val PHASE_MS = 220
private const val SLIDE_DIVISOR = 6
