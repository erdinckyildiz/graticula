package com.graticula.field

import android.graphics.BitmapFactory
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.Logout
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.outlined.Inbox
import androidx.compose.material.icons.outlined.LocationOn
import androidx.compose.material.icons.outlined.Map
import androidx.compose.material.icons.outlined.TaskAlt
import androidx.compose.material3.*
import com.graticula.mobile.OutlinedButton
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.graticula.forms.Store
import com.graticula.forms.latinDigits
import com.graticula.mobile.*
import kotlinx.coroutines.launch
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

enum class Tab(val word: String, val icon: ImageVector) { MAPS("Maps", Icons.Outlined.Map), TASKS("Tasks", Icons.Outlined.TaskAlt), COLLECTED("Collected", Icons.Outlined.Inbox), SHARING("Location", Icons.Outlined.LocationOn) }

fun moment(at: Long): String = latinDigits(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT).withZone(ZoneId.systemDefault()).format(Instant.ofEpochMilli(at)))

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(at: MainActivity, leave: () -> Unit) {
    val app = at.app
    val s by app.state.collectAsStateWithLifecycle()
    val tick by app.collected.collectAsStateWithLifecycle()
    val waiting = remember(tick, at.front) { app.waiting().size }
    val refused = remember(tick, at.front) { app.waiting().count { it.message.isNotEmpty() } }
    val all by app.tasks.collectAsStateWithLifecycle()
    val mine = remember(all, tick, at.front) { app.tasksNow().count { it.mine } }
    val snack = remember { SnackbarHostState() }
    // Shown by what outlives this effect: saying it was heard begins the effect anew, which would take the words away at once.
    val saying = rememberCoroutineScope()
    LaunchedEffect(at.said) { at.said?.let { at.said = null; saying.launch { snack.currentSnackbarData?.dismiss(); snack.showSnackbar(it) } } }
    var menu by remember { mutableStateOf(false) }
    var leaving by remember { mutableStateOf(false) }
    BackHandler(enabled = at.tab != Tab.MAPS) { at.tab = Tab.MAPS }

    Scaffold(
        containerColor = Page,
        snackbarHost = { SnackbarHost(snack) },
        topBar = {
            TopAppBar(
                title = { Text(when (at.tab) { Tab.MAPS -> t("Maps"); Tab.TASKS -> t("Tasks"); Tab.COLLECTED -> t("Collected"); Tab.SHARING -> t("Location sharing") }, fontWeight = FontWeight.SemiBold, modifier = Modifier.semantics { heading() }) },
                actions = {
                    NewsButton(app.news, at::openBrowser)
                    Box {
                        IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, t("More")) }
                        DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                            DropdownMenuItem(text = { Text(t("Sign out")) }, leadingIcon = { Icon(Icons.AutoMirrored.Outlined.Logout, null) }, onClick = { menu = false; leaving = true })
                        }
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, actionIconContentColor = Color.White),
            )
        },
        bottomBar = {
            NavigationBar(containerColor = Color.White) {
                for (tab in Tab.entries) NavigationBarItem(
                    // The count is said with the tab itself: what a badge says is not heard where the tab has a word.
                    modifier = Modifier.semantics {
                        when {
                            tab == Tab.COLLECTED && waiting > 0 -> if (refused > 0) t("Not sent, to be corrected: {0}", refused) else t("Waiting to be sent: {0}", waiting)
                            tab == Tab.TASKS && mine > 0 -> t("Waiting for you: {0}", mine)
                            tab == Tab.SHARING && s.on -> t("You are sharing your location")
                            else -> null
                        }?.let { stateDescription = it }
                    },
                    selected = at.tab == tab, onClick = { at.tab = tab },
                    icon = {
                        BadgedBox(badge = {
                            if (tab == Tab.COLLECTED && waiting > 0) Badge(containerColor = if (refused > 0) Bad else Accent, contentColor = Color.White, modifier = Modifier.clearAndSetSemantics { }) { Count(waiting) }
                            else if (tab == Tab.TASKS && mine > 0) Badge(containerColor = Accent, contentColor = Color.White, modifier = Modifier.clearAndSetSemantics { }) { Count(mine) }
                            else if (tab == Tab.SHARING && s.on) Badge(containerColor = Good, modifier = Modifier.clearAndSetSemantics { })
                        }) { Icon(tab.icon, null) }
                    },
                    label = {
                        // Four words share the width: with very large letters they stop growing before one of them breaks.
                        val large = androidx.compose.ui.platform.LocalDensity.current.fontScale
                        Text(t(tab.word), textAlign = TextAlign.Center, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = (12f * minOf(1f, 1.3f / large)).sp)
                    },
                    colors = NavigationBarItemDefaults.colors(selectedIconColor = Accent, selectedTextColor = Accent, indicatorColor = AccentSoft, unselectedIconColor = Muted, unselectedTextColor = Muted),
                )
            }
        },
    ) { pad ->
        Box(Modifier.fillMaxSize().padding(pad)) {
            when (at.tab) { Tab.MAPS -> MapsTab(at); Tab.TASKS -> TasksTab(at, tick); Tab.COLLECTED -> CollectedTab(at, tick); Tab.SHARING -> ShareTab(at) }
        }
    }

    if (leaving) AlertDialog(
        onDismissRequest = { leaving = false },
        title = { Text(t("Sign out?")) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (s.on) Text(t("Sharing stops."))
                if (s.on || s.waiting > 0) Text(t("Positions that could not be sent are deleted from this phone."))
                app.areas.mine().let { a -> val size = Areas.size(a.sumOf { it.bytes }); val many = a.count { n -> n.instead == null || a.none { it.id == n.instead } }; if (many == 1) Text(t("The area on this phone ({0}) is deleted. To have it again you have to take it again.", size)) else if (many > 0) Text(t("The {0} areas on this phone ({1}) are deleted. To have them again you have to take them again.", many, size)) }
                if (waiting > 0) Text(if (waiting == 1) t("1 record has not been sent. It stays on this phone until you sign in here again.") else t("{0} records have not been sent. They stay on this phone until you sign in here again.", waiting))
                Text(t("You can sign in again at any time."))
            }
        },
        confirmButton = { TextButton(onClick = { leaving = false; leave() }) { Text(t("Sign out"), color = Bad) } },
        dismissButton = { TextButton(onClick = { leaving = false }) { Text(t("Cancel")) } },
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun MapsTab(at: MainActivity) {
    val app = at.app
    var list by remember { mutableStateOf(app.keptMaps()) }
    var busy by remember { mutableStateOf(true) }
    var problem by remember { mutableStateOf<String?>(null) }
    var ended by remember { mutableStateOf(false) }
    var away by remember { mutableStateOf(false) }
    var find by remember { mutableStateOf("") }
    var turn by remember { mutableIntStateOf(0) }
    val online by app.online.collectAsStateWithLifecycle()
    var pulled by remember { mutableIntStateOf(-1) }
    // Read again when the connection comes or goes, quietly: nobody asked for it.
    LaunchedEffect(turn, at.signIns, online) {
        busy = list.isEmpty() || pulled != turn; pulled = turn
        try { list = app.api.maps().also(app::keepMaps); problem = null; ended = false; away = false }
        catch (e: Offline) { away = true; problem = (if (app.areas.mine().any { it.whole }) t("No connection. The areas on this phone open without one.") else t("No connection. Opening a map needs one; a map that is already open goes on working without it.")).takeIf { list.isNotEmpty() } ?: t("No connection. Your maps appear here when there is one.") }
        catch (e: Refused) { away = false; ended = e.code == 498 || e.code == 401 || !app.account.signedIn; problem = if (ended) t("Your sign-in has ended. Sign in again.") else e.message }
        busy = false
    }
    // Looked for quietly while there is no connection, so that the list does not say so longer than it is true.
    LaunchedEffect(away) { while (away) { kotlinx.coroutines.delay(15_000); runCatching { app.api.maps() }.onSuccess { list = it.also(app::keepMaps); problem = null; away = false } } }
    val every by app.areas.list.collectAsStateWithLifecycle()
    val areas = every.filter { it.who == app.person }
    AreaNews(areas)
    // An area taken again is shown in the card of the one whose place it takes.
    val next = areas.mapNotNull { n -> n.instead?.let { it to n } }.toMap()
    val shown = list.filter { m -> find.isBlank() || listOf(m.title, m.owner, m.snippet ?: "").any { it.contains(find.trim(), ignoreCase = true) } }

    // What is said above the list comes into view, and not above its first map.
    val lines = androidx.compose.foundation.lazy.rememberLazyListState()
    LaunchedEffect(problem) { if (problem != null && lines.firstVisibleItemIndex <= 2) lines.scrollToItem(0) }
    Pulled(busy, { turn++ }) {
        LazyColumn(Modifier.fillMaxSize(), state = lines, contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            if (list.size > 7) item(key = "find") { OutlinedTextField(find, { find = it }, label = { Text(t("Find a map")) }, singleLine = true, modifier = Modifier.fillMaxWidth()) }
            problem?.let { item(key = "problem") { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) { Note(it, if (ended) Bad else Muted); if (ended) OutlinedButton(onClick = at::signInAgain) { Text(t("Sign in")) } else OutlinedButton(onClick = { turn++ }) { Text(t("Try again")) } } } }
            if (!busy && problem == null && list.isEmpty()) item(key = "none") { Box1 { Text(t("No maps yet"), fontWeight = FontWeight.SemiBold, color = Ink); Text(t("The web maps you may open appear here. They are made in Studio."), color = Muted) } }
            if (list.isNotEmpty() && shown.isEmpty()) item(key = "nothing") { Text(t("No map matches."), color = Muted) }
            if (areas.isNotEmpty()) { item(key = "here") { Heading(t("On this phone")) }; items(areas.filter { n -> n.instead == null || areas.none { it.id == n.instead } }, key = { "area-" + it.id }) { AreaCard(at, it, next[it.id]) }; if (shown.isNotEmpty()) item(key = "maps") { Heading(t("All maps")) } }
            items(shown, key = { it.id }) { MapCard(app, it, away && areas.none { a -> a.whole && a.map.id == it.id }) { at.open = app.opening(it) } }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun Pulled(busy: Boolean, again: () -> Unit, content: @Composable BoxScope.() -> Unit) =
    androidx.compose.material3.pulltorefresh.PullToRefreshBox(isRefreshing = busy, onRefresh = again, modifier = Modifier.fillMaxSize(), content = content)

/** Thumbnails already read, for as long as the app runs; a hundred at the most, as many as the list holds. */
private val pictures = android.util.LruCache<String, ImageBitmap>(100)

@Composable
private fun MapCard(app: FieldApp, item: MapItem, away: Boolean, open: () -> Unit) {
    val picture by produceState(pictures[item.id], item.id) {
        if (value == null) value = runCatching { app.api.thumbnail(item) }.getOrNull()?.let { b -> BitmapFactory.decodeByteArray(b, 0, b.size) }?.asImageBitmap()?.also { pictures.put(item.id, it) }
    }
    // Without a connection it cannot be opened, and it does not look as if it could.
    Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = if (away) Page else Color.White), border = if (away) androidx.compose.foundation.BorderStroke(1.dp, Line) else null, shape = RoundedCornerShape(12.dp)) {
        Row(Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = open).padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(84.dp, 56.dp).alpha(if (away) 0.45f else 1f).clip(RoundedCornerShape(8.dp)).background(AccentSoft), contentAlignment = Alignment.Center) {
                picture?.let { Image(it, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop) } ?: Icon(Icons.Outlined.Map, null, tint = Accent)
            }
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(whole(item.title), color = Ink, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                (item.snippet ?: item.owner).takeIf { it.isNotEmpty() }?.let { Text(it, color = Muted, fontSize = 14.sp, maxLines = 2, overflow = TextOverflow.Ellipsis) }
                if (away) Text(t("Needs a connection"), color = Ink, fontSize = 14.sp)
            }
        }
    }
}

