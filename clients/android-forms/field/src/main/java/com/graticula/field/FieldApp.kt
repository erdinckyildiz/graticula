package com.graticula.field

import android.app.Application
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.net.Uri
import com.graticula.forms.FormsPortal
import com.graticula.forms.Store
import com.graticula.forms.optStringOrNull
import com.graticula.forms.toStrings
import com.graticula.mobile.Account
import com.graticula.mobile.HasNews
import com.graticula.mobile.News
import com.graticula.mobile.Offline
import com.graticula.mobile.Refused
import com.graticula.mobile.Words
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONObject

/** The server as this app asks it (ADR-398 §5). */
class FieldApi(account: Account) : FormsPortal(account, "graticula-field", REDIRECT, "GraticulaField/0.2.0 Android") {
    companion object {
        const val REDIRECT = "graticula-field://auth/"
        /** Rows asked for at a time. */
        const val PAGE = 2000
        fun attachmentsOf(api: FieldApi, layer: String, oid: Long, infos: org.json.JSONArray) = (0 until infos.length()).map { infos.getJSONObject(it) }.map { Attachment(it.getLong("id"), it.optString("name"), it.optString("contentType"), "${api.absolute(layer)}/$oid/attachments/${it.getLong("id")}") }
    }

    suspend fun me(): JSONObject = get("$portal/field/me")
    suspend fun send(body: JSONObject): JSONObject = postJson("$portal/field/fixes", body)
    fun page(): Uri = Uri.parse("$portal/studio/field.html")

    /** The page that draws a web map, in the app's own WebView (ADR-399 §5.1). */
    fun mapPage(): String = "$portal/studio/field-map.html"
    suspend fun token(): String? = fresh()

    /** The web maps the person may open, but for those whose author kept them out of field apps, as ArcGIS's *Use in Field Maps* does. */
    suspend fun maps(): List<MapItem> {
        val a = get("$portal/sharing/rest/search?" + form("q" to "type:\"Web Map\"", "num" to "100", "sortField" to "modified", "sortOrder" to "desc", "f" to "json")).getJSONArray("results")
        return (0 until a.length()).map { a.getJSONObject(it) }
            .filter { o -> o.optString("type") == "Web Map" && o.optJSONArray("typeKeywords").toStrings().none { it == "CollectorDisabled" || it == "FieldMapsDisabled" } }.map(MapItem::of)
    }

    // ------------------------------------------------------------------------------------------------ tasks (ADR-401)

    /** What waits for the person: their steps of workflows, and the tasks of the maps that have them. [left] names the maps that could not be read. */
    suspend fun tasks(me: String, left: MutableList<String> = ArrayList()): List<Task> = kotlinx.coroutines.coroutineScope {
        val jobs = async { rows("$portal/content/workflows/work?full=true", "jobs").flatMap { if (it.has("job")) Tasks.ofJob(it) else emptyList() } }
        val maps = rows("$portal/sharing/rest/search?" + form("q" to "type:\"Web Map\" AND typekeywords:\"Tasks\"", "num" to "100", "f" to "json"), "results").filter { o -> o.optJSONArray("typeKeywords").toStrings().any { it == "Tasks" } }.map(MapItem::of)
        val rows = maps.map { m -> async { try { mapTasks(m, me) } catch (e: Refused) { if (e.code in listOf(401, 498, 499)) throw e; synchronized(left) { left.add(m.title) }; emptyList() } catch (e: org.json.JSONException) { synchronized(left) { left.add(m.title) }; emptyList() } } }
        Tasks.once(jobs.await() + rows.flatMap { it.await() })
    }

    /** A list of an answer; none where this server has no such thing, or the person no right to it. */
    private suspend fun rows(url: String, name: String): List<JSONObject> = try { get(url).optJSONArray(name).let { a -> if (a == null) emptyList() else (0 until a.length()).map { a.getJSONObject(it) } } } catch (e: Refused) { if (e.code == 404 || e.code == 403) emptyList() else throw e }

