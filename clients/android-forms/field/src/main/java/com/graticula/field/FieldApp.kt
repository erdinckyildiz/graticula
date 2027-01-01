package com.graticula.field

import android.app.Application
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.net.Uri
import com.graticula.mobile.Account
import com.graticula.mobile.Offline
import com.graticula.mobile.Portal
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
class FieldApi(account: Account) : Portal(account, "graticula-field", REDIRECT, "GraticulaField/0.1.0 Android") {
    companion object { const val REDIRECT = "graticula-field://auth/" }

    suspend fun me(): JSONObject = get("$portal/field/me")
    suspend fun send(body: JSONObject): JSONObject = postJson("$portal/field/fixes", body)
    fun page(): Uri = Uri.parse("$portal/studio/field.html")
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
class FieldApp : Application() {
    lateinit var account: Account
    lateinit var api: FieldApi
    lateinit var queue: FixQueue
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val sending = Mutex()
    private val prefs by lazy { getSharedPreferences("sharing", Context.MODE_PRIVATE) }
    private val now = MutableStateFlow(Sharing())
    val state: StateFlow<Sharing> get() = now

    override fun onCreate() {
        super.onCreate()
        Words.app = Strings.languages
        account = Account(this)
        api = FieldApi(account)
        queue = StoredQueue(this)
        // Sharing that was on when the app was ended is over: it is never started again by itself.
        val cut = prefs.getBoolean("on", false)
        if (cut) prefs.edit().putBoolean("on", false).putLong("interrupted", prefs.getLong("alive", 0)).putLong("stopped", prefs.getLong("alive", 0)).putBoolean("tell", true).apply()
        now.value = Sharing(
            since = prefs.getLong("since", 0), waiting = queue.count(), sentAt = prefs.getLong("sentAt", 0), interrupted = prefs.getLong("interrupted", 0),
            about = prefs.getString("about", null)?.let { runCatching { About.of(JSONObject(it)) }.getOrNull() },
        )
        if (prefs.getBoolean("tell", false)) LateService.ask(this)
    }

    private val who get() = "${account.portal}|${account.username}"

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
        queue.clear()
        prefs.edit().clear().apply()
        LateService.cancel(this)
        account.signOut()
        now.value = Sharing()
    }

    fun seen() { prefs.edit().remove("interrupted").apply(); now.update { it.copy(interrupted = 0) } }
}

/** Sends, once there is a connection, what was on the phone when sharing ended, and that it ended. */
class LateService : JobService() {
    private var work: Job? = null

    override fun onStartJob(params: JobParameters): Boolean {
        val app = application as FieldApp
        work = app.scope.launch { val done = app.send(); jobFinished(params, !done) }
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean { work?.cancel(); return true }

    companion object {
        private const val ID = 1
        private fun jobs(c: Context) = c.getSystemService(JobScheduler::class.java)
        fun ask(c: Context) { jobs(c).schedule(JobInfo.Builder(ID, ComponentName(c, LateService::class.java)).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).build()) }
        fun cancel(c: Context) = jobs(c).cancel(ID)
    }
}
