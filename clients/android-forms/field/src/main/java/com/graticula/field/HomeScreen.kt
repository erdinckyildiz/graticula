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
import androidx.compose.material3.*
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
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

enum class Tab(val word: String, val icon: ImageVector) { MAPS("Maps", Icons.Outlined.Map), COLLECTED("Collected", Icons.Outlined.Inbox), SHARING("Location", Icons.Outlined.LocationOn) }

fun moment(at: Long): String = latinDigits(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT).withZone(ZoneId.systemDefault()).format(Instant.ofEpochMilli(at)))

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(at: MainActivity, leave: () -> Unit) {
    val app = at.app
    val s by app.state.collectAsStateWithLifecycle()
    val tick by app.collected.collectAsStateWithLifecycle()
    val waiting = remember(tick, at.front) { app.waiting().size }
    var menu by remember { mutableStateOf(false) }
    var leaving by remember { mutableStateOf(false) }
    BackHandler(enabled = at.tab != Tab.MAPS) { at.tab = Tab.MAPS }

    Scaffold(
        containerColor = Page,
        topBar = {
            TopAppBar(
                title = { Text(when (at.tab) { Tab.MAPS -> t("Maps"); Tab.COLLECTED -> t("Collected"); Tab.SHARING -> t("Location sharing") }, fontWeight = FontWeight.SemiBold, modifier = Modifier.semantics { heading() }) },
                actions = {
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
                    selected = at.tab == tab, onClick = { at.tab = tab },
                    icon = {
                        BadgedBox(badge = {
                            if (tab == Tab.COLLECTED && waiting > 0) Badge(containerColor = Accent, contentColor = Color.White) { Text("$waiting") }
                            else if (tab == Tab.SHARING && s.on) Badge(containerColor = Good)
                        }) { Icon(tab.icon, null) }
                    },
                    label = { Text(t(tab.word), textAlign = TextAlign.Center) },
                    colors = NavigationBarItemDefaults.colors(selectedIconColor = Accent, selectedTextColor = Accent, indicatorColor = AccentSoft, unselectedIconColor = Muted, unselectedTextColor = Muted),
                )
            }
        },
    ) { pad ->
        Box(Modifier.fillMaxSize().padding(pad)) {
            when (at.tab) { Tab.MAPS -> MapsTab(at); Tab.COLLECTED -> CollectedTab(at, tick); Tab.SHARING -> ShareTab(at) }
        }
    }

    if (leaving) AlertDialog(
        onDismissRequest = { leaving = false },
        title = { Text(t("Sign out?")) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (s.on) Text(t("Sharing stops."))
                if (s.on || s.waiting > 0) Text(t("Positions that could not be sent are deleted from this phone."))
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
    var find by remember { mutableStateOf("") }
    var turn by remember { mutableIntStateOf(0) }
    LaunchedEffect(turn, at.signIns) {
        busy = true; problem = null; ended = false
        try { list = app.api.maps().also(app::keepMaps) }
        catch (e: Offline) { problem = t("No connection. These are the maps you last saw.").takeIf { list.isNotEmpty() } ?: t("No connection. Maps open when you are connected.") }
        catch (e: Refused) { ended = e.code == 498 || e.code == 401 || !app.account.signedIn; problem = if (ended) t("Your sign-in has ended. Sign in again.") else e.message }
        busy = false
    }
    val shown = list.filter { m -> find.isBlank() || listOf(m.title, m.owner, m.snippet ?: "").any { it.contains(find.trim(), ignoreCase = true) } }

    Pulled(busy, { turn++ }) {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            if (list.size > 7) item(key = "find") { OutlinedTextField(find, { find = it }, label = { Text(t("Find a map")) }, singleLine = true, modifier = Modifier.fillMaxWidth()) }
            problem?.let { item(key = "problem") { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) { Note(it, if (ended) Bad else Muted); if (ended) OutlinedButton(onClick = at::signInAgain) { Text(t("Sign in")) } else OutlinedButton(onClick = { turn++ }) { Text(t("Try again")) } } } }
            if (!busy && problem == null && list.isEmpty()) item(key = "none") { Box1 { Text(t("No maps yet"), fontWeight = FontWeight.SemiBold, color = Ink); Text(t("The web maps you may open appear here. They are made in Studio."), color = Muted) } }
            if (list.isNotEmpty() && shown.isEmpty()) item(key = "nothing") { Text(t("No map matches."), color = Muted) }
            items(shown, key = { it.id }) { MapCard(app, it) { at.open = OpenMap(it) } }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun Pulled(busy: Boolean, again: () -> Unit, content: @Composable BoxScope.() -> Unit) =
    androidx.compose.material3.pulltorefresh.PullToRefreshBox(isRefreshing = busy, onRefresh = again, modifier = Modifier.fillMaxSize(), content = content)

/** Thumbnails already read, for as long as the app runs; a hundred at the most, as many as the list holds. */
private val pictures = android.util.LruCache<String, ImageBitmap>(100)

@Composable
private fun MapCard(app: FieldApp, item: MapItem, open: () -> Unit) {
    val picture by produceState(pictures[item.id], item.id) {
        if (value == null) value = runCatching { app.api.thumbnail(item) }.getOrNull()?.let { b -> BitmapFactory.decodeByteArray(b, 0, b.size) }?.asImageBitmap()?.also { pictures.put(item.id, it) }
    }
    Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
        Row(Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = open).padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(84.dp, 56.dp).clip(RoundedCornerShape(8.dp)).background(AccentSoft), contentAlignment = Alignment.Center) {
                picture?.let { Image(it, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop) } ?: Icon(Icons.Outlined.Map, null, tint = Accent)
            }
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(item.title, color = Ink, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                (item.snippet ?: item.owner).takeIf { it.isNotEmpty() }?.let { Text(it, color = Muted, fontSize = 14.sp, maxLines = 2, overflow = TextOverflow.Ellipsis) }
            }
        }
    }
}