    private suspend fun mapTasks(map: MapItem, me: String): List<Task> {
        val item = "$portal/sharing/rest/content/items/${map.id}"
        val said = try { get("$item/resources/tasks-configuration.json") } catch (e: Refused) { if (e.code == 404 || e.code == 400) return emptyList() else throw e }
        val op = operational(get("$item/data?f=json").optJSONArray("operationalLayers")).firstOrNull { it.optString("id") == said.optString("layerId") } ?: return emptyList()
        val url = op.optString("url").trimEnd('/').let { if (it.endsWith("FeatureServer", true)) "$it/${op.optInt("layerId")}" else it }
        // Another server's layer is not read with this organisation's sign-in.
        if (url.isEmpty() || !own(absolute(url))) return emptyList()
        val layer = Tasks.layer(map, said, op, url, get(absolute(url) + "?f=json")) ?: return emptyList()
        val a = post(absolute(url) + "/query", form("f" to "json", "where" to layer.query(me), "outFields" to "*", "returnGeometry" to "true", "outSR" to "4326", "resultRecordCount" to "500")).optJSONArray("features") ?: return emptyList()
        return (0 until a.length()).mapNotNull { Tasks.ofRow(layer, a.getJSONObject(it), me) }
    }

    private fun operational(a: org.json.JSONArray?): List<JSONObject> = if (a == null) emptyList() else (0 until a.length()).map { a.getJSONObject(it) }.flatMap { listOf(it) + operational(it.optJSONArray("layers")) }

    private fun job(task: JSONObject) = "$portal/content/workflows/${task.getString("item")}/jobs/${task.getString("id")}"

    /** Takes a step that several may do, or gives it back. */
    suspend fun move(t: Task, move: String) = said { postJson("${job(t.raw)}/steps/${t.raw.getString("step")}/$move", JSONObject()) }

    /** Words the server says of a step, in the person's language where the app knows them. */
    private suspend fun <T> said(ask: suspend () -> T): T = try { ask() } catch (e: Refused) { throw Refused(Regex("^(.+) has taken this step\\.$").find(e.message ?: "")?.let { t("{0} has taken this step.", it.groupValues[1]) } ?: t(e.message ?: ""), e.code) }

    /**
     * A step done on the phone, sent: what was entered, then the photos, the comment, and that it is done. Each part that arrived is
     * remembered, so that one cut off goes on from there; and a job that is no longer at the step is not written to.
     */
    suspend fun sendStep(record: JSONObject, save: () -> Unit) = said {
        val task = record.getJSONObject("task"); val url = job(task); val me = account.username ?: ""
        val attached = record.optJSONObject("attached") ?: JSONObject().also { record.put("attached", it) }
        fun step(j: JSONObject) = j.optJSONArray("at").let { a -> if (a == null) null else (0 until a.length()).map { a.getJSONObject(it) }.firstOrNull { it.optString("step") == task.getString("step") && it.optString("state") == "active" } }
        fun over(j: JSONObject) = Tasks.done(j, task.optString("name"), me, task.optLong("since"))
        val job = get(url); val at = step(job)
        if (at == null || at.optLong("since") != task.optLong("since", at.optLong("since"))) { if (over(job)) return@said; throw Refused("The job is no longer at that step: somebody may have finished it.", 409) }
        if (job.optString("status") == "held") throw Refused("The job is on hold: resume it first.", 409)
        if (!at.optBoolean("does")) throw Refused(if (at.isNull("taken")) "This step is not yours to do." else at.getString("taken") + " has taken this step.", 403)
        val fields = task.optJSONObject("fields")
        if ((fields?.length() ?: 0) > 0 || task.has("location")) postJson(url, JSONObject().put("fields", fields).put("location", task.opt("location")))
        val files = record.optJSONArray("attachments") ?: org.json.JSONArray()
        val there = job.optJSONArray("files").let { a -> if (a == null) emptySet() else (0 until a.length()).map { a.getJSONObject(it).optString("name") }.toSet() }
        for (i in 0 until files.length()) {
            val f = files.getJSONObject(i); val name = Tasks.fileName(f)
            if (attached.has(name) || name in there) continue
            upload("$url/files", null, java.io.File(f.getString("path")), name, f.getString("type"), "file"); attached.put(name, true); save()
        }
        task.optStringOrNull("comment")?.let { if (!attached.has("comment")) { postJson("$url/comments", JSONObject().put("text", it)); attached.put("comment", true); save() } }
        try { postJson("$url/steps/${task.getString("step")}/finish", JSONObject().put("answer", task.opt("answer"))) } catch (e: Refused) { if (e.code != 409 || !over(get(url))) throw e }
    }

