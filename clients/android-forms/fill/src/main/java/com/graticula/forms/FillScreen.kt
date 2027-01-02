package com.graticula.forms

import android.Manifest
import androidx.compose.material.icons.outlined.Videocam
import androidx.compose.material.icons.outlined.Mic
import androidx.compose.material.icons.outlined.KeyboardArrowUp
import androidx.compose.material.icons.outlined.KeyboardArrowDown
import androidx.compose.material.icons.outlined.AttachFile
import android.app.DatePickerDialog
import android.app.TimePickerDialog
import android.content.pm.PackageManager
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.outlined.CalendarMonth
import androidx.compose.material.icons.outlined.Delete
import androidx.compose.material.icons.outlined.MyLocation
import androidx.compose.material.icons.outlined.Schedule
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LocalTextStyle
import com.graticula.mobile.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInWindow
import kotlinx.coroutines.launch
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.error
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.core.content.FileProvider
import androidx.compose.material.icons.outlined.PlayArrow
import androidx.compose.material.icons.outlined.Stop
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.rememberUpdatedState
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import kotlinx.coroutines.delay
import org.json.JSONObject
import java.io.File
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.Locale
import java.util.UUID
import kotlin.math.roundToInt
import com.graticula.mobile.*


/** Labels may carry XLSForm's Markdown and a little HTML; the first slice shows their text. */
fun plain(s: String) = whole(s.replace(Regex("<[^>]+>"), "").replace(Regex("[*_#`]"), "").trim())

/** What one question's control needs from the screen around it. */
class Ctx(
    val state: FormState, val version: Int, val showProblems: Boolean, val changed: () -> Unit, val media: File,
    val positions: MutableMap<String, Float>,
    /** The question whose place was given on the map the form was opened from. */
    val onMap: String? = null,
    /** Gives that place again on the map: the place as it is, and who is told the new one. */
    val toMap: ((String, (String) -> Unit) -> Unit)? = null,
    val offers: Map<String, Pair<String, String>> = emptyMap(),
)

/**
 * What the screen needs of the app it is in. [send] sends one kept submission; [leave] goes back; [finished] is told how it ended, `queued`
 * when it waits for a connection. [rules] calculates a web map form's Arcade where there is any (ADR-399 §5.3).
 */
class Filling(
    val account: Account, val store: Store, val launch: (suspend () -> Unit) -> Unit, val send: suspend (Store.Kept) -> Unit, val leave: () -> Unit,
    val finished: (queued: Boolean, message: String?) -> Unit, val rules: (suspend (FormState) -> Calculated)? = null, val submit: String? = null,
    /** What is written into a submission and a draft beside the answers: whose it is, and which map it was made in. */
    val mark: (JSONObject) -> Unit = {},
    /** Opened from a map, where the place of the record was given: it is shown in a line, and its points when they are to be changed. */
    val fromMap: Boolean = false,
    /** Points at a place on that map again, and whether the map is in front of the form meanwhile. */
    val toMap: ((String, (String) -> Unit) -> Unit)? = null, val behind: Boolean = false,
    /** What stands above the questions: what the form is about, where that is not the form itself. */
    val head: (@Composable () -> Unit)? = null, val bar: (@Composable () -> Unit)? = null, /** Whether it may be sent at all: what may only be read has no button. */ val sends: Boolean = true,
    /** What stands where the button to send is, while something else comes first. */
    val first: (@Composable () -> Unit)? = null,
    /** What is asked before a form in which nothing was entered is sent, and the answer that sends it. */
    val empty: Pair<String, String>? = null,
    /** A place that a question may be answered with at one press, by the question's name: what the button says, and the place. */
    val offers: Map<String, Pair<String, String>> = emptyMap(),
)