// --------------------------------------------------------------------------------------------- what was collected

private fun mapOf(k: Store.Kept): MapItem? = k.json.optJSONObject("map")?.let { runCatching { MapItem.of(it) }.getOrNull() }

private fun taskOf(k: Store.Kept): Task? = k.json.optJSONObject("forTask")?.let(::Task)
private fun opens(k: Store.Kept) = mapOf(k) != null || taskOf(k) != null

@Composable
private fun CollectedTab(at: MainActivity, tick: Int) {
    val app = at.app
    var again by remember { mutableIntStateOf(0) }
    var busy by remember { mutableStateOf(false) }
    var said by remember { mutableStateOf<String?>(null) }
    var discarding by remember { mutableStateOf<Store.Kept?>(null) }
    val drafts = remember(tick, again, at.front) { app.drafts() }
    val waiting = remember(tick, again, at.front) { app.waiting().filter { !app.store.revised(it) }.sortedBy { it.created } }
    val sent = remember(tick, again, at.front) { app.store.sent().filter { it.json.optString("who") == app.person } }
    fun send() {
        busy = true; said = null
        at.launch {
            val reached = app.deliverAll(all = true)
            busy = false; again++
            said = if (!reached) t("No connection. What waits is sent when there is one.") else null
        }
    }
    // The step is no longer there, or the row: nothing that is done here sends it.
    fun over(k: Store.Kept) = k.message.isNotEmpty() && taskOf(k)?.let { task -> app.tasks.value.at > k.created && app.tasks.value.all.none { it.key == task.key } } == true
    fun open(k: Store.Kept, draft: String) { taskOf(k)?.let { at.task = it } ?: mapOf(k)?.let { at.open = app.opening(it, draft) } }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        if (drafts.isEmpty() && waiting.isEmpty() && sent.isEmpty()) item { Box1 { Text(t("Nothing collected yet"), fontWeight = FontWeight.SemiBold, color = Ink); Text(t("Open a map and press Add. What you collect waits here until it is sent."), color = Muted) } }
        if (!app.account.signedIn) item { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) { Note(t("Your sign-in has ended. Sign in again.")); OutlinedButton(onClick = at::signInAgain) { Text(t("Sign in")) } } }
        if (waiting.isNotEmpty()) {
            item { Heading(t("Waiting to be sent")) }
            item { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (!waiting.all(::over)) Button(onClick = ::send, enabled = !busy, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { com.graticula.mobile.Label(t("Send now"), busy) }
                said?.let { Note(it, Ink) }
            } }
            items(waiting, key = { it.file.path }) { k ->
                Record(k, k.created) {
                    if (k.message.isNotEmpty()) Note(t("Not sent: {0}", k.message))
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if ((k.message.isNotEmpty() || taskOf(k) != null) && k.json.has("answers") && (taskOf(k)?.let { task -> app.tasks.value.all.any { it.key == task.key } } ?: !app.store.arrived(k)) && opens(k)) TextButton(onClick = { open(k, k.file.nameWithoutExtension) }) { Text(if (k.message.isEmpty()) t("Change") else t("Correct")) }
                        TextButton(onClick = { discarding = k }, enabled = !busy) { if (over(k)) Text(t("Remove from the list")) else GiveUp(app, k) }
                    }
                }
            }
        }
        if (drafts.isNotEmpty()) {
            item { Heading(t("Drafts")) }
            items(drafts, key = { it.file.path }) { k ->
                Record(k, k.json.optLong("saved")) {
                    if (app.store.original(k.file.nameWithoutExtension) != null) Text(t("The earlier version waits until you finish this."), color = Ink, fontSize = 14.sp)
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (opens(k)) TextButton(onClick = { open(k, k.file.nameWithoutExtension) }) { Text(t("Go on")) }
                        TextButton(onClick = { discarding = k }) { GiveUp(app, k) }
                    }
                }
            }
        }
        if (sent.isNotEmpty()) {
            item { Heading(t("Sent")) }
            items(sent.take(50), key = { it.file.path }) { k -> Record(k, k.json.optLong("sentAt")) {} }
        }
    }

    discarding?.let { k -> DiscardDialog(app, k, over(k)) { discarding = null } }
}