    suspend fun thumbnail(item: MapItem): ByteArray? = item.thumbnail?.let { bytes("$portal/sharing/rest/content/items/${item.id}/info/" + it.split('/').joinToString("/") { p -> enc(p).replace("+", "%20") }) }

    data class Attachment(val id: Long, val name: String, val type: String, val url: String) { val picture get() = type.startsWith("image/") }
    // ------------------------------------------------------------------------------- areas on the phone (ADR-402)

    /** Where the map's page finds the rows of an area: answered by the app itself, never by the server. */
    fun rowsPage(layer: String) = "$portal/studio/field-area/$layer"
    /** A map's item as the page asks for it. */
    fun itemUrl(id: String) = "$portal/sharing/rest/content/items/$id?f=json"
    suspend fun areaRows(l: Kept, extent: List<Double>, from: Int): JSONObject = post(absolute(l.url) + "/query", form("f" to "json", "where" to l.where.ifBlank { "1=1" }, "geometry" to extent.joinToString(","), "geometryType" to "esriGeometryEnvelope", "inSR" to "3857", "spatialRel" to "esriSpatialRelIntersects",
        "outFields" to "*", "returnGeometry" to "true", "outSR" to "3857", "orderByFields" to l.oidField, "resultOffset" to "$from", "resultRecordCount" to "$PAGE"))
    fun attachmentsUrl(layer: String, oid: Long) = "${absolute(layer)}/$oid/attachments?f=json"
    /** The files of several features, by feature. */
    suspend fun photosOf(layer: String, oids: List<Long>): Map<Long, org.json.JSONArray> = post(absolute(layer) + "/queryAttachments", form("f" to "json", "objectIds" to oids.joinToString(","))).optJSONArray("attachmentGroups").let { a -> if (a == null) emptyMap() else (0 until a.length()).map { a.getJSONObject(it) }.associate { it.getLong("parentObjectId") to (it.optJSONArray("attachmentInfos") ?: org.json.JSONArray()) } }
    /** The basemaps of the organisation's gallery that are made of this server's own vector tiles alone: no other can be taken. */
    suspend fun grounds(): List<Ground> {
        val self = get("$portal/sharing/rest/portals/self?f=json"); val rest = "$portal/sharing/rest"
        val asked = self.optStringOrNull("vectorBasemapGalleryGroupQuery") ?: self.optStringOrNull("basemapGalleryGroupQuery") ?: return emptyList()
        fun rows(o: JSONObject) = o.optJSONArray("results").let { a -> if (a == null) emptyList() else (0 until a.length()).map { a.getJSONObject(it) } }
        val group = rows(get("$rest/community/groups?" + form("q" to asked, "num" to "1", "f" to "json"))).firstOrNull()?.optString("id") ?: return emptyList()
        return rows(get("$rest/content/groups/$group/search?" + form("q" to "type:\"Web Map\"", "num" to "100", "f" to "json"))).mapNotNull { m ->
            val layers = runCatching { get("$rest/content/items/${m.getString("id")}/data?f=json") }.getOrNull()?.optJSONObject("baseMap")?.optJSONArray("baseMapLayers")
            if (layers == null || layers.length() == 0 || !(0 until layers.length()).all { i -> layers.getJSONObject(i).let { l -> l.optString("layerType") == "VectorTileLayer" && own(absolute(l.optString("url").ifEmpty { l.optString("styleUrl") })) } }) null
            else Ground(m.optString("title"), layers)
        }
    }

    /** What was added to a job so far. Its type is what its name says. */
    fun files(t: Task): List<Attachment> = t.raw.optJSONArray("files").let { a -> if (a == null || !t.job) emptyList() else (0 until a.length()).map { a.getJSONObject(it) }.map { Attachment(0, it.optString("name"), java.net.URLConnection.guessContentTypeFromName(it.optString("name")) ?: "application/octet-stream", "${job(t.raw)}/files/${it.getString("id")}") } }
    suspend fun attachments(layer: String, oid: Long): List<Attachment> {
        return attachmentsOf(this, layer, oid, get(attachmentsUrl(layer, oid)).optJSONArray("attachmentInfos") ?: return emptyList())
    }
}

