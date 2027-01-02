package com.graticula.field

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.graphics.BitmapFactory
import android.location.Location
import android.location.LocationManager
import android.net.Uri
import android.os.Build
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowLeft
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material.icons.automirrored.outlined.Undo
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Remove
import androidx.compose.material.icons.outlined.AttachFile
import androidx.compose.material.icons.outlined.DownloadForOffline
import androidx.compose.material.icons.outlined.Delete
import androidx.compose.material.icons.outlined.Directions
import androidx.compose.material.icons.outlined.Edit
import androidx.compose.material.icons.outlined.Home
import androidx.compose.material.icons.outlined.Layers
import androidx.compose.material.icons.outlined.LocationSearching
import androidx.compose.material.icons.outlined.MyLocation
import androidx.compose.material.icons.outlined.OpenWith
import androidx.compose.material3.*
import com.graticula.mobile.OutlinedButton
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.zIndex
import androidx.compose.foundation.background
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import androidx.core.location.LocationListenerCompat
import androidx.core.location.LocationManagerCompat
import androidx.core.location.LocationRequestCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.graticula.forms.FillScreen
import com.graticula.forms.Filling
import com.graticula.forms.FormDoc
import com.graticula.forms.FormState
import com.graticula.forms.Pictures
import com.graticula.forms.Vertex
import com.graticula.forms.Vertices
import com.graticula.forms.allowed
import com.graticula.mobile.*
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/** What is being placed on the map before its form opens: its corners so far. */
private class Placing(val offer: Offer, val points: List<Vertex> = emptyList(), /** The point that is being put elsewhere. */ val moving: Found? = null, /** The answer of the form behind the map that is given again. */ val answer: ((String) -> Unit)? = null) { val area get() = offer.place == "geoshape"; val point get() = offer.place == "geopoint" }

private fun Context.located() = allowed(Manifest.permission.ACCESS_FINE_LOCATION) || allowed(Manifest.permission.ACCESS_COARSE_LOCATION)

/** Where the phone last was, and whether that is where it is now. */
private class Seen(val place: Location?, val fresh: Boolean) { val now get() = place?.takeIf { fresh } }

/** A position older than this is where the phone was: it is drawn so, and nothing is placed at it. */
private const val FRESH = 15_000_000_000L