/** What a form's own rules answered: the state of its parts, the answers they gave, and what could not be calculated. */
class Calculated(val rules: Map<String, Rule>, val values: JSONObject, val problem: String?)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FillScreen(app: Filling, form: FormDoc, draft: String? = null, begin: (FormState) -> Unit = {}) {
    // The draft's name: a new submission gets one at once, so every change from the first is kept (ux review 54, #4).
    val draftName = remember(form) { draft ?: UUID.randomUUID().toString() }
    // What waits to be sent and is opened again waits on until its newer version is saved: looking at it changes nothing.
    val original = remember(form) { draft?.let(app.store::original) }
    val begun = remember(form) { draft?.let { d -> app.store.drafts(form.id).firstOrNull { it.file.nameWithoutExtension == d } } }
    fun filled(answers: JSONObject?) = FormState(form, FormLanguage.pick(form, Locale.getDefault().language), app.account.username ?: "").also { st ->
        if (draft == null) begin(st)
        st.ruled = app.rules != null
        answers?.let(st::load)
    }
    val state = remember(form) { filled((begun ?: original)?.let { if (it === original) it.json.optJSONObject("answers") else it.json }) }
    var base by remember(form) { mutableStateOf(original?.let { if (begun == null) state.answers() else filled(it.json.optJSONObject("answers")).answers() }) }
    var touched by remember(form) { mutableStateOf(false) }
    var version by remember { mutableIntStateOf(0) }
    var showProblems by remember { mutableStateOf(false) }
    var sending by remember { mutableStateOf(false) }
    var leave by remember { mutableStateOf(false) }
    var asking by remember { mutableStateOf(false) }
    var refused by remember { mutableStateOf<String?>(null) }
    var stays by remember { mutableStateOf(false) }
    var unread by remember { mutableStateOf<String?>(null) }
    val scroll = rememberScrollState()
    val positions = remember { HashMap<String, Float>() }
    val scope = androidx.compose.runtime.rememberCoroutineScope()
    var working by remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }

    // A draft as it was opened: looked at and closed, it stays a draft and nothing is asked.
    val asOpened = remember(form) { begun?.let { state.answers() } }
    fun dirty() = base?.let { it != state.answers() } ?: state.changed()
    /** With whose it is, and named by what was written first where the form is a layer's: ten new poles are not all "Pole". */
    fun marked(o: JSONObject) = o.also(app.mark).also { if (app.fromMap && state.editing == null) o.put("title", joined(form.title, state.firstWords())) }
    fun dropDraft() { app.store.drafts(form.id).filter { it.file.nameWithoutExtension == draftName }.forEach { app.store.discard(it) } }
    /** What was taken back leaves no draft behind: it would be sent later as the answer. */
    fun keepDraft() { if (dirty()) app.store.saveDraft(draftName, marked(state.save())) else dropDraft() }
    /** The form's own rules, over the answers as they are now. */
    suspend fun calculate(): Boolean {
        val of = app.rules ?: return true
        val said = runCatching { of(state) }.getOrElse { if (it is kotlinx.coroutines.CancellationException) throw it; unread = t("This form's rules could not be read, so it cannot be sent yet. Your answers are kept."); return false }
        state.take(said.values); state.rules = said.rules; unread = said.problem; version++
        return true
    }
    fun changed() {
        touched = true; version++; keepDraft()
        if (app.rules != null) { working?.cancel(); working = scope.launch { delay(120); calculate(); keepDraft() } }
    }
    // A place given on the map before the form opened is already an answer: it is kept at once, not at the first word typed.
    LaunchedEffect(form) { if (draft == null && dirty()) keepDraft(); calculate(); if (original != null && begun == null && !touched) base = state.answers() }

    // A recording still running is part of the answers: it is stopped and kept before they are sent or left.
    fun leaving() { Recorder.current?.stop(Ended.DONE); if (!dirty() || (asOpened != null && asOpened == state.answers())) app.leave() else leave = true }

    fun submit(sure: Boolean = false) {
        Recorder.current?.stop(Ended.DONE)
        // Shown as sending from here, so that it cannot be pressed twice while the rules are read a last time.
        sending = true
        app.launch {
            try {
                working?.cancel()
                // Sent without its rules, an answer they ask for could be missing.
                if (!calculate()) { keepDraft(); scope.launch { scroll.animateScrollTo(0) }; return@launch }
                showProblems = true
                version++
                val first = state.problems().firstOrNull()
                if (first != null) {
                    // To the first question that needs attention, as Survey123 does.
                    positions[first.first.id + "/" + first.second.name]?.let { y ->
                        scope.launch { scroll.animateScrollTo((scroll.value + y - 400f).toInt().coerceAtLeast(0)) }
                    }
                    return@launch
                }
                if (app.empty != null && !sure && original == null && !state.changed()) { asking = true; return@launch }
                // Back to what the row holds: there is nothing to send, and nothing that waited is sent either.
                if (state.editing != null && !state.changed()) { dropDraft(); original?.let(app.store::discard); app.leave(); return@launch }
                val record = marked(state.record().put("answers", marked(state.save())))
                val kept = if (original == null) app.store.queue(record) else app.store.replace(original, record.put("created", original.created).also { r -> if (r.has("task")) original.json.optJSONObject("attached")?.let { r.put("attached", it) } })
                dropDraft()
                try {
                    app.send(kept)
                    app.store.markSent(kept)
                    app.finished(false, form.thankYou?.let { plain(it) })
                } catch (e: Offline) {
                    app.finished(true, null)
                } catch (e: Exception) {
                    if (e is kotlinx.coroutines.CancellationException) throw e
                    // Nothing of it arrived: the form stays open with its answers, to be corrected. What arrived in part waits in the Outbox.
                    val whole = !app.store.arrived(kept)
                    if (whole) { if (original == null) app.store.discard(kept) else app.store.markFailed(app.store.replace(original, original.json), e.message ?: t("Refused.")); keepDraft() } else app.store.markFailed(kept, e.message ?: t("Refused."))
                    stays = whole; refused = e.message ?: t("Refused.")
                }
            } finally { sending = false }
        }
    }

    androidx.activity.compose.BackHandler(enabled = !app.behind) { leaving() }

    val ctx = Ctx(state, version, showProblems, { changed() }, app.store.media, positions, if (app.fromMap) form.layers.firstOrNull { it.repeat.isEmpty() }?.location else null, app.toMap, app.offers)

    Scaffold(
        containerColor = Page,
        topBar = {
            TopAppBar(
                title = { Text(whole(form.title), fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis) },
                actions = { app.bar?.invoke() },
                navigationIcon = { IconButton(onClick = { leaving() }) { Icon(Icons.Filled.Close, t("Close")) } },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, navigationIconContentColor = Color.White),
            )
        },
        bottomBar = {
            if (app.sends) Surface(color = Color.White, shadowElevation = 8.dp) {
                Column(Modifier.navigationBarsPadding().padding(16.dp)) {
                    val count = if (showProblems) state.problems().size.also { version } else 0
                    if (count > 0) {
                        Text(
                            if (count == 1) t("1 question needs your attention.") else t("{0} questions need your attention.", count),
                            color = Bad, fontSize = 14.sp,
                            modifier = Modifier.padding(bottom = 8.dp).semantics { liveRegion = LiveRegionMode.Polite },
                        )
                    }
                    app.first?.invoke() ?: Button(onClick = { submit() }, enabled = !sending, modifier = Modifier.fillMaxWidth().height(56.dp), shape = RoundedCornerShape(10.dp)) {
                        Label(app.submit ?: t("Submit"), sending)
                    }
                }
            }
        },
    ) { pad ->
        Column(
            Modifier.fillMaxSize().padding(pad).consumeWindowInsets(pad).imePadding().verticalScroll(scroll).padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            app.head?.invoke()
            if (app.account.signedIn && app.head == null) {
                Text(com.graticula.mobile.joined(t("Signed in as {0}", app.account.username), app.account.role?.let { t(it) }), color = Muted, fontSize = 13.sp)
            }
            unread?.let { Text(it, color = Bad, fontSize = 14.sp, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite }) }
            Nodes(ctx, state.root, form.root.body)
            Spacer(Modifier.height(24.dp))
        }
    }

    if (asking) app.empty?.let { (question, answer) ->
        AlertDialog(
            onDismissRequest = { asking = false },
            title = { Text(question) },
            confirmButton = { TextButton(onClick = { asking = false; submit(sure = true) }) { Text(answer) } },
            dismissButton = { TextButton(onClick = { asking = false }) { Text(t("Keep filling in")) } },
        )
    }
    if (leave) {
        AlertDialog(
            onDismissRequest = { leave = false },
            title = { Text(if (original != null) t("Save your changes?") else t("Leave this form?")) },
            text = { Text(if (original != null) (if (original.message.isEmpty()) t("If you discard them, the record stays as it was and is sent.") else t("If you discard them, the record stays as it was.")) else t("Keep it as a draft to finish later, or discard your answers.")) },
            // One under the other: three answers do not fit beside each other in large letters.
            confirmButton = {
                Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.End) {
                    // With an answer still missing it cannot take the place of what waits: it is set aside, and that waits for it.
                    if (original != null && state.problems().isEmpty()) TextButton(onClick = { leave = false; submit() }) { Text(t("Save"), textAlign = androidx.compose.ui.text.style.TextAlign.End) }
                    else TextButton(onClick = { leave = false; keepDraft(); app.leave() }) { Text(t("Keep as draft"), textAlign = androidx.compose.ui.text.style.TextAlign.End) }
                    TextButton(onClick = { leave = false }) { Text(if (original != null) t("Keep editing") else t("Keep filling in"), textAlign = androidx.compose.ui.text.style.TextAlign.End) }
                    TextButton(onClick = { leave = false; dropDraft(); app.leave() }) { Text(if (original != null || state.editing != null) t("Discard changes") else t("Discard answers"), color = Bad, textAlign = androidx.compose.ui.text.style.TextAlign.End) }
                }
            },
        )
    }
    refused?.let { msg ->
        AlertDialog(
            onDismissRequest = { refused = null; if (!stays) app.leave() },
            title = { Text(t("Not sent")) },
            text = { Text(if (msg == t("It is no longer on the server, so your changes cannot be sent. Someone has deleted it.")) msg else if (stays) t("{0}\n\nYour answers are still here: correct them and send again.", msg) else t("{0}\n\nIt is kept on this phone and waits to be sent.", msg)) },
            confirmButton = { TextButton(onClick = { refused = null; if (!stays) app.leave() }) { Text(t("OK")) } },
        )
    }
}

