package com.graticula.forms

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Paint
import android.graphics.RectF
import android.util.LruCache
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateCentroid
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Remove
import androidx.compose.material.icons.outlined.Delete
import androidx.compose.material.icons.outlined.FitScreen
import androidx.compose.material.icons.outlined.MyLocation
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.AbsoluteAlignment
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.util.Locale
import kotlin.math.roundToInt
import com.graticula.mobile.*

/**
 * `geotrace` and `geoshape`: points tapped on a map, added from the device's position, or typed, as `fill.js`
 * `verticesWidget`. The boxes and the list are the way to answer without seeing or touching the map, so nothing here
 * needs a drag.
 */
@Composable
fun PointsField(q: Question, value: String, ground: Ground?, readOnly: Boolean, set: (String) -> Unit) {
    val points = Vertices.parse(value)
    var said by remember { mutableStateOf("") }
    var bad by remember { mutableStateOf(false) }
    var lat by remember { mutableStateOf("") }
    var lon by remember { mutableStateOf("") }
    fun say(words: String, wrong: Boolean = false) { said = words; bad = wrong }
    fun add(v: Vertex) = set(Vertices.text(points + v))

    val locator = rememberLocator(failed = { say(it, true) }) { loc ->
        add(Vertices.fix(loc.latitude, loc.longitude, if (loc.hasAltitude()) loc.altitude else 0.0, if (loc.hasAccuracy()) loc.accuracy.toDouble() else 0.0))
        say(t("Point {0} added, accurate to {1} m.", points.size + 1, loc.accuracy.roundToInt()))
    }

    Column {
        PointsMap(q.type, points, ground, readOnly, note = { say(it) }) { la, lo ->
            add(Vertex(Vertices.fixed(la, 7), Vertices.fixed(lo, 7)))
            say(t("Point {0} added on the map.", points.size + 1))
        }
        if (!readOnly) {
            Text(
                if (ground == null) t("This form names no basemap. The grid shows latitude and longitude.") + " " + t("Zoom in close and tap the map to add each point in turn. Two fingers move the map.")
                else t("Zoom in close and tap the map to add each point in turn. Two fingers move the map."),
                color = Muted, fontSize = 13.sp, modifier = Modifier.padding(top = 6.dp, bottom = 8.dp),
            )
            Buttons {
                OutlinedButton(onClick = { say(t("Finding your location…")); locator.start() }, enabled = !locator.busy, shape = RoundedCornerShape(10.dp)) {
                    if (locator.busy) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp) else Icon(Icons.Outlined.MyLocation, null)
                    Spacer(Modifier.width(8.dp)); Text(t("Add my position"))
                }
                TextButton(onClick = { set(Vertices.text(points.dropLast(1))); say(t("Point {0} removed.", points.size)) }, enabled = points.isNotEmpty()) { Text(t("Remove last point")) }
                if (points.size > 1) TextButton(onClick = { set(""); say(t("All points removed.")) }) { Text(t("Remove all points")) }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 4.dp)) {
                @Composable fun box(label: String, v: String, change: (String) -> Unit) = OutlinedTextField(
                    value = v, onValueChange = { change(decimalText(it)) }, label = { Text(label) }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                    textStyle = ltrStyle(),
                    colors = OutlinedTextFieldDefaults.colors(unfocusedBorderColor = Outline), modifier = Modifier.weight(1f),
                )
                box(t("Latitude"), lat) { lat = it }
                box(t("Longitude"), lon) { lon = it }
            }
            TextButton(onClick = {
                val a = lat.trim().replace(',', '.').toDoubleOrNull(); val b = lon.trim().replace(',', '.').toDoubleOrNull()
                if (a == null || b == null || a !in -90.0..90.0 || b !in -180.0..180.0) say(t("Type a latitude between -90 and 90 and a longitude between -180 and 180."), true)
                else { add(Vertex(a, b)); lat = ""; lon = ""; say(t("Point {0} added.", points.size + 1)) }
            }, modifier = Modifier.heightIn(min = 48.dp)) { Text(t("Add typed point")) }
        }
        points.forEachIndexed { i, p ->
            Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(t("Point {0}: {1}", i + 1, coordinates(p.lat, p.lon, 5)), color = Ink, fontSize = 15.sp, modifier = Modifier.weight(1f))
                if (!readOnly) IconButton(onClick = {
                    set(Vertices.text(points.filterIndexed { at, _ -> at != i })); say(t("Point {0} removed.", i + 1))
                }) { Icon(Icons.Outlined.Delete, t("Remove point {0}", i + 1), tint = Muted) }
            }
        }
        if (points.isNotEmpty()) Text(pointsSaid(q.type, points.size), color = Muted, fontSize = 14.sp)
        Said(said, bad)
    }
}

