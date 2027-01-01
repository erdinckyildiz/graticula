package com.graticula.field

import com.graticula.mobile.Offline
import com.graticula.mobile.Words
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** ADR-398 §5.4: which positions are kept, and that none is lost or sent twice without a connection. */
class FixesTest {
    private val minute = 60_000L
    private val here = Fix(1_000_000, 32.85, 39.92, accuracy = 5f)
    /** About [metres] to the east of [here]. */
    private fun east(metres: Double, after: Long, accuracy: Float = 5f) = here.copy(at = here.at + after, x = here.x + metres / 85_400, accuracy = accuracy)

    @Test fun a_still_phone_is_kept_every_five_minutes_and_a_moving_one_at_once() {
        assertTrue(Thin.keep(null, here))
        assertFalse(Thin.keep(here, east(4.0, minute)))
        assertTrue(Thin.keep(here, east(12.0, minute)))
        assertTrue(Thin.keep(here, east(0.0, 5 * minute)))
        assertFalse("not in order", Thin.keep(here, east(500.0, -minute)))
        assertFalse("a mast's guess beside a satellite's", Thin.keep(here, east(800.0, 10_000, accuracy = 1200f)))
        assertTrue("but all there is indoors", Thin.keep(here, east(800.0, 3 * minute, accuracy = 1200f)))
    }

    private class Memory(var fixes: List<Fix>) : FixQueue {
        override fun add(fix: Fix) { fixes = fixes + fix }
        override fun count() = fixes.size
        override fun next(most: Int) = fixes.take(most)
        override fun sent(until: Long) { fixes = fixes.filter { it.at > until } }
        override fun clear() { fixes = emptyList() }
    }

    private val many = (0 until 1200).map { here.copy(at = here.at + it * minute) }

    @Test fun what_waits_is_sent_in_order_and_leaves_once_it_is_answered() = runBlocking {
        val queue = Memory(many)
        val got = mutableListOf<Long>()
        var calls = 0
        val post: suspend (JSONObject) -> JSONObject = { body ->
            if (++calls == 2) throw Offline("cut")
            assertTrue(body.getBoolean("sharing"))
            body.getJSONArray("fixes").let { a -> for (i in 0 until a.length()) got += a.getJSONObject(i).getLong("at") }
            JSONObject().put("kept", 1).put("ahead", 1).put("seconds", 60)
        }
        assertTrue(runCatching { drain(queue, true, 5, post = post) }.exceptionOrNull() is Offline)
        assertEquals(700, queue.count())
        assertEquals(Sent(ahead = 2, seconds = 60), drain(queue, true, 5, post = post))
        assertEquals(0, queue.count())
        assertEquals(many.map { it.at }, got)
    }

    @Test fun with_nothing_waiting_the_server_still_hears_the_phone() = runBlocking {
        var said: JSONObject? = null
        drain(Memory(emptyList()), sharing = false, since = 7) { said = it; JSONObject().put("kept", 0) }
        assertEquals(0, said!!.getJSONArray("fixes").length())
        assertFalse(said!!.getBoolean("sharing"))
        assertEquals(7, said!!.getLong("since"))
    }

    @Test fun a_page_that_is_not_the_servers_costs_no_position() = runBlocking {
        val queue = Memory(many.take(3))
        assertTrue(runCatching { drain(queue, true, 5) { JSONObject() } }.exceptionOrNull() is Offline)
        assertEquals(3, queue.count())
    }

    @Test fun every_language_has_every_word() = assertEquals(emptyList<String>(), Words.wrong(Strings.languages))
}