/** A basemap of the organisation that may be taken: its name, and its layers as the map's document has them. */
class Ground(val title: String, val layers: org.json.JSONArray)

data class MapItem(val id: String, val title: String, val owner: String, val snippet: String?, val thumbnail: String?, /** Whether it may be kept on a phone, as ArcGIS's *Offline* says of a map. */ val offline: Boolean = true, val url: String = "") {
    fun json(): JSONObject = JSONObject().put("id", id).put("title", title).put("owner", owner).put("snippet", snippet).put("thumbnail", thumbnail).put("offline", offline)
    companion object { fun of(o: JSONObject) = MapItem(o.getString("id"), o.optString("title"), o.optString("owner"), o.optStringOrNull("snippet"), o.optStringOrNull("thumbnail"), if (o.has("offline")) o.optBoolean("offline") else o.optJSONArray("typeKeywords").toStrings().none { it == "OfflineDisabled" }, o.optString("url")) }
}

/** What the server said of the person: whether they may share, who sees them, for how long it is kept. */
data class About(val enabled: Boolean, val mayShare: Boolean, val seenBy: List<String>, val days: Int, val seconds: Int, val sees: Boolean) {
    companion object {
        fun of(o: JSONObject) = About(
            o.optBoolean("enabled"), o.optBoolean("mayShare"),
            o.optJSONArray("seenBy")?.let { a -> (0 until a.length()).map { a.getJSONObject(it) }.map { if (it.isNull("fullName")) it.optString("name") else it.optString("fullName") } } ?: emptyList(),
            o.optInt("days", 30), o.optInt("seconds", 30), (o.optJSONArray("views")?.length() ?: 0) > 0,
        )
    }
}

/** What the screen and the notification say. */
data class Sharing(
    val on: Boolean = false, val since: Long = 0, val last: Fix? = null, val waiting: Int = 0, val sentAt: Long = 0,
    /** Why what waits is not sent, in words; null while nothing is wrong. */
    val trouble: String? = null,
    /** No connection is how the field is, and not something that went wrong. */
    val offline: Boolean = false,
    /** When sharing ended without the person ending it. */
    val interrupted: Long = 0, val clockWrong: Boolean = false, val signInEnded: Boolean = false, val about: About? = null,
)

/**
 * The one place that knows whether the person is sharing — ADR-398 §5.2. The service collects, this keeps and sends; both outlive the
 * screen, and what matters is written down, because Android may end the app at any time.
 */
class FieldApp : Application(), HasNews {
    lateinit var account: Account
    lateinit var api: FieldApi
    override lateinit var news: News
    lateinit var queue: FixQueue
    lateinit var store: Store
    lateinit var areas: Areas
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val sending = Mutex()
    private val prefs by lazy { getSharedPreferences("sharing", Context.MODE_PRIVATE) }
    private val now = MutableStateFlow(Sharing())
    val state: StateFlow<Sharing> get() = now

