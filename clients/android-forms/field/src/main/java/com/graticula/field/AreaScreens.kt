package com.graticula.field

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.outlined.OfflinePin
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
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
        Text(t("Move the map until the frame holds the area you want on this phone."), color = Ink, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
        Button(onClick = go, enabled = ready, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Text(t("Take this area"), fontSize = 16.sp) }
    }
}

/** What an area is to hold, and how much that is, before it is taken (ADR-402 §5.2). */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
internal fun TakeSheet(app: FieldApp, host: MapHost, item: MapItem, extent: JSONArray, again: Area?, forms: List<String>, close: () -> Unit, taken: () -> Unit) {
    var name by remember { mutableStateOf(again?.name ?: free(item.title, app.areas.mine().map { it.name })) }
    var zoom by remember { mutableIntStateOf(again?.zoom ?: CLOSE[1].first) }
    var photos by remember { mutableStateOf(again?.photos ?: false) }
    var ground by remember { mutableStateOf<Ground?>(null) }
    var picking by remember { mutableStateOf(false) }
    var foreign by remember { mutableStateOf(false) }
    val grounds by produceState(emptyList<Ground>()) { value = runCatching { app.api.grounds() }.getOrDefault(emptyList()) }
    // A map without anything under it is hard to find one's way on: the first is taken unless another is chosen.
    var chosen by remember { mutableStateOf(false) }
    LaunchedEffect(grounds, foreign) { if (foreign && !chosen && ground == null) ground = grounds.firstOrNull() }
    var count by remember { mutableStateOf<JSONObject?>(null) }
    var problem by remember { mutableStateOf<String?>(null) }
    var turn by remember { mutableIntStateOf(0) }
    LaunchedEffect(zoom, ground, turn) {
        count = null; problem = null
        try {
            val g = host.call("ground", JSONObject().put("layers", ground?.layers ?: JSONObject.NULL))
            if (ground == null) foreign = !g.optBoolean("ground")
            count = host.call("count", JSONObject().put("extent", extent).put("zoom", zoom))
        } catch (e: Offline) { problem = e.message } catch (e: Refused) { problem = e.message }
    }
    val rows = count?.optJSONArray("rows"); val layers = if (rows == null) emptyList() else (0 until rows.length()).map { rows.getJSONObject(it) }
    val tiles = count?.optInt("tiles") ?: 0; val bytes = (count?.optLong("bytes") ?: 0) + layers.sumOf { it.optLong("count") } * 600
    val crowded = layers.filter { it.optInt("count") > Areas.MOST }
    val room = android.os.StatFs(app.filesDir.path).availableBytes
    val cannot = when {
        tiles > Areas.TILES -> t("This is too much of the basemap for one phone. Choose a smaller area or show less of it up close.")
        crowded.isNotEmpty() -> t("There are too many features here in: {0}. Choose a smaller area.", crowded.joinToString(", ") { whole(it.optString("title")) })
        bytes > room * 0.9 -> t("There is not enough room on this phone.")
        else -> null
    }

    ModalBottomSheet(onDismissRequest = close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = Color.White) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(start = 20.dp, end = 20.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Text(t("Keep this area on the phone"), fontSize = 20.sp, fontWeight = FontWeight.SemiBold, color = Ink)
            OutlinedTextField(name, { name = it.take(80) }, label = { Text(t("Name")) }, singleLine = true, modifier = Modifier.fillMaxWidth())
            if (foreign) Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(t("This map's basemap belongs to another server and cannot be taken. Choose one of your organization's for when there is no connection."), color = Ink)
                Box {
                    OutlinedButton(onClick = { picking = true }, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Text(ground?.let { whole(it.title) } ?: if (grounds.isEmpty()) t("No basemap; your organization has none") else t("No basemap"), maxLines = 1, overflow = TextOverflow.Ellipsis); if (grounds.isNotEmpty()) { Spacer(Modifier.width(6.dp)); Icon(Icons.Filled.ArrowDropDown, null) } }
                    DropdownMenu(picking && grounds.isNotEmpty(), { picking = false }, containerColor = Color.White) {
                        DropdownMenuItem({ Text(t("No basemap")) }, { chosen = true; ground = null; picking = false })
                        grounds.forEach { g -> DropdownMenuItem({ Text(whole(g.title)) }, { chosen = true; ground = g; picking = false }) }
                    }
                }
            }
            if (!foreign || ground != null || tiles > 0) Column {
                Text(t("The basemap as close as"), color = Ink, fontWeight = FontWeight.Medium)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) { CLOSE.forEach { (z, w) -> FilterChip(zoom == z, { zoom = z }, { Text(t(w)) }) } }
            }
            if (layers.any { it.optBoolean("photos") }) Row(Modifier.fillMaxWidth().heightIn(min = 52.dp).toggleable(photos, role = Role.Switch) { photos = it }, verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) { Text(t("With the photos of the features"), color = Ink); Text(t("They can take much room, and time."), color = Muted, fontSize = 14.sp) }
                Switch(photos, null)
            }
            Column(Modifier.semantics { liveRegion = LiveRegionMode.Polite }, verticalArrangement = Arrangement.spacedBy(4.dp)) {
                if (count == null && problem == null) Text(t("Working out how much this is…"), color = Muted)
                else if (cannot != null) Note(cannot)
                else if (count != null) {
                    Text(if (bytes < 1_000_000) t("Less than 1 MB") else t("About {0}", Areas.size(bytes)), color = Ink, fontWeight = FontWeight.SemiBold)
                    if (layers.isNotEmpty()) Text(joined(*layers.map { whole(it.optString("title")) + ": " + it.optInt("count") }.toTypedArray()), color = Muted, fontSize = 14.sp)
                    val left = count?.optJSONArray("left")
                    if (left != null && left.length() > 0) Text(t("Only with a connection: {0}", (0 until left.length()).joinToString(", ") { whole(left.getString(it)) }), color = Ink, fontSize = 14.sp)
                }
                problem?.let { Note(it); OutlinedButton(onClick = { turn++ }) { Text(t("Try again")) } }
            }
            var working by remember { mutableStateOf(false) }
            LaunchedEffect(working) {
                if (!working) return@LaunchedEffect
                try {
                    val plan = host.call("plan", JSONObject().put("extent", extent).put("zoom", zoom))
                    app.areas.take(item, name.trim().ifEmpty { item.title }, extent, zoom, photos, plan, forms, again?.id)
                    taken()
                } catch (e: Offline) { problem = e.message } catch (e: Refused) { problem = e.message } finally { working = false }
            }
            Button(onClick = { working = true }, enabled = count != null && cannot == null && !working, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Label(t("Keep it on this phone"), working) }
        }
    }
}