@Composable
private fun Nodes(c: Ctx, inst: Instance, nodes: List<FormNode>) {
    nodes.forEach { n ->
        if (!c.state.shown(inst, n)) return@forEach
        when (n) {
            is Group -> if (n.repeat) RepeatBlock(c, inst, n) else {
                val label = plain(c.state.text(inst, n))
                if (label.isNotEmpty()) Text(
                    label, fontWeight = FontWeight.SemiBold, fontSize = 20.sp, lineHeight = 28.sp, color = Ink,
                    modifier = Modifier.padding(top = 8.dp).semantics { heading() },
                )
                Nodes(c, inst, n.body)
            }
            is Question -> if (n.type !in Supported.silent) QuestionCard(c, inst, n)
        }
    }
}

/**
 * A repeat: one bordered block per item with its own header — "Kat 1 / 2" and Remove — nested by a rule on the left
 * rather than a box in a box, and one full-width Add after the last item (ux review 54, #6).
 */
@Composable
private fun RepeatBlock(c: Ctx, inst: Instance, g: Group) {
    val items = inst.repeats[g.name] ?: emptyList()
    val title = plain(c.state.text(inst, g.labels)).ifEmpty { g.name }
    // A repeat_count sets the number of items: nothing to add or remove by hand.
    val counted = g.repeatCount != null
    val canAdd = g.parameters["allowAdds"] != "false" && !counted
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        items.forEachIndexed { i, child ->
            Row(Modifier.fillMaxWidth().height(androidx.compose.foundation.layout.IntrinsicSize.Min)) {
                Box(Modifier.width(4.dp).fillMaxHeight().clip(RoundedCornerShape(2.dp)).background(Accent))
                Column(Modifier.weight(1f).padding(start = 10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Row(Modifier.heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            capital(t("{0} {1} of {2}", title, i + 1, items.size)), color = Ink, fontWeight = FontWeight.SemiBold, fontSize = 17.sp,
                            modifier = Modifier.weight(1f).semantics { heading() },
                        )
                        if (!counted && (items.size > 1 || g.startsEmpty || child.answered())) {
                            IconButton(onClick = {
                                c.state.removeItem(inst, g, child)
                                if (items.size <= 1 && !g.startsEmpty) c.state.addItem(inst, g)
                                c.changed()
                            }) { Icon(Icons.Outlined.Delete, t("Remove {0} {1}", title, i + 1), tint = Muted) }
                        }
                    }
                    Nodes(c, child, g.body)
                }
            }
        }
        if (canAdd) {
            OutlinedButton(
                onClick = { c.state.addItem(inst, g); c.changed() }, shape = RoundedCornerShape(10.dp),
                border = BorderStroke(1.dp, Outline), modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp),
            ) {
                Icon(Icons.Filled.Add, null); Spacer(Modifier.width(6.dp)); Text(capital(t("Add {0}", title)))
            }
        }
    }
}