    override fun onCreate() {
        super.onCreate()
        // The filler's words and the app's own, the app's first.
        Words.app = Strings.languages.mapValues { (l, words) -> com.graticula.forms.Strings.languages[l].orEmpty() + words }
        account = Account(this)
        api = FieldApi(account)
        news = FieldNews(this, account, api)
        queue = StoredQueue(this)
        store = Store(this)
        areas = Areas(this, java.io.File(filesDir, "areas"))
        // Sharing that was on when the app was ended is over: it is never started again by itself.
        val cut = prefs.getBoolean("on", false)
        if (cut) prefs.edit().putBoolean("on", false).putLong("interrupted", prefs.getLong("alive", 0)).putLong("stopped", prefs.getLong("alive", 0)).putBoolean("tell", true).apply()
        now.value = Sharing(
            since = prefs.getLong("since", 0), waiting = queue.count(), sentAt = prefs.getLong("sentAt", 0), interrupted = prefs.getLong("interrupted", 0),
            about = prefs.getString("about", null)?.let { runCatching { About.of(JSONObject(it)) }.getOrNull() },
        )
        if (prefs.getBoolean("tell", false)) LateService.ask(this)
        if (waiting().isNotEmpty()) LateService.ask(this, LateService.COLLECTED)
        // What the end of the app cut off goes on. Unless it is the job itself that started the app: asking again would end it.
        if (areas.unfinished().isNotEmpty() && !LateService.pending(this)) LateService.areas(this)
        net.value = connected()
        getSystemService(android.net.ConnectivityManager::class.java).registerDefaultNetworkCallback(object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) { net.value = true; if (areas.unfinished().isNotEmpty()) scope.launch { areas.goOn() } }
            override fun onLost(network: android.net.Network) { net.value = false }
        })
    }

    private val net = MutableStateFlow(true)
    /** Whether the phone has a network, as it changes. */
    val online: StateFlow<Boolean> get() = net
    /** Whether the app is in front of the person. */
    @Volatile var looked = false

    /** Whether the phone has a network at all: what an area is for is when it has none. */
    fun connected(): Boolean = getSystemService(android.net.ConnectivityManager::class.java).let { it.getNetworkCapabilities(it.activeNetwork)?.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_INTERNET) == true }

    /** A map to open: from the phone where there is no connection and an area of it is here. */
    fun opening(item: MapItem, draft: String? = null, task: Task? = null) = OpenMap(item, draft, task, if (connected()) null else areas.ofMap(item.id, task?.place)?.id)

    /** The files of a feature as an area keeps them; null where no area knows. */
    fun keptFiles(layer: String, oid: Long): List<FieldApi.Attachment>? = areas.kept(api.attachmentsUrl(layer, oid))?.let { f -> FieldApi.attachmentsOf(api, layer, oid, JSONObject(f.readText()).getJSONArray("attachmentInfos")) } ?: emptyList<FieldApi.Attachment>().takeIf { areas.photosOf(layer) }

    val who get() = "${account.portal}|${account.username}"

    // --------------------------------------------------------------------------------------- what was collected (ADR-399 §5.4)

    /** Whose what is collected is. A sign-in that ended has not made it somebody else's: it stays theirs until they sign out or another signs in. */
    val person: String get() = if (account.signedIn && account.username != null) who.also { if (prefs.getString("person", null) != it) prefs.edit().putString("person", it).apply() } else prefs.getString("person", null) ?: who

    private val delivering = Mutex()
    private val count = MutableStateFlow(0)
    /** Changes whenever what was collected does, so that a screen reads it again. */
    val collected: StateFlow<Int> get() = count
    fun collectedChanged() = count.update { it + 1 }

    /** What this person collected and has not been sent; another's stays for them. */
    fun waiting() = store.outbox().filter { it.json.optString("who") == person }

    fun drafts() = store.drafts().filter { it.json.optString("who") == person }

    /** What is open in a form is not sent under it. */
    private val open = java.util.Collections.synchronizedSet(HashSet<String>())
    private fun held(k: Store.Kept) = k.file.nameWithoutExtension in open || store.revised(k)
    /** Holds back what waits under this name while it is changed; false while something is being sent, which could be it. */
    fun hold(name: String): Boolean { if (!delivering.tryLock()) return false; try { open.add(name) } finally { delivering.unlock() }; return true }
    /** The form is closed: what it held back goes on its way. */
    fun release() { open.clear(); if (waiting().any { !held(it) && it.message.isEmpty() }) scope.launch { deliverAll() }; collectedChanged() }

    /** Never sent without the person's name: a layer open to everyone would take it from nobody. */
    private suspend fun deliver(k: Store.Kept) { if (!account.signedIn) throw Refused(t("Your sign-in has ended. Sign in again."), 498); if (k.json.optJSONObject("task")?.optString("kind") == "job") api.sendStep(k.json) { store.save(k) } else api.send(k.json) { store.save(k) }; if (k.json.has("task")) sent = true; touched(k) }
    /** The layers that what was sent went to, whose areas on this phone are read again. */
    private val changed = java.util.Collections.synchronizedSet(HashSet<String>())
    private fun touched(k: Store.Kept) { k.json.optJSONArray("layers")?.let { a -> for (i in 0 until a.length()) a.optJSONObject(i)?.optString("url")?.takeIf { it.isNotEmpty() }?.let(changed::add) }; val of = changed.toSet(); changed.removeAll(of); if (of.isNotEmpty() && areas.mine().isNotEmpty()) scope.launch { areas.sent(of) } }
    private fun ended(e: Refused) = e.code == 498 || e.code == 499 || e.code == 401 || !account.signedIn

    /** Sends one that was just kept. Without a connection or a sign-in it waits, and [Offline] says so. */
    suspend fun sendKept(k: Store.Kept) = delivering.withLock {
        try {
            // Sent meanwhile by the phone's own turn, or partly: gone on from there, and never twice.
            val now = runCatching { JSONObject(k.file.readText()) }.getOrNull() ?: return@withLock
            k.json.put("done", now.optJSONObject("done")).put("attached", now.optJSONObject("attached"))
            deliver(k)
        } catch (e: Offline) { LateService.ask(this, LateService.COLLECTED); throw e }
        catch (e: Refused) { if (ended(e)) throw Offline(t("Your sign-in has ended. Sign in again.")) else throw e }
        finally { collectedChanged() }
    }

    /** Sends what waits, oldest first. What the server refused is tried again only when the person asks ([all]). True when nothing is left that a connection would send. */
    suspend fun deliverAll(all: Boolean = false): Boolean = delivering.withLock {
        try {
            for (k in waiting().sortedBy { it.created }.filter { all || it.message.isEmpty() }) {
                if (held(k)) continue
                try { deliver(k); store.markSent(k) }
                catch (e: Refused) { if (ended(e)) return@withLock true; store.markFailed(k, e.message ?: "") }
                collectedChanged()
            }
            true
        } catch (e: Offline) { LateService.ask(this, LateService.COLLECTED); false }
        finally { if (sent) scope.launch { tasksAfterSending() }; collectedChanged() }
    }

    // --------------------------------------------------------------------------------------------------- tasks (ADR-401)

    /** What waited for the person when the server was last asked, and when that was. */
    data class Waiting(val all: List<Task> = emptyList(), val at: Long = 0, /** The maps whose tasks could not be read. */ val left: List<String> = emptyList())
    private val tasksFile by lazy { java.io.File(filesDir, "tasks.json") }
    private val tasksNow by lazy { MutableStateFlow(readTasks()) }
    val tasks: StateFlow<Waiting> get() = tasksNow
    private val asking = Mutex()
    /** Whether a task was sent since the list was read: then it is read again. */
    @Volatile private var sent = false

    private fun readTasks(): Waiting = runCatching { JSONObject(tasksFile.readText()).let { o -> if (o.optString("who") != person) Waiting() else Waiting(o.getJSONArray("all").let { a -> (0 until a.length()).map { Task(a.getJSONObject(it)) } }, o.optLong("at")) } }.getOrDefault(Waiting())

    /** Asks for the tasks again. What is there stays when they cannot be read. */
    suspend fun refreshTasks() = asking.withLock {
        val me = account.username ?: return@withLock
        if (!account.signedIn) throw Refused(t("Your sign-in has ended. Sign in again."), 498)
        val left = ArrayList<String>(); val whose = person
        sent = false
        val all = withContext(Dispatchers.IO) { api.tasks(me, left) }
        if (person != whose) return@withLock
        val now = Waiting(all, System.currentTimeMillis(), left)
        withContext(Dispatchers.IO) { tasksFile.writeText(JSONObject().put("who", whose).put("at", now.at).put("all", org.json.JSONArray(all.map { it.raw })).toString()) }
        tasksNow.value = now
    }

    /** The tasks as they are once what waits here is sent. */
    fun tasksNow(): List<Task> = Tasks.overlaid(tasks.value.all, waiting().map { it.json })

    /** What was sent changed them. */
    suspend fun tasksAfterSending() { if (sent) runCatching { refreshTasks() } }

    /** The map that was last open, to show a place on where the task names none. */
    var lastMap: MapItem?
        get() = prefs.getString("lastMap", null)?.let { runCatching { MapItem.of(JSONObject(it)) }.getOrNull() }
        set(v) { prefs.edit().putString("lastMap", v?.json()?.toString()).apply() }

    private val mapsFile by lazy { java.io.File(filesDir, "maps.json") }

    /** The corners that are being placed, while they are. */
    private val sketchFile by lazy { java.io.File(filesDir, "sketch.json") }
    var sketch: JSONObject?
        get() = runCatching { JSONObject(sketchFile.readText()) }.getOrNull()
        set(v) { if (v == null) sketchFile.delete() else sketchFile.writeText(v.toString()) }
    fun keepMaps(list: List<MapItem>) = mapsFile.writeText(org.json.JSONArray(list.map { it.json() }).toString())
    fun keptMaps(): List<MapItem> = runCatching { org.json.JSONArray(mapsFile.readText()).let { a -> (0 until a.length()).map { MapItem.of(a.getJSONObject(it)) } } }.getOrDefault(emptyList())

    /** Asks the server about the person again; what it last said stays when there is no connection. */
    suspend fun refresh() {
        val o = api.me()
        prefs.edit().putString("about", o.toString()).apply()
        now.update { it.copy(about = About.of(o), signInEnded = false) }
    }

    fun started() {
        // What an earlier person left on this phone is not sent as this one's.
        if (prefs.getString("who", null) != who) queue.clear()
        val at = System.currentTimeMillis()
        prefs.edit().putString("who", who).putBoolean("on", true).putLong("since", at).putLong("alive", at).putBoolean("tell", false).remove("interrupted").apply()
        LateService.cancel(this)
        now.update { it.copy(on = true, since = at, last = null, waiting = queue.count(), trouble = null, interrupted = 0, clockWrong = false) }
    }

    fun stopped() {
        if (!now.value.on) return
        val at = System.currentTimeMillis()
        prefs.edit().putBoolean("on", false).putLong("stopped", at).putBoolean("tell", true).apply()
        now.update { it.copy(on = false, trouble = null) }
        LateService.ask(this)
        scope.launch { send() }
    }

    fun keep(fix: Fix) {
        if (!now.value.on) return
        prefs.edit().putLong("alive", System.currentTimeMillis()).apply()
        if (!Thin.keep(now.value.last, fix)) return
        queue.add(fix)
        now.update { it.copy(last = fix, waiting = queue.count()) }
    }

    /** Sends what waits and whether the person is sharing. True when nothing is left to do. */
    suspend fun send(): Boolean = sending.withLock {
        withContext(Dispatchers.IO) {
            val on = now.value.on
            if (!on && !prefs.getBoolean("tell", false)) return@withContext true
            if (prefs.getString("who", null) != who) {
                // Somebody else signed in meanwhile: what is here is not theirs to send, nor theirs to go on with.
                if (account.signedIn) { queue.clear(); prefs.edit().putBoolean("on", false).apply(); told(); now.update { it.copy(on = false, waiting = 0) } }
                return@withContext true
            }
            try {
                val sent = drain(queue, on, prefs.getLong(if (on) "since" else "stopped", 0), post = api::send)
                val at = System.currentTimeMillis()
                prefs.edit().putLong("sentAt", at).putLong("alive", at).apply()
                // The connection is there and the phone awake: what is new is asked for with the positions.
                if (on && at - prefs.getLong("lookedAt", 0) > 5 * 60_000) { prefs.edit().putLong("lookedAt", at).apply(); scope.launch { news.look() } }
                // Stopped while this was on its way: that is still to be told.
                if (!on && !now.value.on) told()
                now.update { it.copy(waiting = queue.count(), sentAt = at, trouble = null, clockWrong = sent.ahead > 0, signInEnded = false, about = it.about?.copy(seconds = sent.seconds)) }
                true
            } catch (e: Offline) {
                now.update { it.copy(waiting = queue.count(), offline = true, trouble = t("No connection. Positions wait on this phone.")) }
                false
            } catch (e: Refused) {
                now.update { it.copy(offline = false) }
                when {
                    e.code == 401 || e.code == 498 || !account.signedIn ->
                        now.update { it.copy(waiting = queue.count(), signInEnded = true, trouble = t("Your sign-in has ended. Positions wait on this phone until you sign in again.")) }
                    // Nobody is to see them, so they are not kept here either.
                    e.code == 403 -> { queue.clear(); prefs.edit().putBoolean("on", false).apply(); told()
                        now.update { it.copy(on = false, waiting = 0, trouble = t(e.message ?: "")) }
                        // What was true of the person is no longer: the screen then says why itself, and offers no start. Not in the service's
                        // own scope, which ends with it.
                        scope.launch { runCatching { refresh(); if (now.value.about?.mayShare == false) now.update { it.copy(trouble = null) } } }
                    }
                    else -> now.update { it.copy(waiting = queue.count(), trouble = e.message) }
                }
                false
            }
        }
    }

    private fun told() { prefs.edit().putBoolean("tell", false).apply(); LateService.cancel(this) }

    /** The person leaves: what waits is sent if it can be, and nothing of theirs stays. */
    suspend fun signOut() {
        stopped()
        send()
        news.end()
        queue.clear()
        prefs.edit().clear().apply()
        LateService.cancel(this)
        areas.clear(); mapsFile.delete(); tasksFile.delete(); tasksNow.value = Waiting(); store.keepList(emptyList()); java.io.File(cacheDir, "seen").deleteRecursively()
        account.signOut()
        now.value = Sharing()
    }

    fun seen() { prefs.edit().remove("interrupted").apply(); now.update { it.copy(interrupted = 0) } }
}

