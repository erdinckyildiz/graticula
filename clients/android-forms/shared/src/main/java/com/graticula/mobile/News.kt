package com.graticula.mobile

import android.Manifest
import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.widget.Toast
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray
import org.json.JSONObject

/** Something new for the person, as their server's `/notifications` says it (ADR-400 §5.3). */
data class Told(val id: String, val kind: String, val link: String, val count: Int, val updated: Long, val data: Map<String, String>) {
    val item: String? get() = data["item"]?.ifEmpty { null }

    /** The sentence, in the words the notification page of Studio says it. */
    fun words(): String {
        fun d(name: String) = "\u2068" + data[name].orEmpty() + "\u2069"
        return when (kind) {
            "task" -> if (data["many"] != null) t("{0} tasks wait for you in {1}", data.getValue("many"), d("job")) else t("{0} waits for you in {1}", d("step"), d("job"))
            "failed" -> t("{0} failed in {1}", d("step"), d("job"))
            "alert" -> if (count > 1) t("{0}: {1} alerts, the latest for {2}", d("alert"), count, d("track")) else t("{0}: alert for {1}", d("alert"), d("track"))
            "records" -> if (count > 1) t("{0} new records", count) else t("A new record")
            "comment" -> if (count > 1) t("{0} new comments, the latest from {1}", count, d("who")) else t("{0} commented", d("who"))
            "report" -> t(when (data["failed"]) { null -> "{0} was made"; "partly" -> "Part of {0} could not be read"; else -> "{0} could not be made" }, d("item"))
            // A newer server may tell of more than this app knows.
            else -> item ?: t("Something new")
        }
    }

    companion object {
        fun of(o: JSONObject): Told {
            val d = o.optJSONObject("data") ?: JSONObject()
            return Told(o.getString("id"), o.optString("kind"), o.optString("link"), o.optInt("count", 1), o.optLong("updated"), d.keys().asSequence().filter { !d.isNull(it) }.associateWith { d.get(it).toString() })
        }
        fun all(a: JSONArray) = (0 until a.length()).map { of(a.getJSONObject(it)) }
    }
}

/**
 * Which of what is unread the phone shows, and which it takes away — no Android in it, so that it is tested as it is.
 * [shown] is what was shown before, each with its moment; one that counted up since is shown again.
 */
data class NewsTurn(val show: List<Told>, val remove: Set<String>, val shown: Map<String, Long>) {
    companion object {
        /** The most that are shown by one look: after a week away the page tells better than a hundred notices. */
        const val MOST = 5
        fun of(unread: List<Told>, shown: Map<String, Long>): NewsTurn {
            val fresh = unread.filter { it.updated > (shown[it.id] ?: 0) }.sortedByDescending { it.updated }
            // The ones left out count as shown: they wait on the page, and do not trickle in later.
            return NewsTurn(fresh.take(MOST).reversed(), shown.keys - unread.map { it.id }.toSet(), unread.associate { it.id to it.updated })
        }
    }
}

/** An app that tells the person what is new. */
interface HasNews { val news: News }

/**
 * What is new for the person, as notifications of the phone — ADR-400 §5.6. The phone asks the person's own server, about every quarter of
 * an hour and whenever the app is opened; nothing goes through a push service.
 */
open class News(private val context: Context, private val account: Account, private val api: Portal) {
    private val prefs = context.getSharedPreferences("news", Context.MODE_PRIVATE)
    private val looking = Mutex()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val count = MutableStateFlow(0)
    /** How many are unread, as far as the phone knows. */
    val unread: StateFlow<Int> get() = count
    private val manager get() = context.getSystemService(NotificationManager::class.java)

    /** Whether the phone lets the app show them. */
    val allowed: Boolean get() = Build.VERSION.SDK_INT < 33 || context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

    /** Whether the person is to be asked now: once, when they have signed in, and not again after they answered. */
    fun asks(): Boolean = !allowed && !prefs.getBoolean("asked", false)
    fun asked() = prefs.edit().putBoolean("asked", true).apply()