@Composable
private fun QuestionCard(c: Ctx, inst: Instance, q: Question) {
    val state = c.state
    val value = inst.values[q.name] ?: ""
    val problem = if (c.showProblems || q.name in inst.touched) state.problem(inst, q).also { c.version } else null
    val readOnly = state.readOnly(inst, q)
    val required = state.required(inst, q)
    val label = plain(state.text(inst, q))
    // What TalkBack says for the control: its question, and that it is required (ux review 54, #1 and #3).
    val spoken = label + if (required) ", " + t("required") else ""
    fun set(v: String) { state.set(inst, q.name, v); c.changed() }
    Card(
        modifier = Modifier.onGloballyPositioned { c.positions[inst.id + "/" + q.name] = it.positionInWindow().y },
        colors = CardDefaults.cardColors(containerColor = Color.White),
        shape = RoundedCornerShape(12.dp),
        border = BorderStroke(if (problem != null) 2.dp else 1.dp, if (problem != null) Bad else Line),
    ) {
        Column(Modifier.fillMaxWidth().padding(16.dp)) {
            Row {
                Text(label, fontWeight = FontWeight.Medium, fontSize = 16.sp, color = Ink, modifier = Modifier.weight(1f, fill = false))
                if (required) Text(" *", color = Bad, fontSize = 16.sp, modifier = Modifier.clearAndSetSemantics { })
            }
            plain(state.text(inst, q.hints)).takeIf { it.isNotEmpty() }?.let {
                Spacer(Modifier.height(2.dp)); Text(it, color = Muted, fontSize = 14.sp)
            }
            if (q.type != "note") Spacer(Modifier.height(10.dp))
            val group = Modifier.semantics { contentDescription = spoken; if (problem != null) error(problem) }
            when (q.type) {
                "text", "integer", "decimal" -> OutlinedTextField(
                    value = value, onValueChange = { set(when (q.type) { "text" -> it; "decimal" -> decimalText(it); else -> latinDigits(it) }) }, readOnly = readOnly,
                    textStyle = if (q.type == "text") LocalTextStyle.current else ltrStyle(),
                    singleLine = "multiline" !in q.appearance, minLines = if ("multiline" in q.appearance) 3 else 1,
                    isError = problem != null,
                    keyboardOptions = KeyboardOptions(keyboardType = when (q.type) {
                        "integer" -> KeyboardType.Number; "decimal" -> KeyboardType.Decimal; else -> KeyboardType.Text
                    }),
                    colors = OutlinedTextFieldDefaults.colors(unfocusedBorderColor = Outline),
                    modifier = Modifier.fillMaxWidth().semantics { contentDescription = spoken; if (problem != null) error(problem) },
                )
                "select_one" -> {
                    val choices = state.choices(inst, q)
                    Column(group.selectableGroup()) {
                        if ("minimal" in q.appearance && choices.size > 1) PickField(choices.map { it.name to plain(state.label(it.labels)) }, value, spoken, !readOnly, clear = !required) { set(it) }
                        else if ("likert" in q.appearance) Likert(choices.map { it.name to plain(state.label(it.labels)) }, value, !readOnly) { set(it) }
                        else choices.forEach { ch ->
                            ChoiceRow(plain(state.label(ch.labels)), selected = value == ch.name, multi = false, enabled = !readOnly) {
                                set(if (value == ch.name && !required) "" else ch.name)
                            }
                        }
                    }
                }
                "select_multiple" -> {
                    // Stored comma-separated, as fill.js and Survey123 store it; a space is read too (ADR-363 condition 1).
                    val picked = value.split(Regex("[\\s,]+")).filter { it.isNotEmpty() }
                    Column(group) {
                        state.choices(inst, q).forEach { ch ->
                            ChoiceRow(plain(state.label(ch.labels)), selected = ch.name in picked, multi = true, enabled = !readOnly) {
                                set((if (ch.name in picked) picked - ch.name else picked + ch.name).joinToString(","))
                            }
                        }
                    }
                }
                "rank" -> Box(group) { RankField(c, inst, q, value, readOnly) { set(it) } }
                "audio", "video", "file" -> Box(group) { FileField(c, inst, q, readOnly) }
                "range" -> Box(group) { RangeField(q, value, readOnly) { set(it) } }
                "acknowledge" -> Box(group) { ChoiceRow(t("OK"), selected = value == "OK", multi = true, enabled = !readOnly) { set(if (value == "OK") "" else "OK") } }
                "date", "time", "dateTime" -> Box(group) { DateField(q, value, readOnly) { set(it) } }
                "geopoint" -> Column(group) {
                    GeopointField(value, readOnly, required, c.toMap?.takeIf { c.onMap == q.name && inst.parent == null }) { set(it) }
                    c.offers[q.name]?.takeIf { !readOnly && value != it.second }?.let { (words, place) ->
                        Spacer(Modifier.height(8.dp))
                        OutlinedButton(onClick = { set(place) }, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Text(words) }
                    }
                }
                "geotrace", "geoshape" -> {
                    var folded by remember { mutableStateOf(c.onMap == q.name && inst.parent == null && Vertices.parse(value).size >= Vertices.needed(q.type)) }
                    if (folded) Column(group) {
                        Text(pointsSaid(q.type, Vertices.parse(value).size), color = Ink, fontSize = 16.sp)
                        if (!readOnly) { Spacer(Modifier.height(8.dp)); OutlinedButton(onClick = { folded = false }, shape = RoundedCornerShape(10.dp)) { Text(t("Change the points")) } }
                    } else Box(group) { PointsField(q, value, Ground.of(state.form.basemap), readOnly) { set(it) } }
                }
                "barcode" -> Box(group) { BarcodeField(q, value, spoken, problem, readOnly) { set(it) } }
                "image" -> Box(group) {
                    when {
                        "draw" in q.appearance -> DrawField(c, inst, q, spoken, readOnly, freehand = true)
                        "signature" in q.appearance -> DrawField(c, inst, q, spoken, readOnly, freehand = false)
                        "annotate" in q.appearance -> AnnotateField(c, inst, q, readOnly)
                        else -> ImageField(c, inst, q, readOnly)
                    }
                }
            }
            problem?.let { Spacer(Modifier.height(8.dp)); Text(it, color = Bad, fontSize = 14.sp) }
        }
    }
}

