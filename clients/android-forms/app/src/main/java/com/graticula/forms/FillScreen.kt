package com.graticula.forms

import android.app.DatePickerDialog
import android.app.TimePickerDialog
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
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
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.outlined.CalendarMonth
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
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

/** Labels may carry XLSForm's Markdown and a little HTML; the first slice shows their text. */
fun plain(s: String) = s.replace(Regex("<[^>]+>"), "").replace(Regex("[*_#`]"), "").trim()

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FillScreen(app: MainActivity, item: Api.Item, form: FormDoc) {
    val state = remember(form) { FormState(form, java.util.Locale.getDefault().language, app.account.username ?: "") }
    var version by remember { mutableIntStateOf(0) }
    var showProblems by remember { mutableStateOf(false) }
    var sending by remember { mutableStateOf(false) }
    var leave by remember { mutableStateOf(false) }
    var refused by remember { mutableStateOf<String?>(null) }

    fun change(name: String, v: String) { state.set(name, v); version++ }

    fun submit() {
        showProblems = true
        if (state.problems().isNotEmpty()) { version++; return }
        sending = true
        app.launch {
            val kept = app.store.queue(state.record())
            try {
                app.api.submit(kept.json)
                app.store.markSent(kept)
                app.replace(Screen.Done(item, queued = false, message = form.thankYou?.let { plain(state.pick(mapOf("" to it))) }))
            } catch (e: Offline) {
                app.replace(Screen.Done(item, queued = true, message = null))
            } catch (e: Exception) {
                app.store.markFailed(kept, e.message ?: "Refused.")
                refused = e.message
            } finally { sending = false }
        }
    }

    androidx.activity.compose.BackHandler { if (state.touched.isEmpty()) app.pop() else leave = true }

    Scaffold(
        containerColor = Page,
        topBar = {
            TopAppBar(
                title = { Text(form.title, fontWeight = FontWeight.SemiBold, maxLines = 1) },
                navigationIcon = {
                    IconButton(onClick = { if (state.touched.isEmpty()) app.pop() else leave = true }) { Icon(Icons.Filled.Close, "Close") }
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, navigationIconContentColor = Color.White),
            )
        },
        bottomBar = {
            Surface(color = Color.White, shadowElevation = 8.dp) {
                Column(Modifier.navigationBarsPadding().padding(16.dp)) {
                    val count = if (showProblems) state.problems().size.also { version } else 0
                    if (count > 0) {
                        Text(
                            if (count == 1) "1 question needs your attention." else "$count questions need your attention.",
                            color = Bad, fontSize = 14.sp, modifier = Modifier.padding(bottom = 8.dp),
                        )
                    }
                    Button(onClick = { submit() }, enabled = !sending, modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp)) {
                        if (sending) CircularProgressIndicator(Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
                        else Text("Submit", fontSize = 16.sp)
                    }
                }
            }
        },
    ) { pad ->
        Column(
            Modifier.fillMaxSize().padding(pad).imePadding().verticalScroll(rememberScrollState()).padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            if (app.account.signedIn) {
                Text("Signed in as ${app.account.username}" + (app.account.role?.let { " · $it" } ?: ""), color = Muted, fontSize = 13.sp)
            }
            Nodes(state, form.root.body, version, showProblems, ::change)
            Spacer(Modifier.height(24.dp))
        }
    }

    if (leave) {
        AlertDialog(
            onDismissRequest = { leave = false },
            title = { Text("Leave this form?") },
            text = { Text("Your answers are not saved.") },
            confirmButton = { TextButton(onClick = { leave = false; app.pop() }) { Text("Leave") } },
            dismissButton = { TextButton(onClick = { leave = false }) { Text("Keep filling in") } },
        )
    }
    refused?.let { msg ->
        AlertDialog(
            onDismissRequest = { refused = null },
            title = { Text("Not sent") },
            text = { Text("$msg\n\nIt is kept in the Outbox.") },
            confirmButton = { TextButton(onClick = { refused = null; app.pop() }) { Text("OK") } },
        )
    }
}