/** A notification about a task opens it in the app; any other opens its page. */
class FieldNews(private val context: Context, account: Account, api: FieldApi) : News(context, account, api) {
    override fun open(from: android.app.Activity, kind: String, link: String) {
        if (!Tasks.concerns(link)) return super.open(from, kind, link)
        from.startActivity(android.content.Intent(context, MainActivity::class.java).putExtra("task", link).addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK))
    }
}

/** Sends, once there is a connection, what was on the phone when sharing ended, and that it ended; and, as its other job, what was collected. */
class LateService : JobService() {
    private val work = java.util.concurrent.ConcurrentHashMap<Int, Job>()

    override fun onStartJob(params: JobParameters): Boolean {
        val app = application as FieldApp
        if (params.jobId == AREAS) { going = true; if (android.os.Build.VERSION.SDK_INT >= 34) setNotification(params, AreaNotice.ID, AreaNotice.going(app), JOB_END_NOTIFICATION_POLICY_REMOVE) else AreaNotice.show(app) }
        work[params.jobId] = app.scope.launch { val done = when (params.jobId) { COLLECTED -> app.deliverAll(); AREAS -> areas(app); else -> app.send() }; if (params.jobId == AREAS) going = false; jobFinished(params, !done) }
        return true
    }

    private suspend fun areas(app: FieldApp): Boolean {
        val telling = app.scope.launch { app.areas.list.map { AreaNotice.of(app)?.let { a -> Triple(a.id, percent(a), a.problem) } }.distinctUntilChanged().collect { if (it != null) { AreaNotice.show(app); delay(500) } } }
        try { return app.areas.goOn() } finally { withContext(NonCancellable) { telling.cancelAndJoin() }; AreaNotice.end(app) }
    }

