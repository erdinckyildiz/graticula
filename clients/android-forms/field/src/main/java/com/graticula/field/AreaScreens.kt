package com.graticula.field

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.outlined.CloudOff
import androidx.compose.material.icons.outlined.Downloading
import androidx.compose.material.icons.outlined.ErrorOutline
import androidx.compose.material.icons.outlined.OfflinePin
import androidx.compose.material.icons.outlined.PauseCircle
import androidx.compose.material.icons.outlined.Schedule
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.role
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.graticula.mobile.*
import com.graticula.mobile.OutlinedButton
import org.json.JSONArray
import org.json.JSONObject

/** How closely the basemap of an area can be looked at. Past it the last tiles are drawn larger. */
private val CLOSE = listOf(13 to "Streets", 15 to "Buildings", 17 to "Doors")

/** Under the map while its frame is put where the area is to be (ADR-402 §5.1). */
@Composable
internal fun TakingBar(ready: Boolean, go: () -> Unit) = Surface(color = Color.White, shadowElevation = 8.dp) {
    Column(Modifier.fillMaxWidth().navigationBarsPadding().padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Text(t("Move and zoom the map until the frame holds the area you want on this phone."), color = Ink, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
        Button(onClick = go, enabled = ready, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Text(t("Take this area"), fontSize = 16.sp) }
    }
}

/** What was chosen for an area so far. It stays while the map is moved once more under the sheet. */
internal class TakeDraft(app: FieldApp, item: MapItem, again: Area?) {
    var name by mutableStateOf(again?.name ?: free(item.title, app.areas.mine().map { it.name }))
    var zoom by mutableIntStateOf(again?.zoom ?: CLOSE[1].first)
    var photos by mutableStateOf(again?.photos ?: false)
    /** Whether the map's own basemap is another server's; null until the page has said. */
    var foreign by mutableStateOf<Boolean?>(null)
    var grounds by mutableStateOf<List<Ground>>(emptyList())
    var ground by mutableStateOf<Ground?>(null)
    /** What was last counted: shown, dimmed, until it is counted anew, so that nothing jumps under a finger. */
    var count by mutableStateOf<JSONObject?>(null)
    var pictures by mutableStateOf<JSONObject?>(null)
}

/** What an area is to hold, and how much that is, before it is taken (ADR-402 §5.2). */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
internal fun TakeSheet(app: FieldApp, host: MapHost, item: MapItem, extent: JSONArray, again: Area?, forms: List<String>, d: TakeDraft, close: () -> Unit, taken: (String) -> Unit) {
    var picking by remember { mutableStateOf(false) }
    var counted by remember { mutableStateOf(false) }
    var pictured by remember { mutableStateOf(false) }
    var problem by remember { mutableStateOf<String?>(null) }
    var turn by remember { mutableIntStateOf(0) }
    LaunchedEffect(d.ground, turn) {
        counted = false; problem = null
        try {
            if (d.foreign == null) {
                val foreign = !host.call("ground", JSONObject().put("layers", JSONObject.NULL)).optBoolean("ground")
                if (foreign) {
                    d.grounds = app.api.grounds()
                    // The one it had; or the first, as a map without anything under it is hard to find one's way on.
                    val was = again?.raw?.optJSONObject("ground")?.optJSONArray("baseMapLayers")?.toString()
                    d.ground = if (again != null && was == null) null else d.grounds.firstOrNull { it.layers.toString() == was } ?: d.grounds.firstOrNull()
                }
                d.foreign = foreign
            }
            host.call("ground", JSONObject().put("layers", d.ground?.layers ?: JSONObject.NULL))
            d.count = host.call("count", JSONObject().put("extent", extent).put("zooms", JSONArray(CLOSE.map { it.first }))); counted = true
        } catch (e: Offline) { problem = e.message } catch (e: Refused) { problem = e.message }
    }
    val layers = d.count?.optJSONArray("rows").each { it }; val levels = d.count?.optJSONArray("levels").each { it }.associateBy { it.optInt("zoom") }
    val pictures = layers.any { it.optBoolean("photos") }
    LaunchedEffect(pictures, turn) { if (pictures) { pictured = false; runCatching { host.call("photos", JSONObject().put("extent", extent)) }.onSuccess { d.pictures = it; pictured = true } } }

    fun tiles(zoom: Int) = levels[zoom]?.optInt("tiles") ?: 0
    fun bytes(zoom: Int) = Areas.PAGE + (levels[zoom]?.optLong("bytes") ?: 0) + layers.sumOf { it.optLong("count") } * 600 + if (d.photos) d.pictures?.optLong("bytes") ?: 0 else 0
    fun about(bytes: Long) = if (bytes < 1_000_000) t("Less than 1 MB") else t("About {0}", Areas.size(bytes))
    val bytes = bytes(d.zoom); val crowded = layers.filter { it.optInt("count") > Areas.MOST }; val room = android.os.StatFs(app.filesDir.path).availableBytes
    val cannot = when {
        tiles(d.zoom) > Areas.TILES -> t("This is about {0} times as much of the basemap as a phone takes.", Math.round(Math.ceil(tiles(d.zoom) / Areas.TILES.toDouble()).coerceAtLeast(2.0)).toInt())
        crowded.isNotEmpty() -> t("There are too many features here in: {0}. Choose a smaller area.", crowded.joinToString(", ") { whole(it.optString("title")) })
        bytes > room * 0.9 -> t("There is not enough room on this phone.")
        else -> null
    }
    /** The closest look that would do. */
    val less = if (cannot == null || crowded.isNotEmpty()) null else CLOSE.lastOrNull { (z, _) -> z < d.zoom && tiles(z) <= Areas.TILES && bytes(z) <= room * 0.9 }

    ModalBottomSheet(onDismissRequest = close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = Color.White) { Column {
        Column(Modifier.fillMaxWidth().weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(start = 20.dp, end = 20.dp, bottom = 12.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Text(if (again != null) t("Take “{0}” again", again.name) else t("Keep this area on the phone"), fontSize = 20.sp, fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.semantics { heading() })
            if (again != null) Text(t("The one on this phone stays until this one is here."), color = Ink)
            OutlinedTextField(d.name, { d.name = it.take(80) }, label = { Text(t("Name")) }, singleLine = true, modifier = Modifier.fillMaxWidth())
            if (d.foreign == true) Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(t("Basemap"), color = Ink, fontWeight = FontWeight.Medium)
                Text(t("This map's basemap belongs to another server and cannot be taken. Choose one of your organization's for when there is no connection."), color = Ink, fontSize = 14.sp)
                val now = d.ground?.title ?: if (d.grounds.isEmpty()) t("No basemap; your organization has none") else t("No basemap")
                Box {
                    OutlinedButton(onClick = { picking = true }, enabled = d.grounds.isNotEmpty(), modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp).semantics { role = Role.DropdownList; contentDescription = t("Basemap: {0}", now) }, shape = RoundedCornerShape(10.dp)) { Text(whole(now), maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f)); if (d.grounds.isNotEmpty()) Icon(Icons.Filled.ArrowDropDown, null) }
                    DropdownMenu(picking, { picking = false }, containerColor = Color.White) {
                        DropdownMenuItem({ Text(t("No basemap")) }, { d.ground = null; picking = false })
                        d.grounds.forEach { g -> DropdownMenuItem({ Text(whole(g.title)) }, { d.ground = g; picking = false }) }
                    }
                }
            }
            if (levels.values.any { it.optInt("tiles") > 0 }) Column {
                Text(t("The basemap as close as"), color = Ink, fontWeight = FontWeight.Medium, modifier = Modifier.semantics { heading() })
                Column(Modifier.selectableGroup()) { CLOSE.forEach { (z, w) ->
                    Row(Modifier.fillMaxWidth().heightIn(min = 52.dp).selectable(d.zoom == z, role = Role.RadioButton) { d.zoom = z }, verticalAlignment = Alignment.CenterVertically) {
                        RadioButton(d.zoom == z, null); Spacer(Modifier.width(12.dp)); Text(t(w), color = Ink, modifier = Modifier.weight(1f))
                        Text(if (tiles(z) > Areas.TILES) t("too much") else Areas.size(levels[z]?.optLong("bytes") ?: 0), color = Muted, fontSize = 14.sp, modifier = Modifier.alpha(if (counted) 1f else 0.5f))
                    }
                } }
            }
            if (pictures) Row(Modifier.fillMaxWidth().heightIn(min = 72.dp).toggleable(d.photos, role = Role.Switch) { d.photos = it }, verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(t("With the photos of the features"), color = Ink)
                    val p = d.pictures; Text(if (p == null) t("They can take much room, and time.") else if (p.optInt("count") == 0) t("There are none here.") else joined(t("Photos: {0}", p.optInt("count")).replace(": ", ":\u00A0"), about(p.optLong("bytes"))), color = Muted, fontSize = 14.sp, modifier = Modifier.alpha(if (p == null || pictured) 1f else 0.5f))
                }
                Switch(d.photos, null)
            }
            if (layers.isNotEmpty()) Text(joined(*layers.map { whole(it.optString("title")) + ":\u00A0" + it.optInt("count") }.toTypedArray()), color = Muted, fontSize = 14.sp, modifier = Modifier.alpha(if (counted) 1f else 0.5f))
            d.count?.optJSONArray("left")?.let { left -> if (left.length() > 0) Text(t("Only with a connection: {0}", (0 until left.length()).joinToString(", ") { whole(left.getString(it)) }), color = Ink, fontSize = 14.sp) }
        }
        HorizontalDivider(color = Line)
        Column(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            val waiting = !counted || (d.photos && pictures && !pictured)
            problem?.let { Note(it); OutlinedButton(onClick = { turn++ }) { Text(t("Try again")) } } ?: Text(
                if (waiting) t("Working out how much this is…") else cannot ?: about(bytes), color = if (waiting) Muted else if (cannot != null) Bad else Ink, fontWeight = if (waiting || cannot != null) FontWeight.Normal else FontWeight.SemiBold,
                modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
            )
            if (counted && cannot != null) FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                less?.let { (z, w) -> OutlinedButton(onClick = { d.zoom = z }) { Text(t("Only as close as “{0}”", t(w))) } }
                OutlinedButton(onClick = close) { Text(t("Change the area")) }
            }
            var working by remember { mutableStateOf(false) }
            LaunchedEffect(working) {
                if (!working) return@LaunchedEffect
                try {
                    val plan = host.call("plan", JSONObject().put("extent", extent).put("zoom", d.zoom)); val name = d.name.trim().ifEmpty { item.title }
                    app.areas.take(item, name, extent, d.zoom, d.photos, plan, forms, again?.id)
                    taken(name)
                } catch (e: Offline) { problem = e.message } catch (e: Refused) { problem = e.message } finally { working = false }
            }
            Button(onClick = { working = true }, enabled = !waiting && problem == null && cannot == null && !working, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Label(t("Keep it on this phone"), working) }
        }
    } }
}