@Composable
private fun Nodes(state: FormState, nodes: List<FormNode>, version: Int, showProblems: Boolean, change: (String, String) -> Unit) {
    nodes.forEach { n ->
        if (!state.shown(n)) return@forEach
        when (n) {
            is Group -> {
                val label = plain(state.label(n.labels))
                if (label.isNotEmpty()) Text(label, fontWeight = FontWeight.SemiBold, fontSize = 18.sp, color = Ink, modifier = Modifier.padding(top = 8.dp))
                Nodes(state, n.body, version, showProblems, change)
            }
            is Question -> if (n.type !in Supported.silent) QuestionCard(state, n, version, showProblems, change)
        }
    }
}

@Composable
private fun QuestionCard(state: FormState, q: Question, version: Int, showProblems: Boolean, change: (String, String) -> Unit) {
    val value = state.values[q.name] ?: ""
    val problem = if (showProblems || q.name in state.touched) state.problem(q).also { version } else null
    val readOnly = state.readOnly(q)
    Card(
        colors = CardDefaults.cardColors(containerColor = Color.White),
        shape = RoundedCornerShape(12.dp),
        border = if (problem != null) androidx.compose.foundation.BorderStroke(1.5.dp, Bad) else null,
    ) {
        Column(Modifier.fillMaxWidth().padding(16.dp)) {
            Row {
                Text(plain(state.label(q.labels)), fontWeight = FontWeight.Medium, fontSize = 16.sp, color = Ink, modifier = Modifier.weight(1f, fill = false))
                if (state.required(q)) Text(" *", color = Bad, fontSize = 16.sp)
            }
            plain(state.pick(q.hints)).takeIf { it.isNotEmpty() }?.let {
                Spacer(Modifier.height(2.dp)); Text(it, color = Muted, fontSize = 14.sp)
            }
            if (q.type != "note") Spacer(Modifier.height(10.dp))
            when (q.type) {
                "text", "integer", "decimal" -> OutlinedTextField(
                    value = value, onValueChange = { change(q.name, it) }, readOnly = readOnly,
                    singleLine = "multiline" !in q.appearance, minLines = if ("multiline" in q.appearance) 3 else 1,
                    keyboardOptions = KeyboardOptions(keyboardType = when (q.type) {
                        "integer" -> KeyboardType.Number; "decimal" -> KeyboardType.Decimal; else -> KeyboardType.Text
                    }),
                    modifier = Modifier.fillMaxWidth(),
                )
                "select_one" -> state.choices(q).forEach { c ->
                    ChoiceRow(plain(state.label(c.labels)), selected = value == c.name, multi = false, enabled = !readOnly) {
                        change(q.name, if (value == c.name && !state.required(q)) "" else c.name)
                    }
                }
                "select_multiple" -> {
                    val picked = value.split(" ").filter { it.isNotEmpty() }
                    state.choices(q).forEach { c ->
                        ChoiceRow(plain(state.label(c.labels)), selected = c.name in picked, multi = true, enabled = !readOnly) {
                            change(q.name, (if (c.name in picked) picked - c.name else picked + c.name).joinToString(" "))
                        }
                    }
                }
                "date", "time", "dateTime" -> DateField(q, value, readOnly) { change(q.name, it) }
            }
            problem?.let { Spacer(Modifier.height(8.dp)); Text(it, color = Bad, fontSize = 14.sp) }
        }
    }
}

@Composable
private fun ChoiceRow(label: String, selected: Boolean, multi: Boolean, enabled: Boolean, onClick: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp))
            .background(if (selected) AccentSoft else Color.Transparent)
            .clickable(enabled = enabled, onClick = onClick).padding(vertical = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (multi) Checkbox(checked = selected, onCheckedChange = null, enabled = enabled, modifier = Modifier.padding(12.dp))
        else RadioButton(selected = selected, onClick = null, enabled = enabled, modifier = Modifier.padding(12.dp))
        Text(label, fontSize = 16.sp, color = Ink)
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
        Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).background(Page).clickable { open() }.padding(14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(if (q.type == "time") Icons.Outlined.Schedule else Icons.Outlined.CalendarMonth, null, tint = Accent)
        Spacer(Modifier.width(12.dp))
        Text(shown.ifEmpty { if (q.type == "time") "Choose a time" else "Choose a date" }, color = if (shown.isEmpty()) Muted else Ink, fontSize = 16.sp)
        if (value.isNotEmpty() && !readOnly) {
            Spacer(Modifier.weight(1f))
            TextButton(onClick = { set("") }) { Text("Clear") }
        }
    }
}