    /** Ended by the person from the phone's own list of what runs: then it does not begin again by itself. */
    override fun onStopJob(params: JobParameters): Boolean {
        work.remove(params.jobId)?.cancel()
        if (params.jobId != AREAS) return true
        going = false
        if (android.os.Build.VERSION.SDK_INT < 31 || params.stopReason != JobParameters.STOP_REASON_USER) return true
        (application as FieldApp).areas.let { a -> a.unfinished().forEach { a.stop(it.id) } }
        return false
    }

    companion object {
        const val SHARED = 1
        const val COLLECTED = 2
        const val AREAS = 3
        private fun jobs(c: Context) = c.getSystemService(JobScheduler::class.java)
        fun ask(c: Context, id: Int = SHARED) { jobs(c).schedule(JobInfo.Builder(id, ComponentName(c, LateService::class.java)).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).build()) }
        fun cancel(c: Context) = jobs(c).cancel(SHARED)
        @Volatile private var going = false
        fun pending(c: Context) = jobs(c).getPendingJob(AREAS) != null
        /** The job beside the areas that are fetched. Asked for by the person, where Android knows such a thing: it is then not put off, nor ended after some minutes. */
        fun areas(c: Context) {
            if (going) return
            fun job(asked: Boolean) = JobInfo.Builder(AREAS, ComponentName(c, LateService::class.java)).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).setBackoffCriteria(10_000, JobInfo.BACKOFF_POLICY_LINEAR).apply { if (asked) setUserInitiated(true) }.build()
            // Not while the app is out of sight: then it is a job as any other.
            if (android.os.Build.VERSION.SDK_INT >= 34 && runCatching { jobs(c).schedule(job(true)) }.getOrNull() == JobScheduler.RESULT_SUCCESS) return
            jobs(c).schedule(job(false))
        }
    }
}