    /** Starts looking now and then; called whenever the app comes to the front. */
    fun start() {
        if (!account.signedIn) return
        val jobs = context.getSystemService(JobScheduler::class.java)
        if (jobs.getPendingJob(JOB) == null) jobs.schedule(
            JobInfo.Builder(JOB, ComponentName(context, NewsService::class.java)).setPeriodic(JobInfo.getMinPeriodMillis()).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).setPersisted(true).build(),
        )
        scope.launch { look() }
    }

    /** The person left: nothing of theirs stays on the screen. */
    fun end() {
        context.getSystemService(JobScheduler::class.java).cancel(JOB)
        kept().keys.forEach { manager.cancel(it, ID) }
        prefs.edit().remove("shown").remove("who").apply()
        count.value = 0
    }

    private fun kept(): Map<String, Long> = runCatching { JSONObject(prefs.getString("shown", "{}")!!).let { o -> o.keys().asSequence().associateWith { o.getLong(it) } } }.getOrDefault(emptyMap())

    /** Asks once, and shows what is new. False when it could not ask and another turn may. */
    suspend fun look(): Boolean = looking.withLock {
        if (!account.signedIn) return true
        val who = account.portal + "|" + account.username
        if (prefs.getString("who", who) != who) kept().keys.forEach { manager.cancel(it, ID) }.also { prefs.edit().remove("shown").apply() }
        val got = try { api.news() } catch (e: Offline) { return false } catch (e: Refused) { return true } catch (e: org.json.JSONException) { return true }
        // Signed out, or somebody else signed in, while this was on its way.
        if (!account.signedIn || account.portal + "|" + account.username != who) return true
        count.value = got.first
        val turn = NewsTurn.of(got.second, kept())
        turn.remove.forEach { manager.cancel(it, ID) }
        if (allowed && manager.areNotificationsEnabled()) turn.show.forEach(::show)
        prefs.edit().putString("who", who).putString("shown", JSONObject(turn.shown).toString()).apply()
        true
    }

    private fun show(n: Told) {
        manager.createNotificationChannel(NotificationChannel(CHANNEL, t("What is new for you"), NotificationManager.IMPORTANCE_DEFAULT))
        // One intent for each: the same one would take the last one's extras.
        val open = Intent(context, NewsActivity::class.java).setData(Uri.parse("news:" + n.id)).putExtra("id", n.id).putExtra("kind", n.kind).putExtra("link", n.link).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        manager.notify(n.id, ID, Notification.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_news).setColor(0xFF1565D8.toInt())
            .setContentTitle(n.item ?: account.orgName ?: "Graticula").setContentText(n.words()).setStyle(Notification.BigTextStyle().bigText(n.words()))
            .setWhen(n.updated).setShowWhen(true).setAutoCancel(true)
            .setContentIntent(PendingIntent.getActivity(context, 0, open, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)).build())
    }

    /** The page of all of them. */
    fun page(): Uri? = api.page("/studio/notifications.html")

    /** Opens what one is about: in the app where it can, else on the organisation's page. */
    open fun open(from: Activity, kind: String, link: String) {
        val uri = api.page(link) ?: return
        runCatching { from.startActivity(Intent(Intent.ACTION_VIEW, uri)) }.onFailure { Toast.makeText(from, t("No browser on this phone opens it."), Toast.LENGTH_LONG).show() }
    }

    internal fun opened(id: String) = scope.launch { runCatching { api.newsRead(id) }; look() }

    companion object { private const val JOB = 1400; private const val ID = 1400; private const val CHANNEL = "news" }
}

/** Looks for what is new when Android gives the app a moment. */
class NewsService : JobService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private var work: Job? = null

    override fun onStartJob(params: JobParameters): Boolean {
        val news = (application as? HasNews)?.news ?: return false
        // The next turn is a quarter of an hour away, so one that failed waits for it.
        work = scope.launch { news.look(); jobFinished(params, false) }
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean { work?.cancel(); return false }
}

/** A notification that was touched: it is read, and what it is about opens. Shows nothing itself. */
class NewsActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        (application as? HasNews)?.news?.let { news ->
            intent.getStringExtra("id")?.let(news::opened)
            news.open(this, intent.getStringExtra("kind").orEmpty(), intent.getStringExtra("link").orEmpty())
        }
        finish()
    }
}
