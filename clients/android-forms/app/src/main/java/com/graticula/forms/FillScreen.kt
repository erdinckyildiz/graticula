package com.graticula.forms

import android.Manifest
import androidx.compose.material.icons.outlined.Videocam
import androidx.compose.material.icons.outlined.Mic
import androidx.compose.material.icons.outlined.KeyboardArrowUp
import androidx.compose.material.icons.outlined.KeyboardArrowDown
import androidx.compose.material.icons.outlined.AttachFile
import android.provider.OpenableColumns
import android.app.DatePickerDialog
import android.app.TimePickerDialog
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.BitmapFactory
import android.location.LocationManager
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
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
import androidx.compose.material.icons.outlined.Image
import androidx.compose.material.icons.outlined.MyLocation
import androidx.compose.material.icons.outlined.PhotoCamera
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
import androidx.compose.material3.OutlinedButton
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
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.layout.positionInWindow
import kotlinx.coroutines.launch
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.IntSize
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
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import androidx.core.location.LocationManagerCompat
import java.io.File
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.Locale
import java.util.UUID
import kotlin.math.roundToInt

/** Labels may carry XLSForm's Markdown and a little HTML; the first slice shows their text. */
fun plain(s: String) = s.replace(Regex("<[^>]+>"), "").replace(Regex("[*_#`]"), "").trim()

/** What one question's control needs from the screen around it. */
class Ctx(
    val state: FormState, val version: Int, val showProblems: Boolean, val changed: () -> Unit, val media: File,
    val positions: MutableMap<String, Float>,
)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FillScreen(app: MainActivity, item: Api.Item, form: FormDoc, draft: String? = null) {
    // The draft's name: a new submission gets one at once, so every change from the first is kept (ux review 54, #4).
    val draftName = remember(form) { draft ?: UUID.randomUUID().toString() }
    val state = remember(form) {
        FormState(form, Locale.getDefault().language, app.account.username ?: "").also { st ->
            draft?.let { d -> app.store.drafts(form.id).firstOrNull { it.file.nameWithoutExtension == d }?.let { st.load(it.json) } }
        }
    }
    var version by remember { mutableIntStateOf(0) }
    var showProblems by remember { mutableStateOf(false) }
    var sending by remember { mutableStateOf(false) }
    var leave by remember { mutableStateOf(false) }
    var refused by remember { mutableStateOf<String?>(null) }
    val scroll = rememberScrollState()
    val positions = remember { HashMap<String, Float>() }
    val scope = androidx.compose.runtime.rememberCoroutineScope()

    fun dirty() = state.root.answered()
    fun keepDraft() { if (dirty()) app.store.saveDraft(draftName, state.save()) }
    fun dropDraft() { app.store.drafts(form.id).filter { it.file.nameWithoutExtension == draftName }.forEach { app.store.discard(it) } }
    fun changed() { version++; keepDraft() }

    fun submit() {
        showProblems = true
        version++
        val first = state.problems().firstOrNull()
        if (first != null) {
            // To the first question that needs attention, as Survey123 does.
            positions[first.first.id + "/" + first.second.name]?.let { y ->
                scope.launch { scroll.animateScrollTo((scroll.value + y - 400f).toInt().coerceAtLeast(0)) }
            }
            return
        }
        sending = true
        app.launch {
            val kept = app.store.queue(state.record())
            dropDraft()
            try {
                app.api.send(kept.json) { app.store.save(kept) }
                app.store.markSent(kept)
                app.replace(Screen.Done(item, queued = false, message = form.thankYou?.let { plain(it) }))
            } catch (e: Offline) {
                app.replace(Screen.Done(item, queued = true, message = null))
            } catch (e: Exception) {
                app.store.markFailed(kept, e.message ?: t("Refused."))
                refused = e.message
            } finally { sending = false }
        }
    }

    androidx.activity.compose.BackHandler { if (!dirty()) app.pop() else leave = true }

    val ctx = Ctx(state, version, showProblems, { changed() }, app.store.media, positions)

    Scaffold(
        containerColor = Page,
        topBar = {
            TopAppBar(
                title = { Text(form.title, fontWeight = FontWeight.SemiBold, maxLines = 1) },
                navigationIcon = { IconButton(onClick = { if (!dirty()) app.pop() else leave = true }) { Icon(Icons.Filled.Close, t("Close")) } },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, navigationIconContentColor = Color.White),
            )
        },
        bottomBar = {
            Surface(color = Color.White, shadowElevation = 8.dp) {
                Column(Modifier.navigationBarsPadding().padding(16.dp)) {
                    val count = if (showProblems) state.problems().size.also { version } else 0
                    if (count > 0) {
                        Text(
                            if (count == 1) t("1 question needs your attention.") else t("{0} questions need your attention.", count),
                            color = Bad, fontSize = 14.sp,
                            modifier = Modifier.padding(bottom = 8.dp).semantics { liveRegion = LiveRegionMode.Polite },
                        )
                    }
                    Button(onClick = { submit() }, enabled = !sending, modifier = Modifier.fillMaxWidth().height(56.dp), shape = RoundedCornerShape(10.dp)) {
                        if (sending) CircularProgressIndicator(Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
                        else Text(t("Submit"), fontSize = 16.sp)
                    }
                }
            }
        },
    ) { pad ->
        Column(
            Modifier.fillMaxSize().padding(pad).imePadding().verticalScroll(scroll).padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            if (app.account.signedIn) {
                Text(t("Signed in as {0}", app.account.username) + (app.account.role?.let { " · " + t(it) } ?: ""), color = Muted, fontSize = 13.sp)
            }
            Nodes(ctx, state.root, form.root.body)
            Spacer(Modifier.height(24.dp))
        }
    }

    if (leave) {
        AlertDialog(
            onDismissRequest = { leave = false },
            title = { Text(t("Leave this form?")) },
            text = { Text(t("Keep it as a draft to finish later, or discard your answers.")) },
            confirmButton = { TextButton(onClick = { leave = false; keepDraft(); app.pop() }) { Text(t("Keep as draft")) } },
            dismissButton = {
                Row {
                    TextButton(onClick = { leave = false; dropDraft(); app.pop() }) { Text(t("Discard"), color = Bad) }
                    TextButton(onClick = { leave = false }) { Text(t("Keep filling in")) }
                }
            },
        )
    }
    refused?.let { msg ->
        AlertDialog(
            onDismissRequest = { refused = null },
            title = { Text(t("Not sent")) },
            text = { Text(t("{0}\n\nIt is kept in the Outbox.", msg)) },
            confirmButton = { TextButton(onClick = { refused = null; app.pop() }) { Text("OK") } },
        )
    }
}

