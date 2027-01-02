package com.graticula.field

import android.Manifest
import android.content.Context
import android.content.Intent
import android.location.Location
import android.location.LocationManager
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.OpenInNew
import androidx.compose.material.icons.outlined.Directions
import androidx.compose.material.icons.outlined.Map
import androidx.compose.material3.*
import com.graticula.mobile.OutlinedButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.graticula.forms.FillScreen
import com.graticula.forms.Filling
import com.graticula.forms.allowed
import com.graticula.forms.latinDigits
import com.graticula.mobile.*
import org.json.JSONObject
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.Locale

private fun day(d: LocalDate) = latinDigits(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM).format(d))
private fun weight(t: Task): String? = when (t.priority) { 1 -> t("Low priority"); 2 -> t("Medium priority"); 3 -> t("High priority"); 4 -> t("Critical priority"); else -> null }

/** The place the phone last knew, where the person has allowed it: enough to say what is near, and nothing is switched on for it. */
private fun lastPlace(c: Context): Pair<Double, Double>? {
    if (!c.allowed(Manifest.permission.ACCESS_FINE_LOCATION) && !c.allowed(Manifest.permission.ACCESS_COARSE_LOCATION)) return null
    val lm = c.getSystemService(LocationManager::class.java)
    return try { lm.getProviders(true).mapNotNull { lm.getLastKnownLocation(it) }.maxByOrNull(Location::getTime)?.let { it.longitude to it.latitude } } catch (e: SecurityException) { null }
}

private fun far(m: Double): String = "\u2068" + (if (m < 995) t("{0} m", "%d".format(Locale.ROOT, Math.round(m / 10) * 10)) else t("{0} km", (if (m < 9950) java.text.DecimalFormat("0.0", java.text.DecimalFormatSymbols(Locale.getDefault())) else java.text.DecimalFormat("0", java.text.DecimalFormatSymbols(Locale.getDefault()))).format(m / 1000).let(::latinDigits))) + "\u2069"