/** The phone's position while the map is on the screen, and not a moment longer. Nothing until there is one, nor after the phone was put away. */
@Composable
private fun rememberPosition(may: Boolean): Seen {
    val context = LocalContext.current
    var place by remember { mutableStateOf<Location?>(null) }
    var clock by remember { mutableLongStateOf(android.os.SystemClock.elapsedRealtimeNanos()) }
    LaunchedEffect(Unit) { while (true) { kotlinx.coroutines.delay(3_000); clock = android.os.SystemClock.elapsedRealtimeNanos() } }
    LifecycleResumeEffect(may) {
        val lm = context.getSystemService(LocationManager::class.java)
        val heard = LocationListenerCompat { l ->
            val before = place
            // A rough position does not take the place of a good one that is still fresh.
            if (before == null || l.time - before.time > 10_000 || l.accuracy <= before.accuracy * 1.5f) { place = l; clock = android.os.SystemClock.elapsedRealtimeNanos() }
        }
        if (may) {
            val ask = LocationRequestCompat.Builder(2_000).setQuality(LocationRequestCompat.QUALITY_HIGH_ACCURACY).build()
            val fused = Build.VERSION.SDK_INT >= 31 && LocationManagerCompat.hasProvider(lm, LocationManager.FUSED_PROVIDER)
            for (p in if (fused) listOf(LocationManager.FUSED_PROVIDER) else listOf(LocationManager.GPS_PROVIDER, LocationManager.NETWORK_PROVIDER)) if (LocationManagerCompat.hasProvider(lm, p)) {
                try { LocationManagerCompat.requestLocationUpdates(lm, p, ask, ContextCompat.getMainExecutor(context), heard) } catch (e: SecurityException) { /* this one is not permitted; the other may be */ }
            }
        }
        onPauseOrDispose { if (may) LocationManagerCompat.removeUpdates(lm, heard); place = null }
    }
    return Seen(place, place?.let { clock - it.elapsedRealtimeNanos < FRESH } == true)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MapScreen(at: MainActivity, open: OpenMap) {
    val app = at.app
    val context = LocalContext.current
    val keys = androidx.compose.ui.platform.LocalFocusManager.current
    val scope = rememberCoroutineScope()
    val area = remember { app.areas.of(open.area)?.takeIf { it.whole } }
    val again = remember { app.areas.of(open.again) }
    val host = remember { MapHost(at, app, open.item, area) }
    /** The frame of an area that is to be taken is on the map, and its sheet over it. */
    var taking by remember { mutableStateOf(false) }
    var asking by remember { mutableStateOf(false) }
    DisposableEffect(Unit) { onDispose { host.end() } }
    val snack = remember { SnackbarHostState() }
    fun say(words: String, undo: (() -> Unit)? = null) { scope.launch { snack.currentSnackbarData?.dismiss(); if (snack.showSnackbar(words, if (undo != null) t("Undo") else null, duration = if (undo != null) SnackbarDuration.Long else SnackbarDuration.Short) == SnackbarResult.ActionPerformed) undo?.invoke() } }

    var forms by remember { mutableStateOf<Map<String, List<FormDoc>>>(emptyMap()) }
    var placing by remember { mutableStateOf<Placing?>(null) }
    var filled by remember { mutableStateOf<Filled?>(null) }
    var adding by remember { mutableStateOf(false) }
    var layers by remember { mutableStateOf(false) }
    var deleting by remember { mutableStateOf<Found?>(null) }
    var discarding by remember { mutableStateOf<com.graticula.forms.Store.Kept?>(null) }
    var dropping by remember { mutableStateOf(false) }
    var working by remember { mutableStateOf(false) }
    var following by remember { mutableStateOf(false) }
    var may by remember(at.front) { mutableStateOf(context.located()) }
    val seen = rememberPosition(may)
    val position = seen.now
    val tick by app.collected.collectAsStateWithLifecycle()

    /** What is being placed from now on; its corners are on the phone from the first. */
    fun place(p: Placing?) { placing = p; app.sketch = p?.takeIf { it.points.isNotEmpty() }?.let { Collecting.sketch(app.person, open.item.id, it.offer, it.points) } }
    /** Out of placing: corners are not thrown away without a word. */
    fun stopPlacing() { if (placing?.points.isNullOrEmpty()) place(null) else dropping = true }

    /** Something asked of the page or the server, whose refusal is said. */
    fun work(block: suspend () -> Unit) {
        if (working) return
        working = true
        scope.launch { try { block() } catch (e: Offline) { say(e.message ?: "") } catch (e: Refused) { say(e.message ?: "") } finally { working = false } }
    }
    fun quietly(name: String, body: JSONObject = JSONObject()) { scope.launch { runCatching { host.call(name, body) } } }

    /** A layer read again; in an area its rows first, which the map is drawn from. */
    suspend fun reread(layer: String) { if (area != null && app.connected()) runCatching { app.areas.refresh(area.id, setOf(layer)) }; host.call("refresh", JSONObject().put("layer", layer)) }
    fun take(on: Boolean) { taking = on; if (!on) { asking = false; quietly("ground", JSONObject().put("layers", JSONObject.NULL)) }; quietly("frame", JSONObject().put("on", on).put("extent", if (on && again != null) JSONArray(again.extent) else JSONObject.NULL)) }
    LaunchedEffect(host.state) { if (host.state == MapHost.State.Ready && again != null && host.takes) take(true) }
    // An area is as new as it was read: with a connection it is read again while it is looked at.
    val online by app.online.collectAsStateWithLifecycle()
    LaunchedEffect(host.state, online) { if (area != null && host.state == MapHost.State.Ready && online) { runCatching { app.areas.refresh(area.id) }; host.layers.forEach { l -> if (l.kind == "features") runCatching { host.call("refresh", JSONObject().put("layer", l.id)) } } } }
    val every by app.areas.list.collectAsStateWithLifecycle()
    /** The area of this map that could be opened in its place. */
    val kept = if (area == null) remember(every) { app.areas.ofMap(open.item.id, open.task?.place) } else null
    fun fromPhone() { kept?.let { at.open = OpenMap(open.item, task = open.task, area = it.id) } }
    val draft = remember { TakeDraft(app, open.item, again) }

    val offers = remember(host.layers, forms) { Collecting.offers(host.layers, forms) }
    LaunchedEffect(offers) { if (placing == null && filled == null) app.sketch?.let { Collecting.resume(it, app.person, open.item.id, offers) }?.let { (offer, points) -> placing = Placing(offer, points); points.last().let { quietly("go", JSONObject().put("lon", it.lon).put("lat", it.lat).put("zoom", 17)) } } }
    host.dragged = { following = false }
    // While something is placed a tap says where: the map goes there, and the cross is on it.
    host.tapped = { lon, lat -> (placing != null).also { if (it) { following = false; quietly("go", JSONObject().put("lon", lon).put("lat", lat)) } } }

    LaunchedEffect(host.state) { if (host.state == MapHost.State.Ready) runCatching { Collecting.forms(app, host.layers) }.onSuccess { forms = it } }
    // What waited and waits no longer was sent by the phone's own turn: the map reads that layer again, or it would show the row as it was.
    var waited by remember { mutableStateOf<Map<String, String>>(emptyMap()) }
    LaunchedEffect(tick, host.state) {
        if (host.state != MapHost.State.Ready) return@LaunchedEffect
        val now = app.waiting().filter { it.json.optJSONObject("map")?.optString("id") == open.item.id }
        val records = now.map { it.json }
        runCatching { host.call("waiting", JSONObject().put("shapes", Collecting.shapes(records, open.item.id)).put("gone", Collecting.gone(records, open.item.id)).put("changed", Collecting.changed(records, open.item.id))) }
        val names = now.associate { it.file.name to it.json.optString("layer") }
        (waited - names.keys).values.toSet().also { waited = names }.forEach { l -> runCatching { reread(l) } }
    }
    LaunchedEffect(host.state) { if ((host.state as? MapHost.State.Failed)?.away == true) while (true) { kotlinx.coroutines.delay(5_000); if (runCatching { app.api.maps() }.isSuccess) { host.again(at); break } } }
    // The connection is back before anybody moves the map.
    LaunchedEffect(host.away) { while (host.away) { kotlinx.coroutines.delay(5_000); runCatching { host.call("retry") } } }
    LaunchedEffect(seen.place, seen.fresh, host.state) {
        if (host.state != MapHost.State.Ready) return@LaunchedEffect
        val p = seen.place ?: run { runCatching { host.call("me") }; return@LaunchedEffect }
        runCatching {
            host.call("me", JSONObject().put("lon", p.longitude).put("lat", p.latitude).put("accuracy", p.accuracy.toDouble()).put("stale", !seen.fresh))
            if (following && seen.fresh) host.call("go", JSONObject().put("lon", p.longitude).put("lat", p.latitude).put("zoom", 16))
        }
    }
    LaunchedEffect(placing, host.state) {
        val p = placing
        if (host.state == MapHost.State.Ready) runCatching { host.call("sketch", JSONObject().put("type", p?.offer?.place ?: "").put("points", JSONArray(p?.points.orEmpty().map { JSONArray(listOf(it.lon, it.lat)) }))) }
    }

    fun fill(offer: Offer, points: List<Vertex>) = work {
        val place = if (points.isEmpty()) null else Collecting.place(points)
        if (offer.form != null) filled = Filled(offer.form, offer.layer.id, false, null, null) { it.begin(JSONObject(), place) }
        else {
            val o = host.call("form", JSONObject().put("layer", offer.layer.id).put("template", offer.template).put("words", formWords()))
            val start = o.optJSONObject("start") ?: JSONObject()
            filled = Filled(kept(app, open.item.id, o), offer.layer.id, o.optBoolean("arcade"), null, null) { it.begin(start, place) }
        }
        place(null)
    }
    fun choose(offer: Offer) { adding = false; if (offer.place == null) fill(offer, emptyList()) else place(Placing(offer)) }

    /** A draft opened over this map. Its form is on the phone, so it does not wait for the map. */
    fun resume(name: String) {
        if (app.store.original(name) != null && !app.hold(name)) { say(t("It is being sent just now.")); return }
        val json = app.store.drafts().firstOrNull { it.file.nameWithoutExtension == name }?.json ?: app.store.original(name)?.json?.optJSONObject("answers") ?: return app.release()
        val doc = app.store.form(json.optString("formId"))?.let { runCatching { FormDoc.parse(it) }.getOrNull() }
        if (doc == null) { app.release(); say(t("The form of this draft is no longer on this phone.")) } else filled = Filled(doc, json.optString("layer"), json.optBoolean("arcade"), json.optJSONObject("original"), name) {}
    }
    fun edit(f: Found) {
        app.waiting().firstOrNull { it.json.has("answers") && !app.store.arrived(it) && Collecting.concerns(it.json, open.item.id, f.layer, f.oid) }?.let { host.found = emptyList(); resume(it.file.nameWithoutExtension); return }
        app.drafts().firstOrNull { Collecting.drafts(it.json, open.item.id, f.layer, f.oid) }?.let { host.found = emptyList(); resume(it.file.nameWithoutExtension); return }
        work {
        val layer = host.layers.first { it.id == f.layer }
        val row = host.call("feature", JSONObject().put("layer", f.layer).put("oid", f.oid))
        val attributes = row.getJSONObject("attributes")
        val place = if (row.optBoolean("place")) FormState.placeOf(row.optJSONObject("geometry")) else null
        val noGeometry = row.isNull("geometry")
        val own = forms[layer.id]?.firstOrNull()
        val doc: FormDoc; var arcade = false
        if (own != null) doc = own else {
            val o = host.call("form", JSONObject().put("layer", f.layer).put("editing", true).put("place", place != null || noGeometry).put("words", formWords()))
            doc = kept(app, open.item.id, o, f.title); arcade = o.optBoolean("arcade")
        }
        filled = Filled(doc, layer.id, arcade, attributes, null) { it.edit(attributes, place ?: if (noGeometry) "" else null, f.oid, row.getString("oidField")) }
        host.found = emptyList()
        }
    }

    /** A change that needs no form, kept and sent as one that has: without a connection it waits. */
    suspend fun send(record: JSONObject, layer: LayerInfo, sent: String, later: String, undo: (() -> Unit)? = null) {
        val kept = app.store.queue(record.put("who", app.person).put("map", open.item.json()).put("layer", layer.id))
        try { app.sendKept(kept); app.store.markSent(kept); say(sent, undo) }
        catch (e: Offline) { say(later) }
        catch (e: Refused) { app.store.discard(kept); throw e }
        finally { app.collectedChanged() }
        reread(layer.id)
    }
    fun delete(f: Found) = work {
        val layer = host.layers.first { it.id == f.layer }
        host.found = emptyList()
        send(Collecting.deletion(f.title, layer.url, f.oid), layer, t("Deleted."), t("No connection. It is deleted when there is one."))
    }
    fun move(f: Found) {
        val layer = host.layers.first { it.id == f.layer }
        host.found = emptyList(); place(Placing(Offer(layer, f.title, null, null), moving = f))
        quietly("go", JSONObject().put("lon", f.lon).put("lat", f.lat).put("zoom", 17))
    }
    /** The place of a point is known: its form opens, or the point that was there moves to it. */
    fun placed(p: Placing, v: Vertex) {
        p.answer?.let { place(null); it(Collecting.place(listOf(v))); return }
        val f = p.moving ?: return fill(p.offer, listOf(v))
        fun to(v: Vertex, undo: (() -> Unit)?) = work { send(Collecting.move(f.title, p.offer.layer.url, p.offer.layer.oidField, f.oid, v), p.offer.layer, t("Moved."), t("Kept on this phone. It is sent when there is a connection."), undo) }
        place(null)
        to(v) { to(Vertex(f.lat, f.lon), null) }
    }

    /** The place of the form's record given again on the map: the form waits behind it with its answers. */
    fun replace(layer: String, title: String, now: String, answer: (String) -> Unit) {
        val l = host.layers.firstOrNull { it.id == layer }
        if (l == null) { say(t("The map is not open yet.")); return }
        keys.clearFocus()
        place(Placing(Offer(l, title, null, null), answer = answer))
        com.graticula.forms.Vertices.parse(now).firstOrNull()?.let { quietly("go", JSONObject().put("lon", it.lon).put("lat", it.lat).put("zoom", 17)) }
    }

    // The place this map was opened to show.
    LaunchedEffect(host.state) { if (host.state == MapHost.State.Ready) { app.lastMap = open.item; open.task?.shape?.let { s -> runCatching { host.call("place", JSONObject().put("shape", s)) } } } }
    // The draft this map was opened to finish.
    LaunchedEffect(Unit) { open.draft?.let { resume(it) } }

    LaunchedEffect(host.found) { val f = host.found.firstOrNull(); if (f != null && placing == null) following = false }

    val askPlace = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { may = context.located(); if (!may) { following = false; say(t("Location permission was not given.")) } }
    fun mine() {
        if (!may) { following = true; askPlace.launch(arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION)); return }
        if (!LocationManagerCompat.isLocationEnabled(context.getSystemService(LocationManager::class.java))) { say(t("Location is off on this phone.")); return }
        following = true
        val p = position
        if (p == null) say(t("Looking for your position…")) else quietly("go", JSONObject().put("lon", p.longitude).put("lat", p.latitude).put("zoom", 16))
    }

    BackHandler { if (placing != null) stopPlacing() else if (taking && again == null) take(false) else at.open = null }

    // The map is in front of an open form while the form's place is given on it.
    val front = filled == null || placing?.answer != null
    Box(Modifier.fillMaxSize()) {
        Scaffold(
            modifier = if (!front) Modifier.clearAndSetSemantics {} else Modifier,
            containerColor = Page,
            snackbarHost = { SnackbarHost(snack) },
            // This button hides its words from a screen reader and leaves the saying to its icon.
            floatingActionButton = {
                if (host.state == MapHost.State.Ready && placing == null && !taking && filled == null && offers.isNotEmpty()) ExtendedFloatingActionButton(
                    onClick = { if (offers.size == 1) choose(offers[0]) else adding = true }, containerColor = Accent, contentColor = Color.White,
                    icon = { Icon(Icons.Filled.Add, t("Add")) }, text = { Text(t("Add")) },
                )
            },
            topBar = {
                TopAppBar(
                    title = { Column {
                        Text(whole(placing?.offer?.name ?: if (taking) t("Keep an area") else area?.name ?: open.item.title), fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.semantics { heading() })
                        if (area != null && placing == null) Text(stamp((every.firstOrNull { it.id == area.id } ?: area).at).let { if (androidx.compose.ui.platform.LocalDensity.current.fontScale > 1.3f) t("On phone: {0}", it) else t("On this phone, as of {0}", it) }, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    } },
                    navigationIcon = { if (placing != null) IconButton(onClick = { stopPlacing() }) { Icon(Icons.Filled.Close, t("Cancel")) } else if (taking) IconButton(onClick = { if (again != null) at.open = null else take(false) }) { Icon(Icons.Filled.Close, t("Cancel")) } else IconButton(onClick = { at.open = null }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, t("Back")) } },
                    actions = { if (host.state == MapHost.State.Ready && placing == null && !taking && area == null && open.item.offline && host.takes && online && !host.away) IconButton(onClick = { take(true) }) { Icon(Icons.Outlined.DownloadForOffline, t("Keep an area on this phone")) }
                        if (host.state == MapHost.State.Ready && placing == null && !taking) IconButton(onClick = { layers = true }) { Icon(Icons.Outlined.Layers, t("Layers")) } },
                    colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, navigationIconContentColor = Color.White, actionIconContentColor = Color.White),
                )
            },
            bottomBar = {
                if (taking) TakingBar(host.framed != null) { asking = true }
                placing?.let { p ->
                    PlacingBar(
                        p, position, working,
                        here = { l -> val v = Vertices.fix(l.latitude, l.longitude, if (l.hasAltitude()) l.altitude else 0.0, l.accuracy.toDouble()); if (p.point) placed(p, v) else { place(Placing(p.offer, p.points + v)); quietly("go", JSONObject().put("lon", l.longitude).put("lat", l.latitude)) } },
                        locate = { mine() },
                        add = { work { val c = host.call("centre"); val v = Vertices.fix(c.getDouble("lat"), c.getDouble("lon"), 0.0, 0.0); if (p.point) { working = false; placed(p, v) } else if (p.points.lastOrNull() != v) place(Placing(p.offer, p.points + v)) } },
                        undo = { place(Placing(p.offer, p.points.dropLast(1))) }, done = { fill(p.offer, p.points) },
                    )
                }
            },
        ) { pad ->
            Box(Modifier.fillMaxSize().padding(pad)) {
                key(host.view) { AndroidView(factory = { host.view.also { v -> (v.parent as? android.view.ViewGroup)?.removeView(v) } }, modifier = Modifier.fillMaxSize().clip(androidx.compose.ui.graphics.RectangleShape)) }
                if (working) LinearProgressIndicator(Modifier.fillMaxWidth().align(Alignment.TopCenter).semantics { contentDescription = t("Working…"); liveRegion = LiveRegionMode.Polite }, color = Accent, trackColor = AccentSoft)
                when (val s = host.state) {
                    is MapHost.State.Loading -> Surface(Modifier.align(Alignment.TopCenter).padding(16.dp), shape = RoundedCornerShape(50), color = Color.White, shadowElevation = 3.dp) {
                        Row(Modifier.padding(horizontal = 16.dp, vertical = 10.dp).semantics { liveRegion = LiveRegionMode.Polite }, verticalAlignment = Alignment.CenterVertically) { CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp, color = Accent); Spacer(Modifier.width(10.dp)); Text(t("Opening the map…"), color = Ink) }
                    }
                    is MapHost.State.Failed -> Surface(Modifier.fillMaxSize(), color = Page) {
                        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp)) { Box1 {
                            Text(t("This map could not be opened"), fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.semantics { heading() })
                            Note(s.message, Ink)
                            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                if (s.signIn) Button(onClick = at::signInAgain) { Text(t("Sign in")) }
                                if (s.away && kept != null) Button(onClick = ::fromPhone) { Text(t("Open the area on this phone")) }
                                OutlinedButton(onClick = { host.again(at) }) { Text(t("Try again")) }
                            }
                        } }
                    }
                    is MapHost.State.Ready -> {
                        if (placing != null) Cross(Modifier.align(Alignment.Center))
                        Column(Modifier.align(Alignment.TopCenter).padding(12.dp).padding(end = 56.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            if (area != null && host.outside) Banner(t("Outside the area on this phone. Features here are not shown."), t("Back to the area")) { following = false; quietly("home") }
                            if (placing == null) {
                                val out = host.away || !online
                                if ((host.failed.isNotEmpty() || (out && kept != null)) && host.found.isEmpty() && host.record == null && !taking && area == null) Banner(if (out) t("No connection. You see what was already read and can go on collecting.") else t("Could not be read just now: {0}", host.failed.joinToString(", ")), t("Open the area on this phone").takeIf { out && kept != null }, ::fromPhone)
                                if (host.partly.isNotEmpty() && !taking) Banner(t("Zoom in to see all of: {0}", host.partly.joinToString(", ")))
                            }
                        }
                        Column(Modifier.align(Alignment.TopEnd).padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            MapButton(Icons.Filled.Add, t("Zoom in")) { quietly("zoom", JSONObject().put("by", 1)) }
                            MapButton(Icons.Filled.Remove, t("Zoom out")) { quietly("zoom", JSONObject().put("by", -1)) }
                            MapButton(Icons.Outlined.Home, t("The map's own view")) { following = false; quietly("home") }
                            MapButton(if (position == null) Icons.Outlined.LocationSearching else Icons.Outlined.MyLocation, t("My location"), following) { mine() }
                        }
                    }
                }
            }
        }

        filled?.let { f ->
            key(f) {
                Box(if (front) Modifier.zIndex(-1f).clearAndSetSemantics {} else Modifier) {
                DisposableEffect(Unit) { onDispose { app.release() } }
                var before = remember { JSONObject() }
                val mark: (JSONObject) -> Unit = { o -> o.put("who", app.person).put("map", open.item.json()).put("layer", f.layer).put("arcade", f.arcade).put("original", f.original) }
                FillScreen(
                    Filling(
                        app.account, app.store, at::launch, send = app::sendKept, leave = { filled = null; app.collectedChanged() },
                        finished = { queued, message ->
                            filled = null; app.collectedChanged()
                            if (queued) say(if (app.account.signedIn) t("Kept on this phone. It is sent when there is a connection.") else t("Kept on this phone. It is sent when you sign in again.")) else { say(message ?: t("Sent.")); scope.launch { runCatching { reread(f.layer) } } }
                        },
                        rules = if (!f.arcade) null else { st ->
                            host.drawn()
                            val o = host.call("rules", JSONObject().put("layer", f.layer).put("values", st.attributes()).put("original", f.original ?: JSONObject()).put("geometry", st.place() ?: JSONObject.NULL).put("editing", st.editing != null).put("before", before.takeIf { it.length() > 0 } ?: JSONObject.NULL))
                            before = o.optJSONObject("shown") ?: JSONObject()
                            Collecting.calculated(o)
                        },
                        submit = if (f.original != null) t("Save changes") else null, mark = mark, fromMap = true,
                        toMap = { now, answer -> replace(f.layer, f.doc.title, now, answer) }, behind = front,
                    ),
                    f.doc, f.draft, f.begin,
                )
                }
            }
        }
    }

    if (asking) host.framed?.let { e -> TakeSheet(app, host, open.item, e, again, forms.values.flatten().map { it.id }.distinct(), draft, close = { asking = false; quietly("ground", JSONObject().put("layers", JSONObject.NULL)) }) { name -> asking = false; at.said = t("“{0}” is being put on this phone.", name); at.open = null } }

    if (adding) ModalBottomSheet(onDismissRequest = { adding = false }, containerColor = Color.White) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(bottom = 24.dp)) {
            SheetTitle(t("What do you want to add?"))
            offers.groupBy { it.layer.id }.values.forEachIndexed { i, of ->
                if (i > 0) HorizontalDivider(Modifier.padding(horizontal = 20.dp, vertical = 4.dp), color = Line)
                val title = of[0].layer.title
                if (of.size > 1 || of[0].name != title) Text(whole(title), color = Muted, fontSize = 14.sp, modifier = Modifier.padding(start = 20.dp, end = 20.dp, top = 12.dp, bottom = 2.dp))
                of.forEach { o -> Box(Modifier.fillMaxWidth().heightIn(min = 52.dp).clickable(role = Role.Button) { choose(o) }.padding(horizontal = 20.dp, vertical = 10.dp), contentAlignment = Alignment.CenterStart) { Text(o.name, color = Ink, fontSize = 17.sp) } }
            }
        }
    }

    if (layers) ModalBottomSheet(onDismissRequest = { layers = false }, containerColor = Color.White) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(bottom = 24.dp)) {
            SheetTitle(t("Layers"))
            if (host.layers.isEmpty()) Text(t("This map has no layers."), color = Muted, modifier = Modifier.padding(horizontal = 20.dp))
            host.layers.asReversed().forEach { l ->
                val why = if (l.problem.isNotEmpty()) t("Could not be drawn: {0}", l.problem) else if (l.kind == "table") t("A table, not drawn on the map") else null
                Row(
                    Modifier.fillMaxWidth().heightIn(min = 56.dp).then(if (why == null) Modifier.toggleable(l.visible, role = Role.Switch) { on -> host.show(l.id, on); quietly("show", JSONObject().put("layer", l.id).put("on", on)) } else Modifier).padding(horizontal = 20.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(Modifier.weight(1f)) { Text(l.title, color = Ink); why?.let { Text(it, color = Muted, fontSize = 14.sp) } }
                    if (why == null) Switch(l.visible, null)
                }
            }
        }
    }

    if (host.found.isNotEmpty() && placing == null && filled == null && discarding == null) ModalBottomSheet(onDismissRequest = { host.found = emptyList(); quietly("light") }, containerColor = Color.White) {
        FeatureSheet(app, host, open.item.id, forms, working, { quietly("light", JSONObject().put("layer", it.layer).put("oid", it.oid)) }, ::say, edit = { quietly("light"); edit(it) }, move = { quietly("light"); move(it) }, delete = { deleting = it })
    }

    host.record?.let { made ->
        val k = app.waiting().firstOrNull { it.created == made }
        if (k == null || placing != null || filled != null) { LaunchedEffect(made) { host.record = null } } else ModalBottomSheet(onDismissRequest = { host.record = null }, containerColor = Color.White) {
            Column(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(k.json.optString("title"), fontSize = 20.sp, fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.semantics { heading() })
                if (k.message.isNotEmpty()) Note(t("Not sent: {0}", k.message)) else Text(t("Waits to be sent."), color = Muted)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (k.json.has("answers") && !app.store.arrived(k)) Button(onClick = { host.record = null; resume(k.file.nameWithoutExtension) }) { Icon(Icons.Outlined.Edit, null, Modifier.size(18.dp)); Spacer(Modifier.width(8.dp)); Text(t("Edit")) }
                    OutlinedButton(onClick = { host.record = null; discarding = k }) { GiveUp(app, k) }
                }
            }
        }
    }
    discarding?.let { k -> DiscardDialog(app, k) { discarding = null } }
    if (dropping) AlertDialog(
        onDismissRequest = { dropping = false }, title = { Text(t("Discard this drawing?")) },
        text = { Text(t("What you have placed so far is not kept.")) },
        confirmButton = { TextButton(onClick = { dropping = false; place(null) }) { Text(t("Discard drawing"), color = Bad) } },
        dismissButton = { TextButton(onClick = { dropping = false }) { Text(t("Keep drawing")) } },
    )
    deleting?.let { f ->
        AlertDialog(
            onDismissRequest = { deleting = null }, title = { Text(t("Delete this feature?")) },
            text = { Text(if (f.title == f.layerTitle) t("This feature is deleted from {0} for everyone.", f.layerTitle) else t("“{0}” is deleted from {1} for everyone.", f.title, f.layerTitle)) },
            confirmButton = { TextButton(onClick = { deleting = null; quietly("light"); delete(f) }) { Text(t("Delete"), color = Bad) } },
            dismissButton = { TextButton(onClick = { deleting = null }) { Text(t("Cancel")) } },
        )
    }
}