@Composable
private fun Nodes(c: Ctx, inst: Instance, nodes: List<FormNode>) {
    nodes.forEach { n ->
        if (!c.state.shown(inst, n)) return@forEach
        when (n) {
            is Group -> if (n.repeat) RepeatBlock(c, inst, n) else {
                val label = plain(c.state.text(inst, n.labels))
                if (label.isNotEmpty()) Text(
                    label, fontWeight = FontWeight.SemiBold, fontSize = 20.sp, color = Ink,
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
                            t("{0} {1} of {2}", title, i + 1, items.size), color = Ink, fontWeight = FontWeight.SemiBold, fontSize = 17.sp,
                            modifier = Modifier.weight(1f).semantics { heading() },
                        )
                        if (!counted && (items.size > 1 || child.answered())) {
                            IconButton(onClick = {
                                c.state.removeItem(inst, g, child)
                                if (items.size <= 1) c.state.addItem(inst, g)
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
                Icon(Icons.Filled.Add, null); Spacer(Modifier.width(6.dp)); Text(t("Add {0}", title))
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
    val label = plain(state.text(inst, q.labels))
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
                    value = value, onValueChange = { set(it) }, readOnly = readOnly,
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
                        if ("likert" in q.appearance) Likert(choices.map { it.name to plain(state.label(it.labels)) }, value, !readOnly) { set(it) }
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
                "geopoint" -> Box(group) { GeopointField(value, readOnly) { set(it) } }
                "image" -> Box(group) { if ("signature" in q.appearance) SignatureField(c, inst, q) else ImageField(c, inst, q) }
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
private fun GeopointField(value: String, readOnly: Boolean, set: (String) -> Unit) {
    val context = LocalContext.current
    var busy by remember { mutableStateOf(false) }
    var note by remember { mutableStateOf<String?>(null) }

    fun locate() {
        val lm = context.getSystemService(Context.LOCATION_SERVICE) as LocationManager
        val provider = listOf(LocationManager.GPS_PROVIDER, LocationManager.NETWORK_PROVIDER, LocationManager.FUSED_PROVIDER)
            .firstOrNull { runCatching { lm.isProviderEnabled(it) }.getOrDefault(false) }
        if (provider == null) { note = t("Location is off on this device."); return }
        busy = true; note = null
        try {
            LocationManagerCompat.getCurrentLocation(lm, provider, null as android.os.CancellationSignal?, ContextCompat.getMainExecutor(context)) { loc: android.location.Location? ->
                busy = false
                if (loc == null) note = t("The device did not find its position. Try again in the open.")
                else set("%.7f %.7f %.1f %.1f".format(Locale.ROOT, loc.latitude, loc.longitude, loc.altitude, loc.accuracy))
            }
        } catch (e: SecurityException) { busy = false; note = t("Location permission was not given.") }
    }

    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { granted ->
        if (granted.values.any { it }) locate() else note = t("Location permission was not given.")
    }

    val p = value.trim().split(Regex("\\s+")).mapNotNull { it.toDoubleOrNull() }
    Column {
        if (p.size >= 2) {
            Text("%.6f, %.6f".format(Locale.ROOT, p[0], p[1]), fontSize = 16.sp, color = Ink, fontWeight = FontWeight.Medium)
            if (p.size >= 4) Text(t("Accuracy ±{0} m", p[3].roundToInt()), color = Muted, fontSize = 13.sp)
            Spacer(Modifier.height(8.dp))
        }
        if (!readOnly) Row(verticalAlignment = Alignment.CenterVertically) {
            OutlinedButton(onClick = {
                val fine = ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_FINE_LOCATION) == PackageManager.PERMISSION_GRANTED
                val coarse = ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED
                if (fine || coarse) locate()
                else ask.launch(arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION))
            }, enabled = !busy, shape = RoundedCornerShape(10.dp)) {
                if (busy) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
                else Icon(Icons.Outlined.MyLocation, null)
                Spacer(Modifier.width(8.dp))
                Text(if (p.size >= 2) t("Update my position") else t("Use my position"))
            }
            if (p.size >= 2) TextButton(onClick = { set("") }) { Text(t("Clear")) }
        }
        note?.let { Spacer(Modifier.height(6.dp)); Text(it, color = Bad, fontSize = 14.sp) }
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
        if (!readOnly) Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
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

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri: Uri? ->
        if (uri != null) {
            val resolver = context.contentResolver
            var name = uri.lastPathSegment ?: "file"
            resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { cur ->
                if (cur.moveToFirst()) cur.getString(0)?.let { name = it }
            }
            val safe = name.replace(Regex("[^A-Za-z0-9._-]"), "_").takeLast(80)
            val f = File(c.media, UUID.randomUUID().toString().take(8) + "-" + safe)
            resolver.openInputStream(uri)?.use { input -> f.outputStream().use { input.copyTo(it) } }
            keep(f, resolver.getType(uri) ?: "application/octet-stream")
        }
    }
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
                    Text(android.text.format.Formatter.formatShortFileSize(context, File(file.path).length()), color = Muted, fontSize = 13.sp)
                }
            }
            Spacer(Modifier.height(8.dp))
        }
        if (!readOnly) Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            if (q.type == "video") OutlinedButton(onClick = {
                val f = File(c.media, UUID.randomUUID().toString() + ".mp4").also { pending = it }
                record.launch(FileProvider.getUriForFile(context, context.packageName + ".files", f))
            }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.Videocam, null); Spacer(Modifier.width(6.dp)); Text(t("Record video")) }
            OutlinedButton(onClick = {
                pick.launch(when (q.type) { "audio" -> "audio/*"; "video" -> "video/*"; else -> "*/*" })
            }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.AttachFile, null); Spacer(Modifier.width(6.dp)); Text(t("Choose a file")) }
            if (file != null) TextButton(onClick = { File(file.path).delete(); c.state.attach(inst, q, null); c.changed() }) { Text(t("Remove")) }
        }
    }
}