private fun kindOf(app: FieldApp, k: Store.Kept) = Collecting.kind(k.json, k.file.parentFile?.name == "drafts" && app.store.original(k.file.nameWithoutExtension) != null)

private fun Store.Kept.isDraft() = file.parentFile?.name == "drafts"

/** What the button says that gives this up. */
@Composable
fun GiveUp(app: FieldApp, k: Store.Kept) {
    val kind = kindOf(app, k)
    Text(when (kind) { Collecting.Kind.DELETION -> t("Cancel deletion"); Collecting.Kind.MOVE -> t("Cancel move"); Collecting.Kind.CHANGE -> t("Cancel change"); Collecting.Kind.REVISION -> t("Discard changes"); Collecting.Kind.NEW -> t("Delete record"); Collecting.Kind.TASK -> if (k.isDraft()) t("Delete draft") else t("Do not send") },
        color = if (kind == Collecting.Kind.DELETION || kind == Collecting.Kind.MOVE) Accent else Bad)
}

/** Asks before something that was not sent is given up, and says what becomes of it: a new record is gone, a feature stays as it was. */
@Composable
fun DiscardDialog(app: FieldApp, k: Store.Kept, over: Boolean = false, close: () -> Unit) {
    val kind = kindOf(app, k); val title = k.json.optString("title")
    AlertDialog(
        onDismissRequest = close,
        title = { Text(if (over) t("Remove this from the list?") else when (kind) { Collecting.Kind.DELETION -> t("Cancel this deletion?"); Collecting.Kind.MOVE -> t("Cancel this move?"); Collecting.Kind.CHANGE -> t("Cancel this change?"); Collecting.Kind.REVISION -> t("Discard these changes?"); Collecting.Kind.NEW -> t("Delete this record?"); Collecting.Kind.TASK -> if (k.isDraft()) t("Delete this draft?") else t("Do not send this?") }) },
        text = { Text(if (over) t("What you entered is deleted from this phone. The job stays as it is now.") else when (kind) {
            Collecting.Kind.DELETION -> t("“{0}” is not deleted and stays on the map.", title); Collecting.Kind.MOVE -> t("“{0}” stays at its old place.", title)
            Collecting.Kind.CHANGE -> t("“{0}” stays as it is on the server.", title); Collecting.Kind.REVISION -> if (app.store.original(k.file.nameWithoutExtension)?.message.isNullOrEmpty()) t("“{0}” is sent as it was before.", title) else t("“{0}” stays as it was before.", title)
            Collecting.Kind.NEW -> t("“{0}” is deleted from this phone and is not sent.", title)
            Collecting.Kind.TASK -> t("What you entered is deleted from this phone, and “{0}” is as it was.", title)
        }) },
        confirmButton = { TextButton(onClick = { if (kind == Collecting.Kind.REVISION) app.store.discard(k) else app.store.giveUp(k); app.release(); close() }) { if (over) Text(t("Remove"), color = Bad) else GiveUp(app, k) } },
        dismissButton = { TextButton(onClick = close) { Text(if (kind == Collecting.Kind.NEW || kind == Collecting.Kind.TASK && k.isDraft()) t("Cancel") else if (kind == Collecting.Kind.TASK && !over) t("Keep it") else t("Go back")) } },
    )
}