/** What the page writes into a layer's own form in the phone's language. */
private fun formWords() = JSONObject().put("location", t("Location")).put("photo", t("Photo")).put("between", t("Between {0} and {1}.")).put("length", t("Between {0} and {1} characters."))

/** A layer's form as the page made it, kept on the phone so that its draft opens without the map. */
private fun kept(app: FieldApp, map: String, answer: JSONObject, title: String? = null): FormDoc {
    val doc = answer.getJSONObject("doc"); val id = Collecting.fileName(map, doc.getString("id"))
    doc.put("id", id)
    title?.let { doc.put("title", it) }
    val text = doc.toString()
    app.store.keepForm(id, text)
    return FormDoc.parse(text)
}

@Composable
private fun SheetTitle(words: String) = Text(words, fontSize = 20.sp, fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.padding(horizontal = 20.dp, vertical = 6.dp).semantics { heading() })

@Composable
private fun Banner(words: String, act: String? = null, press: () -> Unit = {}) = Surface(shape = RoundedCornerShape(10.dp), color = Color.White, shadowElevation = 3.dp) { Column {
    Text(words, color = Ink, fontSize = 14.sp, modifier = Modifier.padding(horizontal = 14.dp, vertical = 10.dp).semantics { liveRegion = LiveRegionMode.Polite })
    if (act != null) TextButton(onClick = press, modifier = Modifier.heightIn(min = 48.dp).padding(horizontal = 2.dp)) { Text(act) }
} }