/** A name nobody has yet: the map's own, or with a number after it. */
private fun free(title: String, taken: List<String>): String = if (title !in taken) title else generateSequence(2) { it + 1 }.map { "$title $it" }.first { it !in taken }

/** An area in the list: what it is, how new, how much room it takes, and what may be done with it. */
@Composable
internal fun AreaCard(at: MainActivity, a: Area) {
    val app = at.app
    var menu by remember { mutableStateOf(false) }
    var asking by remember { mutableStateOf(false) }
    Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
        Column(Modifier.fillMaxWidth()) {
            Row(Modifier.fillMaxWidth().clickable(enabled = a.whole, role = Role.Button) { at.open = OpenMap(a.map, area = a.id) }.padding(start = 16.dp, top = 12.dp, bottom = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Icon(Icons.Outlined.OfflinePin, null, tint = if (a.whole) Good else Muted); Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(whole(a.name), color = Ink, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    if (a.whole) Text(joined(a.map.title.takeIf { it != a.name }, t("as of {0}", moment(a.at)), Areas.size(a.bytes)), color = Muted, fontSize = 14.sp)
                    else Text(if (a.stopped) t("Stopped at {0}%", percent(a)) else t("{0}% is here", percent(a)), color = Muted, fontSize = 14.sp, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
                }
                Box {
                    IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, t("More for {0}", a.name), tint = Ink) }
                    DropdownMenu(menu, { menu = false }, containerColor = Color.White) {
                        if (a.whole) { DropdownMenuItem({ Text(t("Update")) }, { menu = false; at.launch { at.said = try { app.areas.refresh(a.id); t("{0} is up to date.", whole(a.name)) } catch (e: Offline) { t("No connection. This needs one.") } catch (e: Refused) { e.message } } }, enabled = !a.busy)
                            DropdownMenuItem({ Text(t("Take it again…")) }, { menu = false; at.open = OpenMap(a.map, again = a.id) }) }
                        DropdownMenuItem({ Text(t("Delete from this phone"), color = Bad) }, { menu = false; asking = true })
                    }
                }
            }
            if (a.busy || !a.whole) Column(Modifier.padding(start = 16.dp, end = 16.dp, bottom = 10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (a.whole) LinearProgressIndicator(Modifier.fillMaxWidth(), color = Accent, trackColor = AccentSoft) else LinearProgressIndicator({ percent(a) / 100f }, Modifier.fillMaxWidth(), color = Accent, trackColor = AccentSoft)
                if (!a.whole) { a.problem?.takeIf { !a.busy }?.let { Note(it, Ink) }; if (a.busy) TextButton(onClick = { app.areas.stop(a.id) }) { Text(t("Stop")) } else TextButton(onClick = { app.areas.go(a.id) }) { Text(t("Go on")) } }
            }
            if (a.whole && a.changed) Text(t("This map was changed in Studio since. Take the area again to have the changes."), color = Ink, fontSize = 14.sp, modifier = Modifier.padding(start = 16.dp, end = 16.dp, bottom = 12.dp))
        }
    }
    if (asking) AlertDialog(
        onDismissRequest = { asking = false }, title = { Text(t("Delete this area from the phone?")) },
        text = { Text(t("“{0}” no longer opens without a connection. What you collected and has not been sent stays.", a.name)) },
        confirmButton = { TextButton(onClick = { asking = false; app.areas.delete(a.id) }) { Text(t("Delete"), color = Bad) } },
        dismissButton = { TextButton(onClick = { asking = false }) { Text(t("Cancel")) } },
    )
}

private fun percent(a: Area) = if (a.files == 0) 0 else (a.got * 99L / a.files).toInt()
