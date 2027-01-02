package com.graticula.field

import com.graticula.forms.optStringOrNull
import com.graticula.mobile.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.security.MessageDigest
import java.util.concurrent.atomic.AtomicInteger

/** A layer whose rows an area keeps. */
data class Kept(val id: String, val title: String, val url: String, val where: String, val oidField: String, val photos: Boolean)

/** A part of a map kept on the phone — ADR-402. [raw] is all of it but the files, as it is written down. */
data class Area(val raw: JSONObject, /** How many of its files are here, while they are fetched. */ val got: Int = raw.optInt("got"), val busy: Boolean = false) {
    val id: String get() = raw.getString("id")
    val who: String get() = raw.optString("who")
    val name: String get() = raw.optString("name")
    val map: MapItem get() = MapItem.of(raw.getJSONObject("map"))
    val extent: List<Double> get() = raw.getJSONArray("extent").let { a -> (0 until a.length()).map { a.getDouble(it) } }
    val zoom: Int get() = raw.optInt("zoom")
    val photos: Boolean get() = raw.optBoolean("photos")
    val files: Int get() = raw.optInt("files")
    val bytes: Long get() = raw.optLong("bytes")
    /** When the rows were read; zero while the area is not whole yet, which is when it cannot be opened. */
    val at: Long get() = raw.optLong("at")
    val whole: Boolean get() = at > 0
    /** Why it is not whole, or not as new as it could be. */
    val problem: String? get() = raw.optStringOrNull("problem")
    /** The person stopped it: it is not gone on with by itself. */
    val stopped: Boolean get() = raw.optBoolean("stopped")
    /** The map was changed in Studio after this was taken. */
    val changed: Boolean get() = raw.optBoolean("changed")
    /** The area this one is to take the place of. */
    val instead: String? get() = raw.optStringOrNull("instead")
    val layers: List<Kept> get() = raw.optJSONArray("layers").each { Kept(it.getString("id"), it.optString("title"), it.getString("url"), it.optString("where"), it.optString("oidField"), it.optBoolean("photos")) }
    fun covers(lon: Double, lat: Double): Boolean { val (x, y) = Areas.mercator(lon, lat); val e = extent; return x in e[0]..e[2] && y in e[1]..e[3] }
}

/**
 * The areas of maps on this phone — ADR-402 §5. An area is the map's page, its documents, the tiles of its basemap and the rows of its
 * layers, each under the address it is asked for by; opened, the page asks as it always does and is answered from here.
 */
class Areas(private val app: FieldApp, private val root: File) {
    private val all = MutableStateFlow<List<Area>>(emptyList())
    val list: StateFlow<List<Area>> get() = all
    private val work = java.util.concurrent.ConcurrentHashMap<String, Job>()
    private val turns = java.util.concurrent.ConcurrentHashMap<String, Mutex>()

    init { all.value = (root.listFiles() ?: emptyArray()).mapNotNull { d -> runCatching { Area(JSONObject(File(d, "area.json").readText())) }.getOrNull() ?: null.also { d.deleteRecursively() } }.sortedByDescending { it.raw.optLong("made") } }

    /** The person's own; another's are not shown to them. */
    fun mine(): List<Area> = all.value.filter { it.who == app.person }
    fun of(id: String?): Area? = all.value.firstOrNull { it.id == id }
    /** The area of a map to open where there is no connection: one that has the place, or the newest. */
    fun ofMap(map: String, place: Pair<Double, Double>? = null): Area? = mine().filter { it.whole && it.map.id == map }.let { a -> a.firstOrNull { place != null && it.covers(place.first, place.second) } ?: a.firstOrNull() }

    /** The forms that fill the layers of an area. */
    fun forms(): Set<String> = all.value.flatMap { a -> a.raw.optJSONArray("forms")?.strings().orEmpty() }.toSet()

    private fun dir(id: String) = File(root, id)
    private fun put(a: Area) = all.update { l -> l.map { if (it.id == a.id) a else it } }
    private fun save(a: Area) { put(a); File(dir(a.id), "area.json.new").let { it.writeText(a.raw.toString()); it.renameTo(File(dir(a.id), "area.json")) } }
    private inline fun change(id: String, how: JSONObject.() -> Unit) { of(id)?.let { a -> save(a.copy(raw = JSONObject(a.raw.toString()).apply(how))) } }