@Composable
private fun MapButton(icon: ImageVector, words: String, on: Boolean? = null, press: () -> Unit) = Surface(shape = RoundedCornerShape(10.dp), color = if (on == true) Accent else Color.White, shadowElevation = 3.dp) {
    IconButton(onClick = press, modifier = if (on == null) Modifier else Modifier.semantics { stateDescription = if (on) t("The map follows you") else t("The map does not follow you") }) { Icon(icon, words, tint = if (on == true) Color.White else Ink) }
}

/** The cross in the middle of the map, dark on white so that it is seen on any ground. */
@Composable
private fun Cross(modifier: Modifier) = Canvas(modifier.size(48.dp)) {
    val c = center; val r = size.minDimension / 2; val gap = r * 0.2f
    for ((color, width) in listOf(Color.White to 6.dp.toPx(), Ink to 2.5f.dp.toPx())) for (d in listOf(Offset(1f, 0f), Offset(-1f, 0f), Offset(0f, 1f), Offset(0f, -1f))) drawLine(color, c + d * gap, c + d * r, width)
    drawCircle(Color.White, 4.dp.toPx(), c); drawCircle(Bad, 2.5f.dp.toPx(), c)
}

@Composable
private fun PlacingBar(p: Placing, position: Location?, busy: Boolean, here: (Location) -> Unit, locate: () -> Unit, add: () -> Unit, undo: () -> Unit, done: () -> Unit) = Surface(color = Color.White, shadowElevation = 8.dp) {
    val need = if (p.area) 3 else 2
    Column(Modifier.fillMaxWidth().navigationBarsPadding().padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Text(
            if (p.point) t("Move the map until the cross is on the place.")
            else if (p.points.isEmpty()) t("Move the map until the cross is on the first point.")
            else if (p.points.size < need) t("Points: {0}. At least {1} are needed.", p.points.size, need) else t("Points: {0}. Add more, or finish.", p.points.size),
            color = Ink, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
        )
        Button(onClick = add, enabled = !busy, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Text(if (p.moving != null || p.answer != null) t("Move it here") else if (p.point) t("Add it here") else t("Add a point here"), fontSize = 16.sp) }
        val moves = p.moving != null
            OutlinedButton(onClick = { if (position == null) locate() else here(position) }, enabled = !busy, modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) {
                Icon(Icons.Outlined.MyLocation, null, Modifier.size(18.dp)); Spacer(Modifier.width(8.dp))
                Text(
                    if (position == null) t("Find my location")
                    else if (position.hasAccuracy()) Math.round(position.accuracy).let { if (moves) t("Move to my location (±{0} m)", it) else t("Use my location (±{0} m)", it) }
                    else if (moves) t("Move to my location") else t("Use my location"),
                )
            }
            // Always in the same two places, whatever the line above them says: they are pressed without looking.
            if (!p.point) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = undo, enabled = p.points.isNotEmpty() && !busy, modifier = Modifier.weight(1f).heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp)) { Icon(Icons.AutoMirrored.Outlined.Undo, null, Modifier.size(18.dp)); Spacer(Modifier.width(8.dp)); Text(t("Undo")) }
                Button(onClick = done, enabled = p.points.size >= need && !busy, modifier = Modifier.weight(1f).heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp), colors = ButtonDefaults.buttonColors(containerColor = Good)) { Text(t("Finish")) }
            }
    }
}

