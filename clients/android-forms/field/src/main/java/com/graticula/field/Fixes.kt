package com.graticula.field

import com.graticula.mobile.Offline
import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.asin
import kotlin.math.cos
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

/** A position as it is kept and sent (ADR-398 §5.3): a time, degrees, metres, metres a second, percent. */
data class Fix(
    val at: Long, val x: Double, val y: Double, val accuracy: Float? = null, val altitude: Double? = null,
    val speed: Float? = null, val heading: Float? = null, val battery: Int? = null,
) {
    fun json(): JSONObject = JSONObject().put("at", at).put("x", x).put("y", y).also { o ->
        accuracy?.let { o.put("accuracy", it.toDouble()) }; altitude?.let { o.put("altitude", it) }
        speed?.let { o.put("speed", it.toDouble()) }; heading?.let { o.put("heading", it.toDouble()) }; battery?.let { o.put("battery", it) }
    }

    fun metresTo(other: Fix): Double {
        val rad = Math.PI / 180
        val a = sin((other.y - y) * rad / 2).pow(2) + cos(y * rad) * cos(other.y * rad) * sin((other.x - x) * rad / 2).pow(2)
        return 2 * 6_371_000 * asin(min(1.0, sqrt(a)))
    }
}

/** Which positions are kept: a parked car does not fill the record, and a silent phone is still told from a still one. */
object Thin {
    const val METRES = 10.0
    const val STILL = 5 * 60_000L

    /** Whether [next] is kept after [last]. */
    fun keep(last: Fix?, next: Fix): Boolean {
        if (last == null) return true
        val since = next.at - last.at
        if (since <= 0) return false
        // A mast's guess beside a satellite's position is not a movement.
        val last10 = maxOf(last.accuracy ?: 0f, 25f)
        if (since < 2 * 60_000L && (next.accuracy ?: 0f) > 2 * last10) return false
        return since >= STILL || last.metresTo(next) >= METRES
    }
}

/** The positions still on the phone, oldest first. */
interface FixQueue {
    fun add(fix: Fix)
    fun count(): Int
    fun next(most: Int): List<Fix>
    fun sent(until: Long)
    fun clear()
}

/** What came of sending: how many positions the server left out because they are ahead of its clock, and the seconds it asks for now. */
data class Sent(val ahead: Int, val seconds: Int)

/**
 * Sends what is waiting, in order, and that the phone is there: with nothing waiting one empty message goes, which is how a person who
 * stands still is told from a phone that is off. A position leaves the queue once the server has answered for it.
 */
suspend fun drain(queue: FixQueue, sharing: Boolean, since: Long, batch: Int = 500, post: suspend (JSONObject) -> JSONObject): Sent {
    var ahead = 0
    while (true) {
        val fixes = queue.next(batch)
        val answer = post(JSONObject().put("sharing", sharing).put("since", since).put("fixes", JSONArray(fixes.map { it.json() })))
        if (!answer.has("kept")) throw Offline("The answer is not Graticula's.")
        ahead += answer.optInt("ahead")
        if (fixes.isNotEmpty()) queue.sent(fixes.last().at)
        if (fixes.size < batch) return Sent(ahead, answer.optInt("seconds", 30))
    }
}
