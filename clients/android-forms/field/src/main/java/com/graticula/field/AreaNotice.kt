package com.graticula.field

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import com.graticula.mobile.*

/** What the phone says of an area while the app is not looked at: how far it is, with a way to stop it, and that it is here (ADR-402 §5.4). */
object AreaNotice {
    const val ID = 3
    private const val CHANNEL = "areas"
    private fun manager(c: Context) = c.getSystemService(NotificationManager::class.java).also { it.createNotificationChannel(NotificationChannel(CHANNEL, t("Areas on this phone"), NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) }) }
    private fun open(c: Context) = PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)

    /** The area that is being fetched; the notification changes when this does. */
    fun of(app: FieldApp): Area? = app.areas.unfinished().let { all -> all.firstOrNull { it.busy } ?: all.firstOrNull() }

    fun going(app: FieldApp): Notification {
        manager(app); val a = of(app); val more = app.areas.unfinished().size - 1
        val b = Notification.Builder(app, CHANNEL).setSmallIcon(R.drawable.ic_area).setColor(0xFF1565D8.toInt()).setContentIntent(open(app)).setOngoing(true).setOnlyAlertOnce(true).setCategory(Notification.CATEGORY_PROGRESS)
        if (a == null) return b.setContentTitle(t("Areas on this phone")).build()
        val stop = PendingIntent.getBroadcast(app, a.id.hashCode(), Intent(app, AreaStop::class.java).putExtra("area", a.id), PendingIntent.FLAG_IMMUTABLE)
        return b.setContentTitle(t("“{0}” is being put on this phone.", a.name)).setContentText(a.problem ?: if (more > 0) t("{0}%, and {1} more to come", percent(a), more) else t("{0}% is here", percent(a))).setProgress(100, percent(a), a.files == 0)
            .addAction(Notification.Action.Builder(Icon.createWithResource(app, R.drawable.ic_area), t("Stop"), stop).build()).build()
    }
    fun show(app: FieldApp) { runCatching { manager(app).notify(ID, going(app)) } }
    fun end(app: FieldApp) = manager(app).cancel(ID)

    /** Said where the person does not see it for themselves. */
    fun here(app: FieldApp, a: Area) { if (!app.looked) runCatching { manager(app).notify(a.id, ID, Notification.Builder(app, CHANNEL).setSmallIcon(R.drawable.ic_area).setColor(0xFF1565D8.toInt()).setContentTitle(t("“{0}” is on this phone.", a.name)).setContentText(t("It opens without a connection.")).setContentIntent(open(app)).setAutoCancel(true).build()) } }
}

/** The notification's Stop. */
class AreaStop : BroadcastReceiver() { override fun onReceive(c: Context, i: Intent) { i.getStringExtra("area")?.let { (c.applicationContext as FieldApp).areas.stop(it) } } }