/** What is under a finger: one feature at a time, with what its pop-up says and what may be done with it. */
@Composable
private fun FeatureSheet(app: FieldApp, host: MapHost, map: String, forms: Map<String, List<FormDoc>>, busy: Boolean, light: (Found) -> Unit, say: (String) -> Unit, edit: (Found) -> Unit, move: (Found) -> Unit, delete: (Found) -> Unit) {
    val all = host.found
    var i by remember(all) { mutableIntStateOf(0) }
    val f = all[i.coerceIn(0, all.size - 1)]
    val layer = host.layers.firstOrNull { it.id == f.layer }
    val context = LocalContext.current
    LaunchedEffect(f) { light(f) }
    var problem by remember(f) { mutableStateOf<String?>(null) }
    var away by remember(f) { mutableStateOf(false) }
    val files by produceState(emptyList<FieldApi.Attachment>(), f) { value = if (!f.attachments || layer == null) emptyList() else runCatching { app.api.attachments(layer.url, f.oid) }.getOrElse { e -> app.keptFiles(layer.url, f.oid).takeIf { e is Offline } ?: emptyList<FieldApi.Attachment>().also { if (e is Offline) away = true else problem = t("Its photos and files could not be read.") } } }
    fun go(intent: Intent, otherwise: String) { try { context.startActivity(intent) } catch (e: ActivityNotFoundException) { problem = otherwise } }

    Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(start = 20.dp, end = 20.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        if (all.size > 1) Row(verticalAlignment = Alignment.CenterVertically) {
            Text(t("{0} of {1} here", i + 1, all.size), color = Muted, modifier = Modifier.weight(1f).semantics { liveRegion = LiveRegionMode.Polite })
            IconButton(onClick = { i-- }, enabled = i > 0) { Icon(Icons.AutoMirrored.Filled.KeyboardArrowLeft, t("Previous")) }
            IconButton(onClick = { i++ }, enabled = i < all.size - 1) { Icon(Icons.AutoMirrored.Filled.KeyboardArrowRight, t("Next")) }
        }
        Column {
            Text(whole(f.title), fontSize = 20.sp, fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.semantics { heading() })
            if (f.layerTitle != f.title) Text(f.layerTitle, color = Muted, fontSize = 14.sp)
        }
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            if (layer?.update == true) Button(onClick = { edit(f) }, enabled = !busy) { Icon(Icons.Outlined.Edit, null, Modifier.size(18.dp)); Spacer(Modifier.width(8.dp)); Text(t("Edit")) }
            if (layer?.update == true && layer.geometryType == "esriGeometryPoint") OutlinedButton(onClick = { move(f) }, enabled = !busy) { Icon(Icons.Outlined.OpenWith, null, Modifier.size(18.dp)); Spacer(Modifier.width(8.dp)); Text(t("Move")) }
            OutlinedButton(onClick = { go(Intent(Intent.ACTION_VIEW, Uri.parse("geo:${f.lat},${f.lon}?q=${f.lat},${f.lon}(${Uri.encode(f.title)})")), t("No app on this phone gives directions.")) }) { Icon(Icons.Outlined.Directions, null, Modifier.size(18.dp)); Spacer(Modifier.width(8.dp)); Text(t("Directions")) }
            if (layer?.delete == true) OutlinedButton(onClick = { delete(f) }, enabled = !busy) { Icon(Icons.Outlined.Delete, null, Modifier.size(18.dp), tint = Bad); Spacer(Modifier.width(8.dp)); Text(t("Delete"), color = Bad) }
        }
        if (app.waiting().any { Collecting.concerns(it.json, map, f.layer, f.oid) }) Text(t("Your change waits to be sent."), color = Ink, modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).background(Color(0xFFFEF3E2)).padding(horizontal = 12.dp, vertical = 10.dp))
        else if (app.drafts().any { Collecting.drafts(it.json, map, f.layer, f.oid) }) Text(t("You have unfinished changes to this feature."), color = Ink, modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).background(Color(0xFFFEF3E2)).padding(horizontal = 12.dp, vertical = 10.dp))
        problem?.let { Note(it) }
        f.parts.forEach { p ->
            p.title?.let { Text(it, fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.semantics { heading() }) }
            p.text?.let { SelectionContainer { Text(it, color = Ink) } }
            p.rows.forEach { r ->
                Column(Modifier.fillMaxWidth().then(r.link?.let { l -> Modifier.clickable(role = Role.Button) { go(Intent(Intent.ACTION_VIEW, Uri.parse(l)), t("No app on this phone opens this link.")) } } ?: Modifier).semantics(mergeDescendants = true) {}) {
                    Text(r.label, color = Muted, fontSize = 14.sp)
                    Text(r.value, color = if (r.link != null) Accent else Ink)
                }
            }
        }
        if (f.left > 0) Text(t("This pop-up also has charts, pictures or related records, which this app does not show yet."), color = Muted, fontSize = 14.sp)
        if (away) Text(t("Its photos are seen only with a connection."), color = Muted)
        files.forEach { a -> FileRow(app, a, { problem = it }) { file -> go(viewing(context, file, a.type), t("No app on this phone opens this file.")) } }
    }
}