    /** Where the answer of an address is kept. */
    private fun file(area: String, url: String): File { val h = name(url); return File(dir(area), "f/${h.take(2)}/$h") }
    private fun rows(area: String, layer: String) = File(dir(area), "rows/" + name(layer) + ".json")

    /** What the page is answered with in the server's place; null for what is not here. */
    fun answer(area: Area, url: String): Pair<String, File>? {
        val path = url.substringBefore('?').substringBefore('#')
        if (path.startsWith(app.api.rowsPage(""))) { val l = java.net.URLDecoder.decode(path.removePrefix(app.api.rowsPage("")).removeSuffix(".json"), "UTF-8"); return rows(area.id, l).takeIf { it.exists() }?.let { "application/json" to it } }
        val f = file(area.id, url.substringBefore('#')); return if (f.exists()) typeOf(path) to f else null
    }
    /** What was kept under an address of an area, in the newest area that has it. */
    fun kept(url: String): File? = mine().firstNotNullOfOrNull { a -> file(a.id, url).takeIf { it.exists() } }
    /** Whether an area with photos has this layer: then a feature without any here has none. */
    fun photosOf(layer: String) = mine().any { a -> a.photos && a.whole && a.layers.any { it.url == layer && it.photos } }

    /** Begins an area from what the page says it needs. */
    fun take(map: MapItem, name: String, extent: JSONArray, zoom: Int, photos: Boolean, plan: JSONObject, forms: List<String>, instead: String?) {
        val id = java.util.UUID.randomUUID().toString().take(8); val d = dir(id).apply { mkdirs() }
        File(d, "files.txt").writeText(plan.getJSONArray("files").strings().joinToString("\n")); File(d, "tiles.txt").writeText(plan.getJSONArray("tiles").strings().joinToString("\n"))
        val raw = JSONObject().put("id", id).put("who", app.person).put("name", name).put("map", map.json()).put("extent", extent).put("zoom", zoom).put("photos", photos).put("made", System.currentTimeMillis())
            .put("files", plan.getJSONArray("files").length() + plan.getJSONArray("tiles").length()).put("layers", plan.getJSONArray("layers")).put("ground", plan.opt("ground")).put("forms", JSONArray(forms)).put("instead", instead)
        all.update { listOf(Area(raw)) + it }
        save(Area(raw)); go(id)
    }

    /** Not whole, and waiting for nothing but its turn or a connection; with [all] also those that were refused. */
    fun unfinished(all: Boolean = false) = mine().filter { !it.whole && !it.stopped && (all || it.problem == null || it.raw.optBoolean("away")) }
    private val line = Mutex()
    /** One area at a time: several at once would take the connection from each other, and none of them would be whole for long. */
    private fun run(id: String): Job = synchronized(work) { work[id]?.takeIf { it.isActive } ?: app.scope.launch { line.withLock { fetch(id) } }.also { work[id] = it } }
    private fun clean(id: String) = change(id) { remove("stopped"); remove("problem"); remove("away") }
    /** Goes on with an area that is not whole. The job beside it keeps the phone from ending the app meanwhile, and starts it again if it does. */
    fun go(id: String) { clean(id); run(id); LateService.areas(app) }
    /** Goes on with all that the person did not stop; true when nothing is left that a connection would fetch. */
    suspend fun goOn(all: Boolean = false): Boolean {
        val tried = HashSet<String>()
        while (true) { val now = unfinished(all).filter { tried.add(it.id) }; if (now.isEmpty()) break; now.forEach { if (it.problem != null) clean(it.id) }; now.map { run(it.id) }.joinAll() }
        return mine().none { !it.whole && !it.stopped && it.raw.optBoolean("away") }
    }
    fun stop(id: String) { work.remove(id)?.cancel(); change(id) { put("stopped", true); put("got", of(id)?.got ?: 0); remove("problem"); remove("away") }; of(id)?.let { put(it.copy(busy = false)) } }
    fun delete(id: String) { work.remove(id)?.cancel(); all.update { l -> l.filter { it.id != id } }; app.scope.launch(Dispatchers.IO) { turns.getOrPut(id) { Mutex() }.withLock { dir(id).deleteRecursively() } } }
    fun clear() { for (a in mine()) delete(a.id) }

