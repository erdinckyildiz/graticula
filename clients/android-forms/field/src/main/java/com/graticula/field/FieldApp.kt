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
    companion object { const val REDIRECT = "graticula-field://auth/" }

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

    suspend fun thumbnail(item: MapItem): ByteArray? = item.thumbnail?.let { bytes("$portal/sharing/rest/content/items/${item.id}/info/" + it.split('/').joinToString("/") { p -> enc(p).replace("+", "%20") }) }

    data class Attachment(val id: Long, val name: String, val type: String, val url: String) { val picture get() = type.startsWith("image/") }
    suspend fun attachments(layer: String, oid: Long): List<Attachment> {
        val a = get("${absolute(layer)}/$oid/attachments?f=json").optJSONArray("attachmentInfos") ?: return emptyList()
        return (0 until a.length()).map { a.getJSONObject(it) }.map { Attachment(it.getLong("id"), it.optString("name"), it.optString("contentType"), "${absolute(layer)}/$oid/attachments/${it.getLong("id")}") }
    }
}

data class MapItem(val id: String, val title: String, val owner: String, val snippet: String?, val thumbnail: String?) {
    fun json(): JSONObject = JSONObject().put("id", id).put("title", title).put("owner", owner).put("snippet", snippet).put("thumbnail", thumbnail)
    companion object { fun of(o: JSONObject) = MapItem(o.getString("id"), o.optString("title"), o.optString("owner"), o.optStringOrNull("snippet"), o.optStringOrNull("thumbnail")) }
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
        news = News(this, account, api)
        queue = StoredQueue(this)
        store = Store(this)
        // Sharing that was on when the app was ended is over: it is never started again by itself.
        val cut = prefs.getBoolean("on", false)
        if (cut) prefs.edit().putBoolean("on", false).putLong("interrupted", prefs.getLong("alive", 0)).putLong("stopped", prefs.getLong("alive", 0)).putBoolean("tell", true).apply()
        now.value = Sharing(
            since = prefs.getLong("since", 0), waiting = queue.count(), sentAt = prefs.getLong("sentAt", 0), interrupted = prefs.getLong("interrupted", 0),
            about = prefs.getString("about", null)?.let { runCatching { About.of(JSONObject(it)) }.getOrNull() },
        )
        if (prefs.getBoolean("tell", false)) LateService.ask(this)
        if (waiting().isNotEmpty()) LateService.ask(this, LateService.COLLECTED)
    }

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
    private suspend fun deliver(k: Store.Kept) { if (!account.signedIn) throw Refused(t("Your sign-in has ended. Sign in again."), 498); api.send(k.json) { store.save(k) } }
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
        finally { collectedChanged() }
    }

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
        mapsFile.delete(); store.keepList(emptyList()); java.io.File(cacheDir, "seen").deleteRecursively()
        account.signOut()
        now.value = Sharing()
    }

    fun seen() { prefs.edit().remove("interrupted").apply(); now.update { it.copy(interrupted = 0) } }
}

/** Sends, once there is a connection, what was on the phone when sharing ended, and that it ended; and, as its other job, what was collected. */
class LateService : JobService() {
    private var work: Job? = null

    override fun onStartJob(params: JobParameters): Boolean {
        val app = application as FieldApp
        work = app.scope.launch { val done = if (params.jobId == COLLECTED) app.deliverAll() else app.send(); jobFinished(params, !done) }
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean { work?.cancel(); return true }

    companion object {
        const val SHARED = 1
        const val COLLECTED = 2
        private fun jobs(c: Context) = c.getSystemService(JobScheduler::class.java)
        fun ask(c: Context, id: Int = SHARED) { jobs(c).schedule(JobInfo.Builder(id, ComponentName(c, LateService::class.java)).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).build()) }
        fun cancel(c: Context) = jobs(c).cancel(SHARED)
    }
}