/** One choice: the whole row is the radio button or checkbox to TalkBack, 56 dp tall for gloved hands (ux review 54, #2, #7). */
@Composable
private fun ChoiceRow(label: String, selected: Boolean, multi: Boolean, enabled: Boolean, onClick: () -> Unit) {
    val base = Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(8.dp))
        .background(if (selected) AccentSoft else Color.Transparent)
    val interactive = if (multi) base.toggleable(value = selected, enabled = enabled, role = Role.Checkbox, onValueChange = { onClick() })
    else base.selectable(selected = selected, enabled = enabled, role = Role.RadioButton, onClick = onClick)
    Row(interactive.padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        if (multi) Checkbox(checked = selected, onCheckedChange = null, enabled = enabled, modifier = Modifier.padding(12.dp))
        else RadioButton(selected = selected, onClick = null, enabled = enabled, modifier = Modifier.padding(12.dp))
        Text(label, fontSize = 16.sp, color = Ink)
    }
}

/** `minimal`: the chosen answer in one line, and the list, with a box to find in it, once it is pressed. */
@Composable
private fun PickField(choices: List<Pair<String, String>>, value: String, spoken: String, enabled: Boolean, clear: Boolean, set: (String) -> Unit) {
    var open by remember { mutableStateOf(false) }
    var text by remember { mutableStateOf("") }
    val chosen = choices.firstOrNull { it.first == value }?.second ?: value
    OutlinedButton(
        onClick = { text = ""; open = true }, enabled = enabled, shape = RoundedCornerShape(8.dp), border = BorderStroke(1.dp, Outline),
        modifier = Modifier.fillMaxWidth().heightIn(min = 56.dp).semantics { contentDescription = spoken + ", " + chosen.ifEmpty { t("Not answered") } },
    ) {
        Text(chosen.ifEmpty { t("Choose") }, color = if (chosen.isEmpty()) Muted else Ink, fontSize = 16.sp, modifier = Modifier.weight(1f))
        Icon(Icons.Outlined.KeyboardArrowDown, null, tint = Muted)
    }
    if (open) AlertDialog(
        onDismissRequest = { open = false },
        title = { Text(spoken, fontSize = 18.sp, maxLines = 3) },
        text = {
            Column {
                if (choices.size > 10) OutlinedTextField(text, { text = it }, label = { Text(t("Find")) }, singleLine = true, modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp))
                val found = choices.filter { text.isBlank() || it.second.contains(text.trim(), ignoreCase = true) }
                if (found.isEmpty()) Text(t("Nothing matches."), color = Muted)
                androidx.compose.foundation.lazy.LazyColumn(Modifier.selectableGroup()) {
                    items(found.size) { i -> ChoiceRow(found[i].second, selected = found[i].first == value, multi = false, enabled = true) { set(found[i].first); open = false } }
                }
            }
        },
        confirmButton = { TextButton(onClick = { open = false }) { Text(t("Cancel")) } },
        dismissButton = if (clear && value.isNotEmpty()) ({ TextButton(onClick = { set(""); open = false }) { Text(t("Clear")) } }) else null,
    )
}

/**
 * `likert`: the choices in one row, a dot above each label — Survey123's likert control; one under another when a
 * label is too long to share a row (ux review 54, #7).
 */
