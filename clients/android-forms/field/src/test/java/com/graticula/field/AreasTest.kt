package com.graticula.field

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class AreasTest {
    private val map = MapItem("m", "Valves", "ada", null, null)
    private fun area(vararg more: Pair<String, Any>) = Area(JSONObject().put("id", "a1").put("who", "me").put("name", "North").put("map", map.json()).put("zoom", 15).put("files", 200)
        .put("extent", JSONArray(listOf(Areas.mercator(27.0, 38.0), Areas.mercator(27.2, 38.2)).flatMap { listOf(it.first, it.second) })).apply { more.forEach { put(it.first, it.second) } })

    @Test fun anAreaCoversWhatIsInItsFrame() {
        val a = area(); assertTrue(a.covers(27.1, 38.1)); assertFalse(a.covers(27.3, 38.1)); assertFalse(a.covers(27.1, 37.9)); assertEquals("m", a.map.id)
        assertEquals(3005626.25, Areas.mercator(27.0, 38.0).first, 1.0); assertEquals(4579425.81, Areas.mercator(27.0, 38.0).second, 1.0)
    }

    @Test fun itOpensOnceItIsWhole() {
        assertFalse(area().whole); assertTrue(area("at" to 5L).whole)
        val l = area("layers" to JSONArray().put(JSONObject().put("id", "1").put("title", "Poles").put("url", "/rest/services/V/FeatureServer/0").put("where", "").put("oidField", "fid").put("photos", true))).layers.single(); assertEquals("fid", l.oidField); assertTrue(l.photos)
    }

    @Test fun anAddressSaysWhatItAnswersWith() {
        assertEquals("text/javascript", Areas.typeOf("https://a/studio/ol.js")); assertEquals("application/x-protobuf", Areas.typeOf("https://a/rest/services/B/VectorTileServer/tile/1/0/1.pbf")); assertEquals("application/json", Areas.typeOf("https://a/rest/services/V/FeatureServer/0")); assertEquals("text/html", Areas.typeOf("https://a.b/studio/field-map.html")); assertEquals("font/woff2", Areas.typeOf("https://a/studio/fonts/x.woff2"))
        assertEquals(40, Areas.name("https://a").length); assertNotEquals(Areas.name("https://a?f=json"), Areas.name("https://a"))
    }

    @Test fun aMapThatMayNotBeKeptSaysSo() {
        assertFalse(MapItem.of(JSONObject("""{"id":"x","title":"t","typeKeywords":["OfflineDisabled"]}""")).offline); assertTrue(MapItem.of(JSONObject("""{"id":"x","title":"t"}""")).offline)
        assertFalse(MapItem.of(MapItem.of(JSONObject("""{"id":"x","title":"t","typeKeywords":["OfflineDisabled"]}""")).json()).offline)
    }
}