    /** Everything of an area that is not here yet. What a lost connection cut off goes on where it was. */
    private suspend fun fetch(id: String) = turns.getOrPut(id) { Mutex() }.withLock {
        val a = of(id) ?: return@withLock
        put(a.copy(busy = true))
        try {
            withContext(Dispatchers.IO) {
                val urls = (File(dir(id), "files.txt").readLines() + File(dir(id), "tiles.txt").readLines()).filter { it.isNotEmpty() }
                val need = urls.filter { !file(id, it).exists() }; val got = AtomicInteger(urls.size - need.size); val next = AtomicInteger()
                coroutineScope { (1..6).map { async { while (true) {
                    val u = need.getOrNull(next.getAndIncrement()) ?: break
                    store(id, u, tile = u.endsWith(".pbf")); val n = got.incrementAndGet()
                    if (n % 10 == 0 || n == urls.size) all.update { l -> l.map { if (it.id == id) it.copy(got = maxOf(n, it.got), busy = true) else it } }
                } } }.awaitAll() }
                readRows(id)
            }
            val bytes = withContext(Dispatchers.IO) { dir(id).walkBottomUp().filter { it.isFile }.sumOf { room(it.length()) } }
            change(id) { put("bytes", bytes); put("at", System.currentTimeMillis()); remove("problem"); remove("away") }
            of(id)?.instead?.let { old -> delete(old); change(id) { remove("instead") } }
            of(id)?.let { AreaNotice.here(app, it) }
        } catch (e: Offline) { change(id) { put("problem", t("No connection. It goes on when there is one.")); put("away", true); put("got", of(id)?.got ?: 0) }; LateService.areas(app) }
        catch (e: Refused) { change(id) { put("problem", e.message); remove("away") } }
        catch (e: java.io.IOException) { change(id) { put("problem", t("There is not enough room on this phone.")); remove("away") } }
        finally { of(id)?.let { put(it.copy(busy = false)) } }
    }

    private suspend fun store(id: String, url: String, tile: Boolean) {
        var wait = 500L
        while (true) {
            val b = try { app.api.bytes(url) } catch (e: Refused) {
                // A tile with nothing in it is an answer too.
                if (tile && (e.code == 404 || e.code == 204)) ByteArray(0) else if (e.code in 500..599 && wait < 5_000) { delay(wait); wait *= 3; continue } else throw e
            }
            // A refusal may come as an answer: it is not what was asked for.
            if (b.size < 4_000 && typeOf(url.substringBefore('?').substringAfterLast('/')) == "application/json") runCatching { JSONObject(String(b)).optJSONObject("error") }.getOrNull()?.let { throw Refused(it.optString("message"), it.optInt("code")) }
            write(file(id, url), b); return
        }
    }
    private fun write(to: File, b: ByteArray) { to.parentFile?.mkdirs(); val part = File(to.path + ".part"); part.writeBytes(b); if (!part.renameTo(to)) { to.delete(); part.renameTo(to) } }

    /** The rows of an area's layers, and their photos where they were asked for. Each layer's take the place of the ones before when all of them are here. */
    private suspend fun readRows(id: String, only: Set<String>? = null) {
        val a = of(id) ?: return
        for (l in a.layers) {
            if (only != null && l.id !in only) continue
            val to = rows(id, l.id).apply { parentFile?.mkdirs() }; val part = File(to.path + ".part"); val oids = ArrayList<Long>()
            part.bufferedWriter().use { out ->
                var first = true; var from = 0
                while (true) {
                    val page = app.api.areaRows(l, a.extent, from); val features = page.optJSONArray("features") ?: JSONArray(); val more = page.optBoolean("exceededTransferLimit")
                    if (first) { page.remove("features"); page.remove("exceededTransferLimit"); out.write(page.put("objectIdFieldName", l.oidField).toString().dropLast(1) + ",\"features\":["); first = false }
                    for (i in 0 until features.length()) { if (from + i > 0) out.write(","); val f = features.getJSONObject(i); out.write(f.toString()); (f.optJSONObject("attributes")?.opt(l.oidField) as? Number)?.let { oids.add(it.toLong()) } }
                    from += features.length()
                    if (features.length() == 0 || !more || from >= MOST) break
                }
                out.write("]}")
            }
            if (!part.renameTo(to)) { to.delete(); part.renameTo(to) }
            if (a.photos && l.photos) for (some in oids.chunked(100)) for ((oid, infos) in app.api.photosOf(l.url, some)) {
                write(file(id, app.api.attachmentsUrl(l.url, oid)), JSONObject().put("attachmentInfos", infos).toString().toByteArray())
                for (p in FieldApi.attachmentsOf(app.api, l.url, oid, infos)) if (p.picture && !file(id, p.url).exists()) try { store(id, p.url, false) } catch (e: Refused) { /* deleted meanwhile */ }
            }
        }
    }

