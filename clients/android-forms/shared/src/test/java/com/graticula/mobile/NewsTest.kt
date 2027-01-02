package com.graticula.mobile

import org.json.JSONArray
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** ADR-400 §5.6: what of the unread is shown, shown again and taken away. */
class NewsTest {
    private fun told(id: String, at: Long) = Told(id, "records", "/x", 1, at, mapOf("item" to "Hydrants"))

    @Test fun one_is_shown_once_and_again_when_it_counted_up() {
        val first = NewsTurn.of(listOf(told("a", 10)), emptyMap())
        assertEquals(listOf("a"), first.show.map { it.id })
        assertTrue(NewsTurn.of(listOf(told("a", 10)), first.shown).show.isEmpty())
        assertEquals(1, NewsTurn.of(listOf(told("a", 11)), first.shown).show.size)
    }

    @Test fun one_read_elsewhere_is_taken_away() {
        val turn = NewsTurn.of(listOf(told("b", 10)), mapOf("a" to 5L, "b" to 10L))
        assertEquals(setOf("a"), turn.remove)
        assertEquals(mapOf("b" to 10L), turn.shown)
    }

    @Test fun after_a_long_time_the_newest_are_shown_and_the_rest_do_not_trickle_in() {
        val many = (1..40).map { told("n$it", it.toLong()) }
        val turn = NewsTurn.of(many, emptyMap())
        assertEquals((36..40).map { "n$it" }, turn.show.map { it.id })
        assertTrue(NewsTurn.of(many, turn.shown).show.isEmpty())
    }

    @Test fun every_kind_has_its_sentence_and_an_unknown_one_its_item() {
        val all = Told.all(JSONArray("""[{"id":"1","kind":"task","link":"/a","count":1,"updated":1,"data":{"step":"Check","job":"J1","item":"W"}},
            {"id":"2","kind":"records","link":"/a","count":3,"updated":1,"data":{"item":"Hydrants"}},{"id":"3","kind":"later","link":"/a","count":1,"updated":1,"data":{"item":"Hydrants","gone":null}}]"""))
        assertEquals("\u2068Check\u2069 waits for you in \u2068J1\u2069", all[0].words())
        assertEquals("3 new records", all[1].words())
        assertEquals("Hydrants", all[2].words())
    }
}