internal fun viewing(c: Context, file: File, type: String) = Intent(Intent.ACTION_VIEW).setDataAndType(FileProvider.getUriForFile(c, c.packageName + ".files", file), type).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)

/** A photo shown, or a file by its name; either opens in the phone's own viewer. */
@Composable
internal fun FileRow(app: FieldApp, a: FieldApi.Attachment, failed: (String) -> Unit, most: androidx.compose.ui.unit.Dp = 280.dp, open: (File) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    suspend fun read(): File {
        val dir = File(context.cacheDir, "seen").apply { mkdirs() }
        val file = File(dir, a.url.hashCode().toUInt().toString(16) + "-" + a.name.replace(Regex("[^\\p{L}\\p{N}._-]"), "_").takeLast(80))
        if (!file.exists()) { val b = try { app.api.bytes(a.url) } catch (e: Offline) { app.areas.kept(a.url)?.readBytes() ?: throw e }; kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) { file.writeBytes(b) } }
        return file
    }
    val picture by produceState<ImageBitmap?>(null, a) { if (a.picture) value = runCatching { val f = read(); kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Default) { Pictures.decode(f, 1000)?.first?.asImageBitmap() } }.getOrNull() }
    fun press() { scope.launch { try { open(read()) } catch (e: Offline) { failed(e.message ?: "") } catch (e: Refused) { failed(e.message ?: "") } } }
    val p = picture
    if (p != null) Image(p, a.name, Modifier.fillMaxWidth().heightIn(max = most).clip(RoundedCornerShape(10.dp)).clickable(role = Role.Button) { press() }, contentScale = ContentScale.Crop)
    else Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(role = Role.Button) { press() }, verticalAlignment = Alignment.CenterVertically) { Icon(Icons.Outlined.AttachFile, null, tint = Accent); Spacer(Modifier.width(10.dp)); Text(whole(a.name), color = Accent) }
}