/** What so many points are: a line, a closed area, or not enough yet. */
fun pointsSaid(type: String, count: Int): String = when {
    count < Vertices.needed(type) -> t("At least {0} points are needed.", Vertices.needed(type))
    type == "geoshape" -> t("{0} points; the area is closed.", count)
    else -> t("A line of {0} points.", count)
}

/** `41.01230, 28.97840`, kept left to right inside a right-to-left sentence, where the pair would otherwise swap. */
fun coordinates(lat: Double, lon: Double, places: Int): String = "\u2066" + "%.${places}f, %.${places}f".format(Locale.ROOT, lat, lon) + "\u2069"

/**
 * The map itself, drawn by the app: the form's tiles or a grid of latitude and longitude, a scale bar, and the points.
 * One finger scrolls the form and a tap places a point; two fingers, or the buttons, move the map. A tap from far out
 * zooms in on the place instead of answering, as on the web, which is also how to get about without a drag.
 */
@Composable
private fun PointsMap(type: String, points: List<Vertex>, ground: Ground?, readOnly: Boolean, note: (String) -> Unit, place: (Double, Double) -> Unit) {
    val context = LocalContext.current
    val density = LocalDensity.current.density.toDouble()
    val scope = rememberCoroutineScope()
    val tiles = remember(ground) { ground?.let { Tiles(context, it, scope) } }
    var size by remember { mutableStateOf(IntSize.Zero) }
    var view by remember { mutableStateOf<MapView?>(null) }

    LaunchedEffect(size) {
        if (size.width == 0) return@LaunchedEffect
        val held = view
        view = if (held != null) held.copy(width = size.width, height = size.height) else {
            // The web form opens on the points, then on the device's place, then on 39 N 35 E.
            val start = MapView(39.0, 35.0, 5.0, size.width, size.height, density)
            if (points.isNotEmpty()) start.fitted(points)
            else lastPlace(context)?.let { start.copy(lat = it.latitude, lon = it.longitude, zoom = MapView.PLACE_ZOOM + 1) } ?: start
        }
    }
    // A point added from the device or typed may be off the screen: the map goes to it.
    LaunchedEffect(points) { view?.let { v -> if (points.isNotEmpty() && !v.shows(points.last())) view = v.fitted(points) } }

    val tap by rememberUpdatedState { x: Double, y: Double ->
        view?.let { v ->
            val la = v.latAt(y); val lo = v.lonAt(x)
            if (v.zoom < MapView.PLACE_ZOOM) { view = v.copy(lat = la, lon = lo, zoom = MapView.PLACE_ZOOM + 1); if (!readOnly) note(t("Zoomed in. Tap again to place it.")) }
            else if (!readOnly) place(la, lo)
        }
        Unit
    }
    val description = t("Map of the points. Use the boxes below to type them.")

    Box(Modifier.fillMaxWidth().height(280.dp).clip(RoundedCornerShape(10.dp)).border(1.dp, Outline, RoundedCornerShape(10.dp))) {
        Canvas(
            Modifier.fillMaxSize().clipToBounds().background(Color(0xFFF1F4F8)).onSizeChanged { size = it }.semantics { contentDescription = description }
                .pointerInput(Unit) {
                    awaitEachGesture {
                        val down = awaitFirstDown(requireUnconsumed = false)
                        var single = true
                        while (true) {
                            val event = awaitPointerEvent()
                            if (event.changes.count { it.pressed } >= 2) {
                                single = false
                                val pan = event.calculatePan(); val zoom = event.calculateZoom(); val at = event.calculateCentroid(useCurrent = false)
                                if (at.x.isFinite() && zoom > 0) view = view?.moved(pan.x.toDouble(), pan.y.toDouble(), kotlin.math.log2(zoom.toDouble()), at.x.toDouble(), at.y.toDouble())
                                event.changes.forEach { it.consume() }
                            }
                            val first = event.changes.firstOrNull { it.id == down.id }
                            if (first != null && (first.isConsumed || (first.position - down.position).getDistance() > viewConfiguration.touchSlop)) single = false
                            if (event.changes.none { it.pressed }) {
                                if (single && first != null) { first.consume(); tap(first.position.x.toDouble(), first.position.y.toDouble()) }
                                break
                            }
                        }
                    }
                },
        ) {
            val v = view ?: return@Canvas
            val loaded = tiles?.version ?: 0 // read, so that a tile that arrives is drawn
            drawIntoCanvas { if (loaded >= 0) drawMap(it.nativeCanvas, v, type, points, tiles, density.toFloat()) }
        }
        Column(Modifier.align(Alignment.TopEnd).padding(8.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            MapButton(Icons.Filled.Add, t("Zoom in")) { view = view?.zoomed(1.0) }
            MapButton(Icons.Filled.Remove, t("Zoom out")) { view = view?.zoomed(-1.0) }
            if (points.isNotEmpty()) MapButton(Icons.Outlined.FitScreen, t("Show all points")) { view = view?.fitted(points) }
        }
        if (ground != null) Column(Modifier.align(AbsoluteAlignment.BottomRight).background(Color.White.copy(alpha = 0.85f)).padding(horizontal = 4.dp, vertical = 2.dp)) {
            Text(ground.credit, color = Ink, fontSize = 10.sp, lineHeight = 12.sp, style = TextStyle(textDirection = TextDirection.Ltr))
        }
    }
    if (tiles?.failed == true) Text(t("The basemap could not be loaded. You can still place points."), color = Muted, fontSize = 13.sp, modifier = Modifier.padding(top = 6.dp))
}

@Composable
private fun MapButton(icon: ImageVector, name: String, onClick: () -> Unit) =
    IconButton(onClick, Modifier.size(48.dp).clip(RoundedCornerShape(8.dp)).background(Color.White).border(1.dp, Outline, RoundedCornerShape(8.dp))) { Icon(icon, name, tint = Ink) }

private fun drawMap(canvas: android.graphics.Canvas, v: MapView, type: String, points: List<Vertex>, tiles: Tiles?, density: Float) {
    val p = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    val step = v.gridStep(80.0 * density)
    val places = maxOf(0, Math.ceil(-kotlin.math.log10(step) - 1e-9).toInt())
    fun degrees(d: Double) = "%.${places}f°".format(Locale.ROOT, d)
    // The grid is under the tiles, so a form's map with no signal still says where it is.
    p.color = 0xFFC3CBD8.toInt(); p.strokeWidth = density; p.textSize = 11 * density
    val east = v.lon + 180.0 * v.width / (256.0 * density * Math.pow(2.0, v.zoom))
    val west = 2 * v.lon - east
    val lons = v.lines(west - (east - west) / 2, east + (east - west) / 2, step).filter { it in -180.0..180.0 }
    val lats = v.lines(v.latAt(v.height.toDouble()), v.latAt(0.0), step)
    lons.forEach { val x = v.x(it).toFloat(); canvas.drawLine(x, 0f, x, v.height.toFloat(), p) }
    lats.forEach { val y = v.y(it).toFloat(); canvas.drawLine(0f, y, v.width.toFloat(), y, p) }

    val drawn = if (tiles == null) 0 else v.tiles(tiles.ground.maxZoom).count { tile ->
        val bmp = tiles.get(tile) ?: return@count false
        canvas.drawBitmap(bmp, null, RectF(tile.left.toFloat(), tile.top.toFloat(), (tile.left + tile.size).toFloat(), (tile.top + tile.size).toFloat()), p)
        true
    }
    if (drawn == 0) {
        p.color = 0xFF5B6475.toInt()
        lons.forEach { canvas.drawText(degrees(it), v.x(it).toFloat() + 3 * density, 13 * density, p) }
        lats.forEach { canvas.drawText(degrees(it), 4 * density, v.y(it).toFloat() - 3 * density, p) }
    }

    // The points, joined in their order; an area is closed and tinted from its third.
    val blue = 0xFF1565D8.toInt()
    if (points.size > 1) {
        val path = android.graphics.Path()
        points.forEachIndexed { i, q -> val x = v.x(q.lon).toFloat(); val y = v.y(q.lat).toFloat(); if (i == 0) path.moveTo(x, y) else path.lineTo(x, y) }
        if (type == "geoshape" && points.size > 2) {
            path.close()
            p.style = Paint.Style.FILL; p.color = 0x331565D8; canvas.drawPath(path, p)
        }
        p.style = Paint.Style.STROKE; p.color = blue; p.strokeWidth = 3 * density; p.strokeJoin = Paint.Join.ROUND
        canvas.drawPath(path, p)
    }
    p.textAlign = Paint.Align.CENTER; p.textSize = 11 * density; p.isFakeBoldText = true
    points.forEachIndexed { i, q ->
        val x = v.x(q.lon).toFloat(); val y = v.y(q.lat).toFloat()
        p.style = Paint.Style.FILL; p.color = -1; canvas.drawCircle(x, y, 11 * density, p)
        p.color = blue; canvas.drawCircle(x, y, 9 * density, p)
        p.color = -1; canvas.drawText("${i + 1}", x, y + 4 * density, p)
    }

    // The scale bar: measured at the middle of the map, as Web Mercator stretches with latitude.
    val (metres, length) = v.scaleBar(100.0 * density)
    val words = if (metres >= 1000) "${Vertices.js(metres / 1000)} km" else "${Vertices.js(metres)} m"
    val y = v.height - 10 * density; val x = 10 * density
    p.style = Paint.Style.FILL; p.color = 0xD9FFFFFF.toInt()
    canvas.drawRect(x - 4 * density, y - 20 * density, x + length.toFloat() + 4 * density, y + 4 * density, p)
    p.color = 0xFF101826.toInt(); p.strokeWidth = 2 * density; p.style = Paint.Style.STROKE
    canvas.drawLines(floatArrayOf(x, y, x + length.toFloat(), y, x, y, x, y - 5 * density, x + length.toFloat(), y, x + length.toFloat(), y - 5 * density), p)
    p.style = Paint.Style.FILL; p.isFakeBoldText = false
    canvas.drawText(words, x + length.toFloat() / 2, y - 7 * density, p)
}

/**
 * The form's tiles, from the address the form names and nowhere else: held in memory, kept a week in the app's cache, and
 * asked for two at a time under the app's own name, as OpenStreetMap's tile policy asks of an app.
 */
private class Tiles(private val context: Context, val ground: Ground, private val scope: CoroutineScope) {
    private val dir = File(context.cacheDir, "tiles/" + ground.name).apply { mkdirs() }
    private val memory = object : LruCache<String, Bitmap>(24 * 1024 * 1024) { override fun sizeOf(key: String, value: Bitmap) = value.byteCount }
    private val asked = HashSet<String>()
    private val gate = Semaphore(2)
    var version by mutableIntStateOf(0)
    var failed by mutableStateOf(false)

    init {
        // The cache is held to about 2,000 tiles, the oldest going first.
        scope.launch(Dispatchers.IO) { dir.listFiles()?.sortedByDescending { it.lastModified() }?.drop(2000)?.forEach { it.delete() } }
    }

    fun get(tile: MapView.Tile): Bitmap? {
        val key = "${tile.z}-${tile.x}-${tile.y}"
        memory.get(key)?.let { return it }
        if (asked.add(key)) scope.launch {
            val bmp = withContext(Dispatchers.IO) { gate.withPermit { read(key, ground.at(tile)) } }
            if (bmp != null) { memory.put(key, bmp); asked.remove(key); failed = false; version++ }
            else {
                failed = true
                // Asked again after a while: the signal may be back.
                kotlinx.coroutines.delay(30_000)
                asked.remove(key); version++
            }
        }
        return null
    }

    private fun read(key: String, url: String): Bitmap? {
        val f = File(dir, "$key.png")
        val fresh = f.exists() && System.currentTimeMillis() - f.lastModified() < 7L * 24 * 3600 * 1000
        if (!fresh) runCatching {
            val c = URL(url).openConnection() as HttpURLConnection
            try {
                c.connectTimeout = 10_000; c.readTimeout = 15_000
                c.setRequestProperty("User-Agent", context.packageName + " Android (Graticula)")
                if (c.responseCode == 200) {
                    val part = File(dir, "$key.part")
                    c.inputStream.use { input -> part.outputStream().use { input.copyTo(it) } }
                    part.renameTo(f)
                }
            } finally { c.disconnect() }
        }
        return if (f.exists()) BitmapFactory.decodeFile(f.path) else null
    }
}