// --------------------------------------------------------------------------------------------- what was collected

private fun mapOf(k: Store.Kept): MapItem? = k.json.optJSONObject("map")?.let { runCatching { MapItem.of(it) }.getOrNull() }

@Composable
private fun CollectedTab(at: MainActivity, tick: Int) {
    val app = at.app
    var again by remember { mutableIntStateOf(0) }
    var busy by remember { mutableStateOf(false) }
    var said by remember { mutableStateOf<String?>(null) }
    var discarding by remember { mutableStateOf<Store.Kept?>(null) }
    val drafts = remember(tick, again, at.front) { app.store.drafts().filter { it.json.optString("who") == app.who } }
    val waiting = remember(tick, again, at.front) { app.waiting().sortedBy { it.created } }
    val sent = remember(tick, again, at.front) { app.store.sent().filter { it.json.optString("who") == app.who } }
    fun send() {
        busy = true; said = null
        at.launch {
            val reached = app.deliverAll(all = true)
            busy = false; again++
            said = if (!reached) t("No connection. What waits is sent when there is one.") else if (!app.account.signedIn) t("Your sign-in has ended. Sign in again.") else null
        }
    }
    fun open(k: Store.Kept, draft: String) { mapOf(k)?.let { at.open = OpenMap(it, draft) } }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        if (drafts.isEmpty() && waiting.isEmpty() && sent.isEmpty()) item { Box1 { Text(t("Nothing collected yet"), fontWeight = FontWeight.SemiBold, color = Ink); Text(t("Open a map and press Add. What you collect waits here until it is sent."), color = Muted) } }
        said?.let { item { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) { Note(it, Muted); if (!app.account.signedIn) OutlinedButton(onClick = at::signInAgain) { Text(t("Sign in")) } } } }
        if (waiting.isNotEmpty()) {
            item { Heading(t("Waiting to be sent")) }
            items(waiting, key = { it.file.path }) { k ->
                Record(k, k.created) {
                    if (k.message.isNotEmpty()) Note(t("Not sent: {0}", k.message))
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (k.message.isNotEmpty() && k.json.has("answers") && !app.store.arrived(k) && mapOf(k) != null) TextButton(onClick = { app.store.reopen(k)?.let { open(k, it); app.collectedChanged() } }) { Text(t("Correct")) }
                        TextButton(onClick = { discarding = k }, enabled = !busy) { Text(t("Discard"), color = Bad) }
                    }
                }
            }
            item { Button(onClick = ::send, enabled = !busy, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { if (busy) CircularProgressIndicator(Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp) else Text(t("Send now"), fontSize = 16.sp) } }
        }
        if (drafts.isNotEmpty()) {
            item { Heading(t("Drafts")) }
            items(drafts, key = { it.file.path }) { k ->
                Record(k, k.json.optLong("saved")) {
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (mapOf(k) != null) TextButton(onClick = { open(k, k.file.nameWithoutExtension) }) { Text(t("Go on")) }
                        TextButton(onClick = { discarding = k }) { Text(t("Discard"), color = Bad) }
                    }
                }
            }
        }
        if (sent.isNotEmpty()) {
            item { Heading(t("Sent")) }
            items(sent.take(50), key = { it.file.path }) { k -> Record(k, k.json.optLong("sentAt")) {} }
        }
    }

    discarding?.let { k ->
        AlertDialog(
            onDismissRequest = { discarding = null },
            title = { Text(t("Discard this record?")) },
            text = { Text(t("“{0}” is deleted from this phone and is not sent.", k.json.optString("title"))) },
            confirmButton = { TextButton(onClick = { app.store.discard(k); discarding = null; app.collectedChanged() }) { Text(t("Discard"), color = Bad) } },
            dismissButton = { TextButton(onClick = { discarding = null }) { Text(t("Cancel")) } },
        )
    }
}

@Composable
private fun Heading(words: String) = Text(words, fontWeight = FontWeight.SemiBold, fontSize = 18.sp, color = Ink, modifier = Modifier.padding(top = 6.dp).semantics { heading() })

@Composable
private fun Record(k: Store.Kept, at: Long, more: @Composable ColumnScope.() -> Unit) = Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 12.dp)) {
        val what = if (k.json.optBoolean("deletes")) t("Deleted") else if (k.json.has("editing") || k.json.optJSONArray("layers")?.optJSONObject(0)?.has("updates") == true) t("Changed") else null
        Text(k.json.optString("title"), fontWeight = FontWeight.SemiBold, color = Ink)
        Text(listOfNotNull(what, mapOf(k)?.title, moment(at)).joinToString(" · "), color = Muted, fontSize = 14.sp)
        more()
    }
}