/** What waits for the person: their own first, then what anybody of theirs may take (ADR-401 §5.2). */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TasksTab(at: MainActivity, tick: Int) {
    val app = at.app
    val known by app.tasks.collectAsStateWithLifecycle()
    var busy by remember { mutableStateOf(true) }
    var problem by remember { mutableStateOf<String?>(null) }
    var ended by remember { mutableStateOf(false) }
    var away by remember { mutableStateOf(false) }
    var find by remember { mutableStateOf("") }
    var order by remember { mutableStateOf(Tasks.Order.DUE) }
    var turn by remember { mutableIntStateOf(0) }
    var may by remember(at.front) { mutableStateOf(at.allowed(Manifest.permission.ACCESS_FINE_LOCATION) || at.allowed(Manifest.permission.ACCESS_COARSE_LOCATION)) }
    val here = remember(at.front, turn, may, order) { lastPlace(at) }

    suspend fun ask() {
        try { app.refreshTasks(); problem = null; away = false; ended = false }
        catch (e: Offline) { away = true; ended = false; problem = if (app.tasks.value.at > 0) t("No connection. These are the tasks as of {0}. What you finish is sent when there is a connection.", moment(app.tasks.value.at)) else t("No connection. Tasks appear when you are connected.") }
        catch (e: Refused) { ended = e.code == 498 || e.code == 401 || !app.account.signedIn; problem = if (ended) t("Your sign-in has ended. Sign in again.") else e.message }
    }
    LaunchedEffect(turn, at.signIns) { busy = true; ask(); busy = false }
    LaunchedEffect(away) { while (away) { kotlinx.coroutines.delay(5_000); ask() } }

    val all = remember(known, tick, at.front) { app.tasksNow() }
    // A notification named one. The list is read first: the one on the phone may still be at the step before.
    LaunchedEffect(at.wanted) {
        val link = at.wanted ?: return@LaunchedEffect
        busy = true; ask(); busy = false
        val one = Tasks.linked(link, app.tasksNow())
        if (one.isNotEmpty()) { at.wanted = null; at.task = one.firstOrNull { it.mine } ?: one[0] } else { at.wanted = null; at.said = if (away) t("No connection. This task is not on this phone yet.") else t("This task no longer waits for you.") }
    }
    val drafts = remember(tick, at.front) { app.drafts().mapNotNull { it.json.optJSONObject("forTask")?.optString("key") }.toSet() }
    val today = LocalDate.now()
    val shown = Tasks.sorted(Tasks.find(all, find), today, order, here)
    val (own, others) = shown.partition { it.mine }
    val askPlace = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { may = it.values.any { v -> v }; if (!may) { order = Tasks.Order.DUE; at.said = t("Location permission was not given.") } }
    fun near() { order = Tasks.Order.NEAR; if (!may) askPlace.launch(arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION)) }

    val lines = androidx.compose.foundation.lazy.rememberLazyListState()
    LaunchedEffect(problem) { if (problem != null && lines.firstVisibleItemIndex <= 2) lines.scrollToItem(0) }
    // Another order begins at its top.
    LaunchedEffect(order) { lines.scrollToItem(0) }
    Pulled(busy, { turn++ }) {
        LazyColumn(Modifier.fillMaxSize(), state = lines, contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            problem?.let { item(key = "problem") { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) { Note(it, if (ended) Bad else Muted); if (ended) OutlinedButton(onClick = at::signInAgain) { Text(t("Sign in")) } } } }
            if (known.left.isNotEmpty()) item(key = "left") { Note(t("The tasks of these maps could not be read: {0}", known.left.joinToString(", "))) }
            if (all.size > 7) item(key = "find") { OutlinedTextField(find, { find = it }, label = { Text(t("Find a task")) }, singleLine = true, modifier = Modifier.fillMaxWidth()) }
            if (all.size > 1 && all.any { it.place != null }) item(key = "order") {
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    FilterChip(order == Tasks.Order.DUE, { order = Tasks.Order.DUE }, { Text(t("Most urgent first")) })
                    FilterChip(order == Tasks.Order.NEAR, ::near, { Text(t("Nearest first")) })
                }
            }
            if (order == Tasks.Order.NEAR && may && here == null) item(key = "nowhere") { Text(t("This phone does not know where it is yet."), color = Muted) }
            if (!busy && problem == null && all.isEmpty()) item(key = "none") { Box1 { Text(t("Nothing waits for you"), fontWeight = FontWeight.SemiBold, color = Ink); Text(t("Steps of workflows and tasks of maps appear here when they are given to you."), color = Muted) } }
            if (all.isNotEmpty() && shown.isEmpty()) item(key = "nothing") { Text(t("No task matches."), color = Muted) }
            if (own.isNotEmpty()) { item(key = "own") { Heading(t("Yours")) }; items(own, key = { it.key }) { TaskCard(it, today, here, it.key in drafts) { at.task = it } } }
            if (others.isNotEmpty()) { item(key = "others") { Heading(t("Anyone can take these")) }; items(others, key = { it.key }) { TaskCard(it, today, here, it.key in drafts) { at.task = it } } }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun TaskCard(task: Task, today: LocalDate, here: Pair<Double, Double>?, draft: Boolean, open: () -> Unit) {
    Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
        Column(Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = open).padding(horizontal = 16.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
            Text(whole(task.title), color = Ink, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(whole(task.about), color = Ink, fontWeight = FontWeight.Medium, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(whole(task.from), color = Muted, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                Due(task, today)
                weight(task)?.takeIf { task.priority > 2 }?.let { Text(it, color = Ink, fontSize = 14.sp, fontWeight = FontWeight.Medium) }
                task.place?.let { p -> here?.let { Text(far(Tasks.metres(it, p)), color = Muted, fontSize = 14.sp) } }
                if (draft) Text(t("Not finished yet"), color = Accent, fontSize = 14.sp) else if (task.begun && !task.job) Text(t("Started"), color = Good, fontSize = 14.sp)
            }
            task.raw.optString("refused").takeIf { it.isNotEmpty() }?.let { Text(t("Not sent: {0}", it), color = Bad, fontSize = 14.sp) }
        }
    }
}

@Composable
private fun Due(task: Task, today: LocalDate) { task.due?.let { d -> Text(if (task.overdue(today)) t("Overdue since {0}", day(d)) else if (d == today) t("Due today") else t("Due {0}", day(d)), color = if (task.overdue(today)) Bad else Ink, fontSize = 14.sp, fontWeight = if (task.overdue(today)) FontWeight.SemiBold else null) } }

/** One task: what it is, where it is, and the form that finishes it (ADR-401 §5.3). */
@Composable
fun TaskScreen(at: MainActivity, opened: Task) {
    val app = at.app; val me = app.account.username ?: ""
    val known by app.tasks.collectAsStateWithLifecycle(); val tick by app.collected.collectAsStateWithLifecycle()
    // As it is now: taken or begun meanwhile. The form is the one it was opened with, or what was entered would go with every refresh.
    val now = remember(known, tick) { app.tasksNow().firstOrNull { it.key == opened.key } ?: opened }
    val say = Tasks.Say(t("Photo"), t("photo"), t("Comment"), t("Notes"), t("Where it is"), t("More about the job"), t("Yes"), t("No"), t("another photo"))
    val form = remember { Tasks.form(opened, say) }
    // What was begun, or refused, goes on. What waits is held while it is open, or it would be sent under the form.
    val draft = remember {
        val begun = app.drafts().firstOrNull { it.json.optJSONObject("forTask")?.optString("key") == opened.key }
        (begun ?: app.waiting().firstOrNull { it.json.has("answers") && it.json.optJSONObject("task")?.optString("key") == opened.key })?.file?.nameWithoutExtension
    }
    var working by remember { mutableStateOf(false) }
    var problem by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(Unit) { if (draft != null && app.store.original(draft) != null && !app.hold(draft)) { at.said = t("It is being sent just now."); at.task = null } }
    fun close() { at.task = null; app.release() }

    // Where the job was planned is not where it was found to be: it is offered, and never filled in.
    val planned = if (opened.raw.optString("does") == "location") opened.place?.let { p -> com.graticula.forms.Vertices.text(listOf(com.graticula.forms.Vertex(p.second, p.first))) } else null

    fun move(act: String) {
        if (working) return
        working = true; problem = null
        at.launch {
            try {
                if (now.job) { app.api.move(now, act); app.refreshTasks() }
                else {
                    val kept = app.store.queue(Tasks.change(now, act, me).put("who", app.person).put("forTask", now.raw))
                    try { app.sendKept(kept); app.store.markSent(kept); app.tasksAfterSending() } catch (e: Offline) { at.said = t("Kept on this phone. It is sent when there is a connection.") } catch (e: Refused) { app.store.discard(kept); throw e } finally { app.collectedChanged() }
                }
                if (act == "release") at.task = null
            } catch (e: Offline) { problem = t("No connection. This needs one.") } catch (e: Refused) { problem = e.message } finally { working = false }
        }
    }

    FillScreen(
        Filling(
            app.account, app.store, at::launch, send = app::sendKept, leave = ::close,
            finished = { queued, _ -> at.said = if (!queued) t("Finished.") else if (app.account.signedIn) t("Kept on this phone. It is sent when there is a connection.") else t("Kept on this phone. It is sent when you sign in again."); close(); at.launch { app.tasksAfterSending() } },
            submit = t("Finish"), sends = opened.open,
            mark = { o -> o.put("who", app.person).put("forTask", opened.raw); if (o.has("layers")) { Tasks.finish(now, o, me); o.put("title", joined(opened.title, opened.about)) } else o.put("title", joined(opened.title, opened.about)) },
            head = { Head(at, now, working, problem, ::move) },
            // What is nobody's is taken before it is finished: otherwise one press ends a job that a colleague may be driving to.
            first = if (now.mine || !now.open) null else ({
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    problem?.let { Note(it) }
                    Button(onClick = { move("take") }, enabled = !working, modifier = Modifier.fillMaxWidth().heightIn(min = 56.dp), shape = RoundedCornerShape(10.dp)) { Label(t("I will do it"), working) }
                }
            }),
            empty = t("You have entered nothing. Finish it anyway?") to t("Finish"),
            offers = planned?.let { mapOf("place" to (t("The planned place is right") to it)) } ?: emptyMap(),
            bar = { if (opened.job) IconButton(onClick = { app.api.page("/studio/workflow.html?id=${opened.raw.getString("item")}#job=${opened.raw.optInt("number")}")?.let(at::openBrowser) }) { Icon(Icons.AutoMirrored.Outlined.OpenInNew, t("Open the job in the browser"), tint = Color.White) } },
        ),
        form, draft, { it.begin(Tasks.start(opened), null) },
    )
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Head(at: MainActivity, task: Task, working: Boolean, problem: String?, move: (String) -> Unit) {
    val app = at.app; val r = task.raw
    Box1 {
        Text(whole(task.about), color = Ink, fontWeight = FontWeight.SemiBold, fontSize = 18.sp, modifier = Modifier.semantics { heading() })
        Text(joined(task.from, weight(task)), color = Muted, fontSize = 14.sp)
        FlowRow(horizontalArrangement = Arrangement.spacedBy(12.dp)) { Due(task, LocalDate.now()); if (task.begun && !task.job) Text(t("Started"), color = Good, fontSize = 14.sp) }
        task.instructions?.takeIf { it != task.about && it != task.title }?.let { SelectionContainer { Text(com.graticula.forms.plain(it), color = Ink, lineHeight = 23.sp) } }
        val refused = r.optString("refused")
        if (refused.isNotEmpty()) Note(t("Not sent: {0}", refused))
        if (!task.open) Note(r.optJSONObject("map")?.optString("owner").let { if (it.isNullOrEmpty()) t("You may not change the layer of this task, so you can only read it.") else t("You may not change the layer of this task, so you can only read it. Ask {0}, whose map it is, to let you edit the layer.", it) }, Ink)
        r.optJSONArray("said")?.let { s -> for (i in maxOf(0, s.length() - 3) until s.length()) s.getJSONObject(i).let { c -> Column { Text(joined(c.optString("by"), moment(c.optLong("at"))), color = Muted, fontSize = 13.sp); Text(whole(c.optString("text")), color = Ink) } } }
        val url = r.optString("url").takeIf { task.job && it.startsWith("http") }
        val map = mapFor(app, task)
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            task.place?.let { (lon, lat) ->
                Act(Icons.Outlined.Directions, t("Directions")) {
                    val q = "%.6f,%.6f".format(Locale.ROOT, lat, lon)
                    runCatching { at.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("geo:$q?q=$q(" + Uri.encode(task.about) + ")"))) }.onFailure { at.openBrowser(Uri.parse("https://www.openstreetmap.org/directions?to=$q")) }
                }
            }
            if (map != null && (task.place != null || Tasks.mapOf(url) != null)) Act(Icons.Outlined.Map, t("Show on the map")) { at.open = app.opening(map, task = task) }
            if (url != null && Tasks.mapOf(url) == null) Act(Icons.AutoMirrored.Outlined.OpenInNew, t("Open what this step is about")) { at.openBrowser(Uri.parse(url)) }
        }
        if (task.open) FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            if (task.mine) {
                if (!task.job && !task.begun) Button(onClick = { move("start") }, enabled = !working, modifier = Modifier.heightIn(min = 48.dp), shape = RoundedCornerShape(10.dp)) { Label(t("Start"), working) }
                if (r.optBoolean("released") || !task.job) OutlinedButton(onClick = { move("release") }, enabled = !working, modifier = Modifier.heightIn(min = 48.dp), shape = RoundedCornerShape(10.dp)) { Text(t("Give it back")) }
            }
        }
        problem?.takeIf { task.mine }?.let { Note(it) }
        val files = remember(task) { app.api.files(task) }
        var unread by remember { mutableStateOf<String?>(null) }
        if (files.isNotEmpty()) Text(t("Files of this job"), color = Muted, fontSize = 14.sp)
        files.forEach { a -> FileRow(app, a, { unread = it }, 160.dp) { file -> try { at.startActivity(viewing(at, file, a.type)) } catch (e: android.content.ActivityNotFoundException) { unread = t("No app on this phone opens this file.") } } }
        unread?.let { Note(it) }
    }
}

/** The map a place is shown on: the one the step names or the task is of, else the one that was open last, else the first there is. */
private fun mapFor(app: FieldApp, task: Task): MapItem? {
    task.raw.optJSONObject("map")?.let { return MapItem.of(it) }
    Tasks.mapOf(task.raw.optString("url"))?.let { id -> return app.keptMaps().firstOrNull { it.id == id } ?: MapItem(id, task.about, "", null, null) }
    return app.lastMap ?: app.keptMaps().firstOrNull()
}

@Composable
private fun Act(icon: ImageVector, words: String, go: () -> Unit) = OutlinedButton(onClick = go, modifier = Modifier.heightIn(min = 48.dp), shape = RoundedCornerShape(10.dp)) { Icon(icon, null, Modifier.size(20.dp)); Spacer(Modifier.width(8.dp)); Text(words) }