@Composable
private fun Likert(choices: List<Pair<String, String>>, value: String, enabled: Boolean, set: (String) -> Unit) {
    if (choices.any { it.second.length > 10 } || choices.size > 5) {
        choices.forEach { (name, label) -> ChoiceRow(label, selected = value == name, multi = false, enabled = enabled) { set(name) } }
        return
    }
    Row(Modifier.fillMaxWidth()) {
        choices.forEach { (name, label) ->
            Column(
                Modifier.weight(1f).heightIn(min = 72.dp).clip(RoundedCornerShape(8.dp))
                    .background(if (value == name) AccentSoft else Color.Transparent)
                    .selectable(selected = value == name, enabled = enabled, role = Role.RadioButton) { set(name) }.padding(vertical = 6.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                RadioButton(selected = value == name, onClick = null, enabled = enabled)
                Spacer(Modifier.height(4.dp))
                Text(label, fontSize = 15.sp, color = if (value == name) Accent else Ink, maxLines = 2,
                    textAlign = androidx.compose.ui.text.style.TextAlign.Center)
            }
        }
    }
}

@Composable
private fun RangeField(q: Question, value: String, readOnly: Boolean, set: (String) -> Unit) {
    val start = q.parameters["start"]?.toDoubleOrNull() ?: 1.0
    val end = q.parameters["end"]?.toDoubleOrNull() ?: 10.0
    val step = q.parameters["step"]?.toDoubleOrNull()?.let { kotlin.math.abs(it) }?.takeIf { it > 0 } ?: 1.0
    val lo = minOf(start, end); val hi = maxOf(start, end)
    val steps = (((hi - lo) / step).roundToInt() - 1).coerceAtLeast(0)
    val v = value.toDoubleOrNull()
    fun show(d: Double) = if (d == kotlin.math.floor(d)) d.toLong().toString() else d.toString()
    Column {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(show(lo), color = Muted)
            Slider(
                value = (v ?: lo).toFloat(), onValueChange = { f -> set(show(lo + ((f - lo) / step).roundToInt() * step)) },
                valueRange = lo.toFloat()..hi.toFloat(), steps = steps, enabled = !readOnly,
                modifier = Modifier.weight(1f).padding(horizontal = 12.dp),
            )
            Text(show(hi), color = Muted)
        }
        Text(if (v == null) t("Not answered") else show(v), color = if (v == null) Muted else Accent, fontWeight = FontWeight.SemiBold)
    }
}

@Composable
private fun DateField(q: Question, value: String, readOnly: Boolean, set: (String) -> Unit) {
    val context = LocalContext.current
    val shown = when {
        value.isEmpty() -> ""
        q.type == "date" -> runCatching { LocalDate.parse(value.take(10)).format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)) }.getOrDefault(value)
        q.type == "time" -> runCatching { LocalTime.parse(value.take(8)).format(DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT)) }.getOrDefault(value)
        else -> runCatching { LocalDateTime.parse(value.take(19)).format(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT)) }.getOrDefault(value)
    }
    fun pickTime(date: LocalDate?) {
        val t = runCatching { LocalTime.parse(value.takeLast(8)) }.getOrDefault(LocalTime.now())
        TimePickerDialog(context, { _, h, m ->
            val time = LocalTime.of(h, m)
            set(if (date == null) Expr.timeOf(time) else LocalDateTime.of(date, time).toString().let { if (it.length == 16) "$it:00" else it })
        }, t.hour, t.minute, android.text.format.DateFormat.is24HourFormat(context)).show()
    }
    fun open() {
        if (readOnly) return
        if (q.type == "time") { pickTime(null); return }
        val d = runCatching { LocalDate.parse(value.take(10)) }.getOrDefault(LocalDate.now())
        DatePickerDialog(context, { _, y, m, day ->
            val picked = LocalDate.of(y, m + 1, day)
            if (q.type == "date") set(picked.toString()) else pickTime(picked)
        }, d.year, d.monthValue - 1, d.dayOfMonth).show()
    }
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(8.dp)).border(1.dp, Outline, RoundedCornerShape(8.dp))
            .clickable(enabled = !readOnly, role = Role.Button) { open() }.padding(14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(if (q.type == "time") Icons.Outlined.Schedule else Icons.Outlined.CalendarMonth, null, tint = Accent)
        Spacer(Modifier.width(12.dp))
        Text(shown.ifEmpty { if (q.type == "time") t("Choose a time") else t("Choose a date") }, color = if (shown.isEmpty()) Muted else Ink, fontSize = 16.sp)
        if (value.isNotEmpty() && !readOnly) {
            Spacer(Modifier.weight(1f))
            TextButton(onClick = { set("") }) { Text(t("Clear")) }
        }
    }
}