/** A photo from the camera or the gallery, copied into the app's storage until its submission is sent. */
@Composable
private fun ImageField(c: Ctx, inst: Instance, q: Question) {
    val context = LocalContext.current
    val file = c.state.fileOf(inst, q)
    var pending by remember { mutableStateOf<File?>(null) }

    fun keep(f: File) { c.state.attach(inst, q, Attached(f.absolutePath, "${q.name}-${f.name}", "image/jpeg")); c.changed() }

    val camera = rememberLauncherForActivityResult(ActivityResultContracts.TakePicture()) { ok ->
        val f = pending
        if (ok && f != null && f.length() > 0) keep(f) else f?.delete()
        pending = null
    }
    val gallery = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri: Uri? ->
        if (uri != null) {
            val f = File(c.media, UUID.randomUUID().toString() + ".jpg")
            context.contentResolver.openInputStream(uri)?.use { input -> f.outputStream().use { input.copyTo(it) } }
            keep(f)
        }
    }

    Column {
        if (file != null) {
            val bmp = remember(file.path) { BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = 4 }) }
            if (bmp != null) Image(
                bmp.asImageBitmap(), "Photo for ${q.name}", contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxWidth().heightIn(max = 220.dp).clip(RoundedCornerShape(10.dp)),
            )
            Spacer(Modifier.height(8.dp))
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = {
                val f = File(c.media, UUID.randomUUID().toString() + ".jpg").also { pending = it }
                camera.launch(FileProvider.getUriForFile(context, context.packageName + ".files", f))
            }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.PhotoCamera, null); Spacer(Modifier.width(6.dp)); Text(t("Camera")) }
            OutlinedButton(onClick = {
                gallery.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
            }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.Image, null); Spacer(Modifier.width(6.dp)); Text(t("Gallery")) }
            if (file != null) TextButton(onClick = { File(file.path).delete(); c.state.attach(inst, q, null); c.changed() }) { Text(t("Remove")) }
        }
    }
}