/** A name nobody has yet: the map's own, or with a number after it. */
private fun free(title: String, taken: List<String>): String = if (title !in taken) title else generateSequence(2) { it + 1 }.map { "$title $it" }.first { it !in taken }

/** What is said of an area that is not whole. */
private fun going(a: Area): String = if (a.stopped) t("Stopped at {0}%", percent(a)) else if (a.busy) t("{0}% is here", percent(a)) else a.problem ?: t("Waits its turn")

/** What changes with the areas, said to who does not see it: a quarter more, stopped, interrupted, here. Not every percent. */
@Composable
internal fun AreaNews(areas: List<Area>) {
    val view = LocalView.current
    val now = areas.associate { it.id to if (it.whole) "whole" else if (it.stopped) "stopped" else if (it.busy) "${percent(it) / 25}" else it.problem ?: "waits" }
    var was by remember { mutableStateOf(now) }
    LaunchedEffect(now) {
        for (a in areas) if (was[a.id] != null && was[a.id] != now[a.id]) @Suppress("DEPRECATION") view.announceForAccessibility(if (a.whole) t("“{0}” is on this phone.", a.name) else a.name + ". " + going(a))
        was = now
    }
}

/** An area in the list: what it is, how new, how much room it takes, and what may be done with it; [next] is the one that is to take its place. */
@Composable
internal fun AreaCard(at: MainActivity, a: Area, next: Area? = null) {
    val app = at.app
    val run = next ?: a.takeIf { !it.whole }
    var menu by remember { mutableStateOf(false) }
    var asking by remember { mutableStateOf(false) }
    Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
        Column(Modifier.fillMaxWidth()) {
            Row(Modifier.fillMaxWidth().clickable(enabled = a.whole, role = Role.Button) { at.open = OpenMap(a.map, area = a.id) }.padding(start = 16.dp, top = 12.dp, bottom = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Icon(when { a.whole -> Icons.Outlined.OfflinePin; a.stopped -> Icons.Outlined.PauseCircle; a.busy -> Icons.Outlined.Downloading; a.raw.optBoolean("away") -> Icons.Outlined.CloudOff; a.problem != null -> Icons.Outlined.ErrorOutline; else -> Icons.Outlined.Schedule }, null, tint = if (a.whole) Good else Muted); Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(whole(a.name), color = Ink, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    Text(if (a.whole) joined(a.map.title.takeIf { it != a.name }, t("as of {0}", moment(a.at)), Areas.size(a.bytes)) else going(a), color = Muted, fontSize = 14.sp)
                }
                Box {
                    IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, t("More for {0}", a.name), tint = Ink) }
                    DropdownMenu(menu, { menu = false }, containerColor = Color.White) {
                        if (a.whole) { DropdownMenuItem({ Text(t("Update")) }, { menu = false; at.launch { at.said = try { app.areas.refresh(a.id); t("{0} is up to date.", whole(a.name)) } catch (e: Offline) { t("No connection. This needs one.") } catch (e: Refused) { e.message } } }, enabled = !a.busy)
                            if (next == null) DropdownMenuItem({ Text(t("Take it again…")) }, { menu = false; if (app.connected()) at.open = OpenMap(a.map, again = a.id) else at.said = t("No connection. This needs one.") }) }
                        DropdownMenuItem({ Text(t("Delete from this phone"), color = Bad) }, { menu = false; asking = true })
                    }
                }
            }
            if (a.busy && next == null && a.whole) LinearProgressIndicator(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, bottom = 12.dp), color = Accent, trackColor = AccentSoft)
            if (run != null) Column(Modifier.padding(start = 16.dp, end = 16.dp, bottom = 10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (next != null) Text(t("It is being taken again: {0}", going(next)), color = Ink, fontSize = 14.sp)
                LinearProgressIndicator({ percent(run) / 100f }, Modifier.fillMaxWidth(), color = Accent, trackColor = AccentSoft, drawStopIndicator = {})
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (run.busy || (!run.stopped && run.problem == null)) TextButton(onClick = { app.areas.stop(run.id) }) { Text(t("Stop")) } else TextButton(onClick = { app.areas.go(run.id) }) { Text(t("Go on")) }
                    if (next != null && !next.busy) TextButton(onClick = { app.areas.delete(next.id) }) { Text(t("Keep only the one that is here")) }
                }
            }
            if (a.whole && a.changed && next == null) Text(t("This map was changed in Studio since. Take the area again to have the changes."), color = Ink, fontSize = 14.sp, modifier = Modifier.padding(start = 16.dp, end = 16.dp, bottom = 12.dp))
        }
    }
    if (asking) AlertDialog(
        onDismissRequest = { asking = false }, title = { Text(t("Delete this area from the phone?")) },
        text = { Text(if (a.whole) t("“{0}” no longer opens without a connection. What you collected and has not been sent stays.", a.name) else t("What has been fetched of “{0}” so far is deleted.", a.name)) },
        confirmButton = { TextButton(onClick = { asking = false; next?.let { app.areas.delete(it.id) }; app.areas.delete(a.id) }) { Text(t("Delete"), color = Bad) } },
        dismissButton = { TextButton(onClick = { asking = false }) { Text(t("Cancel")) } },
    )
}

internal fun percent(a: Area) = if (a.files == 0) 0 else (a.got * 99L / a.files).toInt()