/** A point from the device's own location, `lat lon alt accuracy` as XLSForm stores a geopoint. */
@Composable
private fun GeopointField(value: String, readOnly: Boolean, required: Boolean, toMap: ((String, (String) -> Unit) -> Unit)?, set: (String) -> Unit) {
    var note by remember { mutableStateOf<String?>(null) }
    val locator = rememberLocator(failed = { note = it }) { loc ->
        note = null
        set("%.7f %.7f %.1f %.1f".format(Locale.ROOT, loc.latitude, loc.longitude, loc.altitude, loc.accuracy))
    }

    val p = value.trim().split(Regex("\\s+")).mapNotNull { it.toDoubleOrNull() }
    Column {
        if (p.size >= 2) {
            Text(coordinates(p[0], p[1], 6), fontSize = 16.sp, color = Ink, fontWeight = FontWeight.Medium)
            // A place pointed at on a map has no accuracy to speak of.
            if (p.size >= 4 && p[3] > 0) Text(t("Accuracy ±{0} m", p[3].roundToInt()), color = Muted, fontSize = 13.sp)
            Spacer(Modifier.height(8.dp))
        }
        if (!readOnly) Buttons {
            if (toMap != null) OutlinedButton(onClick = { note = null; toMap(value, set) }, enabled = !locator.busy, shape = RoundedCornerShape(10.dp)) { Text(t("Change on the map")) }
            OutlinedButton(onClick = { note = null; locator.start() }, enabled = !locator.busy, shape = RoundedCornerShape(10.dp)) {
                if (locator.busy) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
                else Icon(Icons.Outlined.MyLocation, null)
                Spacer(Modifier.width(8.dp))
                Text(if (p.size >= 2) (if (toMap != null) t("Use my position instead") else t("Update my position")) else t("Use my position"))
            }
            if (p.size >= 2 && !(required && toMap != null)) TextButton(onClick = { set("") }) { Text(t("Clear")) }
        }
        Said(note ?: "", bad = true)
    }
}

/**
 * `rank`: Survey123's Ranking (ADR-362 §5.15), as `fill.js` `rankWidget` draws it. Every choice is shown in an order with
 * its place, and the answer is the names in that order joined by commas. An order nobody touched is not an answer: the
 * person moves a choice, or presses Keep this order. Move up and Move down are buttons, so TalkBack reaches them.
 */
@Composable
private fun RankField(c: Ctx, inst: Instance, q: Question, value: String, readOnly: Boolean, set: (String) -> Unit) {
    val choices = c.state.choices(inst, q)
    val names = choices.map { it.name }
    val labels = choices.associate { it.name to plain(c.state.label(it.labels)) }
    val given = value.split(',').map { it.trim() }.filter { it.isNotEmpty() && it in names }.distinct()
    val order = given + names.filter { it !in given }
    var said by remember { mutableStateOf("") }

    fun move(i: Int, by: Int) {
        val to = i + by
        if (to < 0 || to >= order.size) return
        val next = order.toMutableList(); val name = next.removeAt(i); next.add(to, name)
        set(next.joinToString(","))
        said = t("{0}, position {1} of {2}.", labels[name] ?: name, to + 1, order.size)
    }

    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        order.forEachIndexed { i, name ->
            val words = labels[name] ?: name
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).border(1.dp, Line, RoundedCornerShape(10.dp))
                    .padding(start = 12.dp, end = 4.dp, top = 2.dp, bottom = 2.dp),
            ) {
                Text("${i + 1}", color = Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.width(28.dp))
                Text(words, color = Ink, fontSize = 16.sp, modifier = Modifier.weight(1f).padding(vertical = 10.dp))
                if (!readOnly) {
                    IconButton(onClick = { move(i, -1) }, enabled = i > 0) { Icon(Icons.Outlined.KeyboardArrowUp, t("Move {0} up", words)) }
                    IconButton(onClick = { move(i, 1) }, enabled = i < order.size - 1) { Icon(Icons.Outlined.KeyboardArrowDown, t("Move {0} down", words)) }
                }
            }
        }
        if (value.isEmpty() && !readOnly) Text(t("Not answered yet. Move a choice, or press Keep this order."), color = Muted, fontSize = 14.sp)
        if (!readOnly) Buttons {
            TextButton(onClick = { set(order.joinToString(",")); said = t("The order is kept as your answer.") }) { Text(t("Keep this order")) }
            if (value.isNotEmpty()) TextButton(onClick = { set(""); said = t("The order is cleared. This question is not answered.") }) { Text(t("Clear the order")) }
        }
        Box(Modifier.semantics { liveRegion = LiveRegionMode.Polite; if (said.isNotEmpty()) contentDescription = said })
    }
}

/**
 * `audio`, `video` and `file`: a file from the device, or for `video` a recording from the camera, copied into the app's
 * storage and sent as the row's attachment, as a photo is.
 */