/** `signature`: a pad drawn with a finger, saved as a PNG when the person is done. */
@Composable
private fun SignatureField(c: Ctx, inst: Instance, q: Question) {
    val file = c.state.fileOf(inst, q)
    val strokes = remember { mutableStateListOf<List<Offset>>() }
    val current = remember { mutableStateListOf<Offset>() }
    var size by remember { mutableStateOf(IntSize.Zero) }

    fun save() {
        if (strokes.isEmpty() || size.width == 0) return
        val bmp = android.graphics.Bitmap.createBitmap(size.width, size.height, android.graphics.Bitmap.Config.ARGB_8888)
        val canvas = android.graphics.Canvas(bmp)
        canvas.drawColor(android.graphics.Color.WHITE)
        val paint = android.graphics.Paint().apply {
            color = android.graphics.Color.BLACK; strokeWidth = 6f; style = android.graphics.Paint.Style.STROKE
            strokeCap = android.graphics.Paint.Cap.ROUND; strokeJoin = android.graphics.Paint.Join.ROUND; isAntiAlias = true
        }
        strokes.forEach { s ->
            val path = android.graphics.Path()
            s.forEachIndexed { i, p -> if (i == 0) path.moveTo(p.x, p.y) else path.lineTo(p.x, p.y) }
            canvas.drawPath(path, paint)
        }
        val f = File(c.media, UUID.randomUUID().toString() + ".png")
        f.outputStream().use { bmp.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it) }
        c.state.attach(inst, q, Attached(f.absolutePath, "${q.name}-${f.name}", "image/png"))
        c.changed()
    }

    Column {
        if (file != null && strokes.isEmpty()) {
            val bmp = remember(file.path) { BitmapFactory.decodeFile(file.path) }
            if (bmp != null) Image(bmp.asImageBitmap(), t("Signature"), modifier = Modifier.fillMaxWidth().height(160.dp)
                .clip(RoundedCornerShape(10.dp)).border(1.dp, Line, RoundedCornerShape(10.dp)))
        } else {
            Canvas(
                Modifier.fillMaxWidth().height(160.dp).clip(RoundedCornerShape(10.dp)).background(Color.White)
                    .border(1.dp, Line, RoundedCornerShape(10.dp)).onSizeChanged { size = it }
                    .pointerInput(Unit) {
                        detectDragGestures(
                            onDragStart = { current.clear(); current.add(it) },
                            onDrag = { change, _ -> current.add(change.position) },
                            onDragEnd = { strokes.add(current.toList()); current.clear(); save() },
                        )
                    },
            ) {
                (strokes + listOf(current.toList())).forEach { s ->
                    if (s.size > 1) {
                        val path = Path().apply { moveTo(s[0].x, s[0].y); s.drop(1).forEach { lineTo(it.x, it.y) } }
                        drawPath(path, Ink, style = Stroke(width = 6f, cap = StrokeCap.Round, join = StrokeJoin.Round))
                    }
                }
            }
            if (strokes.isEmpty()) Text(t("Sign above with your finger."), color = Muted, fontSize = 13.sp, modifier = Modifier.padding(top = 6.dp))
        }
        if (file != null || strokes.isNotEmpty()) {
            TextButton(onClick = {
                strokes.clear(); file?.let { File(it.path).delete() }; c.state.attach(inst, q, null); c.changed()
            }) { Text(t("Clear signature")) }
        }
    }
}
