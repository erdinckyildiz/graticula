package com.graticula.forms

import android.content.Context
import android.media.MediaPlayer
import android.media.MediaRecorder
import android.os.Build
import android.os.SystemClock
import java.io.File
import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.UUID

/** Pure parts of recording an answer, as `fill.js` `audioRecorderNode` names and times one. */
object Recording {
    /** Survey123's web-app default, which `fill.js` uses when the form sets no `max-duration`. */
    const val DEFAULT_LIMIT = 600
    const val TYPE = "audio/mp4"

    /** `question-20261231T101500.m4a`, the time in UTC. */
    fun name(question: String, at: Instant): String =
        question + "-" + DateTimeFormatter.ofPattern("yyyyMMdd'T'HHmmss").withZone(ZoneOffset.UTC).format(at) + ".m4a"

    fun clock(seconds: Long): String = maxOf(0, seconds).let { "${it / 60}:" + (it % 60).toString().padStart(2, '0') }
}

enum class Ended { DONE, LIMIT, LEFT }

/**
 * One recording being made with the device's microphone: AAC in an MP4 file, which every Android records and every browser
 * plays. Only one runs at a time. [ended] is called once, with the file, or with null when nothing was recorded.
 */
class Recorder private constructor(private val file: File, private val recorder: MediaRecorder, private val ended: (File?, Ended) -> Unit) {
    private val started = SystemClock.elapsedRealtime()
    val seconds get() = (SystemClock.elapsedRealtime() - started) / 1000

    fun stop(how: Ended) {
        if (current !== this) return
        current = null
        // MediaRecorder throws when it is stopped before its first sound arrived, and the file then holds nothing.
        val ok = runCatching { recorder.stop() }.isSuccess
        recorder.release()
        if (ok && file.length() > 0) ended(file, how) else { file.delete(); ended(null, how) }
    }

    companion object {
        var current: Recorder? = null
            private set

        /** Null when the microphone could not be started. */
        fun start(context: Context, media: File, limitSeconds: Int, ended: (File?, Ended) -> Unit): Recorder? {
            current?.stop(Ended.DONE)
            val file = File(media, UUID.randomUUID().toString() + ".m4a")
            @Suppress("DEPRECATION")
            val r = if (Build.VERSION.SDK_INT >= 31) MediaRecorder(context) else MediaRecorder()
            return try {
                r.setAudioSource(MediaRecorder.AudioSource.MIC)
                r.setOutputFormat(MediaRecorder.OutputFormat.MPEG_4)
                r.setAudioEncoder(MediaRecorder.AudioEncoder.AAC)
                r.setAudioSamplingRate(44_100)
                r.setAudioEncodingBitRate(96_000)
                r.setMaxDuration(limitSeconds.coerceAtMost(Int.MAX_VALUE / 1000) * 1000)
                r.setOutputFile(file.absolutePath)
                val session = Recorder(file, r, ended)
                r.setOnInfoListener { _, what, _ -> if (what == MediaRecorder.MEDIA_RECORDER_INFO_MAX_DURATION_REACHED) session.stop(Ended.LIMIT) }
                r.prepare()
                r.start()
                current = session
                session
            } catch (e: Exception) { r.release(); file.delete(); null }
        }
    }
}

/** Plays the recording an answer holds, so the person hears what will be sent. */
class Player(private val changed: (Boolean) -> Unit) {
    private var player: MediaPlayer? = null

    fun start(path: String): Boolean {
        stop()
        val p = MediaPlayer()
        return try {
            p.setDataSource(path)
            p.setOnCompletionListener { stop() }
            p.prepare(); p.start()
            player = p; changed(true); true
        } catch (e: Exception) { p.release(); false }
    }

    fun stop() { player?.let { runCatching { it.stop() }; it.release(); player = null; changed(false) } }
}