@Composable
private fun FileField(c: Ctx, inst: Instance, q: Question, readOnly: Boolean) {
    val context = LocalContext.current
    val file = c.state.fileOf(inst, q)
    var pending by remember { mutableStateOf<File?>(null) }

    fun keep(f: File, type: String) { c.state.attach(inst, q, Attached(f.absolutePath, "${q.name}-${f.name}", type)); c.changed() }

    var said by remember { mutableStateOf("") }
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri: Uri? ->
        if (uri != null) {
            val chosen = copyIn(context, uri, c.media)
            if (chosen == null) said = t("The file could not be read.") else { said = ""; keep(chosen.file, chosen.type) }
        }
    }
    val camera = rememberGate(Manifest.permission.CAMERA) { said = t("Camera permission was not given. Choose a file instead.") }
    val record = rememberLauncherForActivityResult(ActivityResultContracts.CaptureVideo()) { ok ->
        val f = pending
        if (ok && f != null && f.length() > 0) keep(f, "video/mp4") else f?.delete()
        pending = null
    }

    Column {
        if (file != null) {
            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp))
                .border(1.dp, Line, RoundedCornerShape(10.dp)).padding(12.dp)) {
                Icon(when (q.type) { "audio" -> Icons.Outlined.Mic; "video" -> Icons.Outlined.Videocam; else -> Icons.Outlined.AttachFile }, null, tint = Muted)
                Spacer(Modifier.width(10.dp))
                Column(Modifier.weight(1f)) {
                    Text(file.name.removePrefix(q.name + "-").substringAfter('-'), color = Ink, fontSize = 15.sp)
                    Text(latinDigits(android.text.format.Formatter.formatShortFileSize(context, File(file.path).length())), color = Muted, fontSize = 13.sp)
                }
            }
            Spacer(Modifier.height(8.dp))
        }
        if (q.type == "audio") AudioControls(c, inst, q, file, readOnly) { said = it }
        if (!readOnly) Buttons {
            if (q.type == "video") OutlinedButton(onClick = {
                camera {
                    val f = File(c.media, UUID.randomUUID().toString() + ".mp4").also { pending = it }
                    runCatching { record.launch(FileProvider.getUriForFile(context, context.packageName + ".files", f)) }
                        .onFailure { said = t("No camera was found. Choose a file instead.") }
                }
            }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.Videocam, null); Spacer(Modifier.width(6.dp)); Text(t("Record video")) }
            OutlinedButton(onClick = {
                pick.launch(when (q.type) { "audio" -> "audio/*"; "video" -> "video/*"; else -> "*/*" })
            }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.AttachFile, null); Spacer(Modifier.width(6.dp)); Text(t("Choose a file")) }
            if (file != null) TextButton(onClick = { File(file.path).delete(); c.state.attach(inst, q, null); c.changed(); said = "" }) { Text(t("Remove")) }
        }
        Said(said)
    }
}

/**
 * Recording an audio answer in the app, and hearing it back: `fill.js` `audioRecorderNode`. It stops at the form's
 * `max-duration`, or after ten minutes, and when the app is left, and what was recorded until then is kept.
 */
@Composable
private fun AudioControls(c: Ctx, inst: Instance, q: Question, file: Attached?, readOnly: Boolean, said: (String) -> Unit) {
    val context = LocalContext.current
    val limit = q.maxDuration ?: Recording.DEFAULT_LIMIT
    var session by remember { mutableStateOf<Recorder?>(null) }
    var seconds by remember { mutableStateOf(0L) }
    var playing by remember { mutableStateOf(false) }
    val player = remember { Player { playing = it } }
    val changed by rememberUpdatedState(c.changed)

    fun start() {
        player.stop()
        session = Recorder.start(context, c.media, limit) { f, how ->
            session = null
            if (f == null) said(t("Nothing was recorded.")) else {
                val old = c.state.fileOf(inst, q)
                c.state.attach(inst, q, Attached(f.absolutePath, Recording.name(q.name, java.time.Instant.now()), Recording.TYPE))
                old?.let { File(it.path).delete() }
                changed()
                said(when (how) {
                    Ended.LIMIT -> t("Recording stopped at the time limit and saved.")
                    Ended.LEFT -> t("Recording stopped because you left the app, and saved.")
                    Ended.DONE -> t("Recording saved.")
                })
            }
        }
        seconds = 0
        said(if (session == null) t("The microphone could not be started. Choose a recording instead.") else t("Recording. Press Stop recording to finish."))
    }
    val gate = rememberGate(Manifest.permission.RECORD_AUDIO) { said(t("Microphone permission was refused. Choose a recording instead.")) }
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { session?.stop(Ended.LEFT); player.stop() }
    DisposableEffect(Unit) { onDispose { session?.stop(Ended.LEFT); player.stop() } }
    LaunchedEffect(session) { while (session != null) { seconds = session?.seconds ?: 0; delay(500) } }

    val microphone = remember { context.packageManager.hasSystemFeature(PackageManager.FEATURE_MICROPHONE) }
    if (!microphone && !readOnly) Text(t("No microphone was found. Choose a recording instead."), color = Muted, fontSize = 13.sp)
    Buttons {
        if (microphone && !readOnly) {
            if (session == null) OutlinedButton(onClick = { gate { start() } }, shape = RoundedCornerShape(10.dp)) {
                Icon(Icons.Outlined.Mic, null); Spacer(Modifier.width(6.dp)); Text(t("Record"))
            } else Button(onClick = { session?.stop(Ended.DONE) }, shape = RoundedCornerShape(10.dp)) {
                Icon(Icons.Outlined.Stop, null); Spacer(Modifier.width(6.dp)); Text(t("Stop recording"))
            }
        }
        if (file != null && session == null) OutlinedButton(onClick = {
            if (playing) player.stop() else if (!player.start(file.path)) said(t("This file could not be played."))
        }, shape = RoundedCornerShape(10.dp)) {
            Icon(if (playing) Icons.Outlined.Stop else Icons.Outlined.PlayArrow, null); Spacer(Modifier.width(6.dp)); Text(if (playing) t("Stop") else t("Play"))
        }
    }
    if (microphone && !readOnly) Text(
        if (session != null) Recording.clock(seconds) + " / " + Recording.clock(limit.toLong()) else t("Longest recording: {0}", Recording.clock(limit.toLong())),
        color = Muted, fontSize = 13.sp, modifier = Modifier.padding(bottom = 6.dp),
    )
}