@Composable
internal fun Heading(words: String) = Text(words, fontWeight = FontWeight.SemiBold, fontSize = 18.sp, color = Ink, modifier = Modifier.padding(top = 6.dp).semantics { heading() })

@Composable
private fun Record(k: Store.Kept, at: Long, more: @Composable ColumnScope.() -> Unit) = Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 12.dp)) {
        val done = k.json.has("sentAt"); val act = k.json.optJSONObject("task")?.optString("act") ?: if (k.json.has("forTask")) "draft" else ""
        val what = if (act.isNotEmpty()) when (act) { "finish" -> if (done) t("Finished") else t("To be finished"); "take" -> if (done) t("Taken") else t("To be taken"); "start" -> if (done) t("Started") else t("To be started"); "release" -> if (done) t("Given back") else t("To be given back"); else -> t("Task") } else if (k.json.optBoolean("deletes")) (if (k.json.has("sentAt")) t("Deleted") else t("To be deleted")) else if (k.json.has("editing") || k.json.optJSONArray("layers")?.optJSONObject(0)?.has("updates") == true) (if (k.json.has("sentAt")) t("Changed") else t("To be changed")) else if (k.json.has("layers")) (if (k.json.has("sentAt")) t("Added") else t("To be added")) else null
        Text(k.json.optString("title"), fontWeight = FontWeight.SemiBold, color = Ink)
        Text(joined(what, mapOf(k)?.title ?: taskOf(k)?.from, moment(at)), color = Muted, fontSize = 14.sp)
        more()
    }
}