    /** The rows again, and the page with its documents, which may be newer than the area. The map's own document stays: a changed map needs its area taken again. */
    suspend fun refresh(id: String, only: Set<String>? = null) = turns.getOrPut(id) { Mutex() }.withLock {
        val a = of(id) ?: return@withLock
        if (!a.whole) return@withLock
        put(a.copy(busy = only == null))
        try {
            withContext(Dispatchers.IO) {
                if (only == null) {
                    val item = app.api.itemUrl(a.map.id); val was = file(id, item).takeIf { it.exists() }?.let { runCatching { JSONObject(it.readText()).optLong("modified") }.getOrNull() }
                    val now = JSONObject(String(app.api.bytes(item))).optLong("modified")
                    if (was != null && was != now) change(id) { put("changed", true) }
                    for (u in File(dir(id), "files.txt").readLines()) if (u.isNotEmpty() && !u.contains("/content/items/${a.map.id}")) store(id, u, false)
                }
                readRows(id, only)
            }
            change(id) { put("at", System.currentTimeMillis()); remove("problem") }
        } finally { of(id)?.let { put(it.copy(busy = false)) } }
    }

    /** What was sent changed these layers: the areas that have them read their rows again, so that the phone does not show what was before. */
    suspend fun sent(layers: Set<String>) { for (a in mine()) { val of = a.layers.filter { l -> layers.any { Collecting.sameLayer(it, l.url) } }.map { it.id }.toSet(); if (of.isNotEmpty() && a.whole) runCatching { refresh(a.id, of) }.onFailure { if (it is CancellationException) throw it } } }

    companion object {
        /** The most rows of one layer, as many as the map draws at once. */
        const val MOST = 50_000
        /** The most tiles of one area. */
        const val TILES = 20_000
        private const val HALF = 20037508.342789244
        fun mercator(lon: Double, lat: Double) = lon / 180 * HALF to Math.log(Math.tan((90 + lat.coerceIn(-89.9, 89.9)) * Math.PI / 360)) / Math.PI * HALF
        fun name(url: String): String = MessageDigest.getInstance("SHA-1").digest(url.toByteArray()).joinToString("") { "%02x".format(it) }
        /** What kind of thing an address of this server's answers with. */
        fun typeOf(path: String): String = when (path.substringAfterLast('/').substringAfterLast('.', "")) {
            "html" -> "text/html"; "js" -> "text/javascript"; "css" -> "text/css"; "pbf" -> "application/x-protobuf"; "svg" -> "image/svg+xml"; "png" -> "image/png"; "jpg", "jpeg" -> "image/jpeg"; "woff2" -> "font/woff2"; "woff" -> "font/woff"; else -> "application/json"
        }
        /** What a file takes of the phone: whole blocks, and one more for its entry. Most tiles are smaller than a block, and an area has thousands. */
        fun room(length: Long): Long = (length + BLOCK - 1) / BLOCK * BLOCK + BLOCK
        private const val BLOCK = 4096L
        /** The map's page and its libraries, which every area has. */
        const val PAGE = 5_000_000L
        fun size(bytes: Long): String = if (bytes < 1_000_000) t("less than 1 MB") else if (bytes < 1_000_000_000) t("{0} MB", bytes / 1_000_000) else t("{0} GB", java.text.DecimalFormat("0.0", java.text.DecimalFormatSymbols(java.util.Locale.getDefault())).format(bytes / 1e9))
    }
}

private fun JSONArray.strings(): List<String> = (0 until length()).map { getString(it) }
