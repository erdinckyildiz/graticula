package com.graticula.field

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.graphics.drawable.Icon
import android.location.Location
import android.location.LocationManager
import android.os.BatteryManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.content.ContextCompat
import androidx.core.location.LocationListenerCompat
import androidx.core.location.LocationManagerCompat
import androidx.core.location.LocationRequestCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import java.text.DateFormat
import java.util.Date
import java.util.Locale

/**
 * Sharing while it is on — ADR-398 §5.2, §5.4. A foreground service of the type `location`, started from the screen by the person and
 * with a notification that stays, so that the permission *while the app is used* is enough with the screen off. [START_NOT_STICKY]:
 * Android does not start it again by itself.
 */
class ShareService : Service() {
    private val app get() = application as FieldApp
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val places by lazy { getSystemService(LocationManager::class.java) }
    private var awake: PowerManager.WakeLock? = null
    private var every = 0
    private val heard = LocationListenerCompat { location -> app.keep(read(location)) }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == STOP) { app.stopped(); stopSelf(); return START_NOT_STICKY }
        if (awake != null) return START_NOT_STICKY
        channel()
        try {
            if (Build.VERSION.SDK_INT >= 29) startForeground(ID, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_LOCATION) else startForeground(ID, notification())
        } catch (e: RuntimeException) {
            // The permission went away between the button and here.
            stopSelf()
            return START_NOT_STICKY
        }
        // Without it the processor sleeps between two positions, and a phone lying still indoors looks like one that is off.
        awake = getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "graticula-field:sharing").apply { setReferenceCounted(false); acquire() }
        app.started()
        listen(app.state.value.about?.seconds ?: 30)
        scope.launch {
            app.state.map { Triple(it.on, it.sentAt / 60_000, it.trouble) }.distinctUntilChanged().collect { (on) ->
                if (!on) stopSelf() else getSystemService(NotificationManager::class.java).notify(ID, notification())
            }
        }
        scope.launch {
            delay(5_000)
            while (true) {
                app.send()
                app.state.value.about?.seconds?.let { if (it != every) listen(it) }
                delay(60_000)
            }
        }
        return START_NOT_STICKY
    }

    @SuppressLint("MissingPermission")
    private fun listen(seconds: Int) {
        every = seconds
        LocationManagerCompat.removeUpdates(places, heard)
        val request = LocationRequestCompat.Builder(seconds * 1000L).setQuality(LocationRequestCompat.QUALITY_HIGH_ACCURACY).setMinUpdateIntervalMillis(seconds * 500L).build()
        // Android's own fused provider where there is one, and no Google service; else the satellites and the masts.
        val fused = Build.VERSION.SDK_INT >= 31 && LocationManagerCompat.hasProvider(places, LocationManager.FUSED_PROVIDER)
        for (provider in if (fused) listOf(LocationManager.FUSED_PROVIDER) else listOf(LocationManager.GPS_PROVIDER, LocationManager.NETWORK_PROVIDER)) {
            if (LocationManagerCompat.hasProvider(places, provider)) {
                try { LocationManagerCompat.requestLocationUpdates(places, provider, request, ContextCompat.getMainExecutor(this), heard) } catch (e: SecurityException) { /* this one is not permitted; the other may be */ }
            }
        }
    }

    private fun read(l: Location) = Fix(
        l.time, l.longitude, l.latitude, if (l.hasAccuracy()) l.accuracy else null, if (l.hasAltitude()) l.altitude else null,
        if (l.hasSpeed()) l.speed else null, if (l.hasBearing()) l.bearing else null,
        getSystemService(BatteryManager::class.java).getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY).takeIf { it in 0..100 },
    )

    override fun onDestroy() {
        LocationManagerCompat.removeUpdates(places, heard)
        scope.cancel()
        awake?.release()
        // Ended by somebody else than the person, as from the system's list of active apps: that is the end of sharing too.
        app.stopped()
        super.onDestroy()
    }

    private fun channel() {
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL, t("Location sharing"), NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) }
        )
    }

    private fun notification(): Notification {
        val s = app.state.value
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val stop = PendingIntent.getService(this, 1, Intent(this, ShareService::class.java).setAction(STOP), PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_sharing)
            .setContentTitle(t("You are sharing your location"))
            .setContentText(s.trouble ?: if (s.sentAt > s.since) t("Last sent at {0}", hour(s.sentAt)) else t("Tap to see who sees you."))
            .setContentIntent(open).setOngoing(true).setOnlyAlertOnce(true).setCategory(Notification.CATEGORY_SERVICE)
            .setColor(0xFF1565D8.toInt())
            .apply { if (Build.VERSION.SDK_INT >= 31) setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE) }
            .addAction(Notification.Action.Builder(Icon.createWithResource(this, R.drawable.ic_sharing), t("Stop sharing"), stop).build())
            .build()
    }

    companion object {
        private const val ID = 1
        private const val CHANNEL = "sharing"
        const val STOP = "com.graticula.field.STOP"
        fun start(c: Context) = ContextCompat.startForegroundService(c, Intent(c, ShareService::class.java))
        fun stop(c: Context) { c.startService(Intent(c, ShareService::class.java).setAction(STOP)) }
    }
}

/** The hour as the device's language writes it, in the digits the numbers beside it are written in. */
fun hour(at: Long): String = DateFormat.getTimeInstance(DateFormat.SHORT, Locale.Builder().setLocale(Locale.getDefault()).setUnicodeLocaleKeyword("nu", "latn").build()).format(Date(at))
