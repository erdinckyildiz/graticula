package com.graticula.field

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CollectingTest {
    private fun layer(id: String, title: String, url: String, create: Boolean = true) = LayerInfo(id, title, true, url, "", "features", "esriGeometryPoint", create, true, true, listOf(Template("0", ""), Template("1", "Steel")))

    @Test fun oneLayerWrittenTwoWays() {
        assertTrue(Collecting.sameLayer("https://a.example/rest/services/X/FeatureServer/0/", "/rest/services/x/FeatureServer/0"))
        assertFalse(Collecting.sameLayer("/rest/services/x/FeatureServer/0", "/rest/services/x/FeatureServer/1"))
    }

    @Test fun aFileNameHoldsNoPath() = assertEquals("m-layer-___________etc-0", Collecting.fileName("m", "layer-../../../../etc-0").replace(Regex("_+"), "___________"))

    @Test fun addOffersTemplatesFromTheTopLayerDown() {
        val o = Collecting.offers(listOf(layer("a", "Trees", "/a"), layer("b", "Roads", "/b"), layer("c", "Seen only", "/c", create = false)), emptyMap())
        assertEquals(listOf("Roads", "Steel", "Trees", "Steel"), o.map { it.name }); assertEquals("geopoint", o[0].place)
    }

    @Test fun whatWaitsIsDrawnOnItsOwnMapOnly() {
        val r = JSONObject("""{"map":{"id":"m"},"layers":[{"adds":[{"attributes":{},"geometry":{"x":1,"y":2}}],"updates":[{"attributes":{}}]}]}""")
        assertEquals(1, Collecting.shapes(listOf(r), "m").length()); assertEquals(0, Collecting.shapes(listOf(r), "other").length())
    }

    @Test fun aWalkedShapeGoesOnWhereItStopped() {
        val offers = Collecting.offers(listOf(layer("a", "Trees", "/a")), emptyMap()); val corners = listOf(com.graticula.forms.Vertex(39.9, 32.8, 850.0, 4.0), com.graticula.forms.Vertex(39.91, 32.81))
        val kept = JSONObject(Collecting.sketch("ada", "m", offers[1], corners).toString())
        assertEquals(offers[1] to corners, Collecting.resume(kept, "ada", "m", offers))
        assertEquals(null, Collecting.resume(kept, "bob", "m", offers)); assertEquals(null, Collecting.resume(kept, "ada", "other", offers)); assertEquals(null, Collecting.resume(kept, "ada", "m", offers.take(1)))
    }

    @Test fun aMovedPointCarriesOnlyItsPlace() {
        val f = Collecting.move("Pole", "/a", "fid", 7, com.graticula.forms.Vertex(39.9, 32.8)).getJSONArray("layers").getJSONObject(0).getJSONArray("updates").getJSONObject(0)
        assertEquals("""{"fid":7}""", f.getJSONObject("attributes").toString()); assertEquals(32.8, f.getJSONObject("geometry").getDouble("x"), 0.0); assertEquals(4326, f.getJSONObject("geometry").getJSONObject("spatialReference").getInt("wkid"))
    }

    @Test fun whatIsDeletedOrMovedIsNotDrawnWhereItWas() {
        fun on(r: JSONObject) = r.put("map", JSONObject().put("id", "m")).put("layer", "a")
        val edited = JSONObject("""{"answers":{"editing":{"oidField":"fid"}},"layers":[{"updates":[{"attributes":{"name":"x","fid":9},"geometry":{"x":1,"y":2}},{"attributes":{"name":"x","fid":10}}]}]}""")
        val r = listOf(on(Collecting.deletion("Pole", "/a", 7)), on(Collecting.move("Pole", "/a", "fid", 8, com.graticula.forms.Vertex(39.9, 32.8))), on(edited))
        assertEquals(listOf(7L, 8L, 9L), Collecting.gone(r, "m").let { a -> (0 until a.length()).map { a.getJSONObject(it).getLong("oid") } }); assertEquals(0, Collecting.gone(r, "other").length())
    }

    /** What was changed is shown changed, and one feature has one record: the place of an edit alone is not a change of answers. */
    @Test fun whatWaitsIsShownAndFoundAgain() {
        fun on(r: JSONObject) = r.put("map", JSONObject().put("id", "m")).put("layer", "a")
        val edited = on(JSONObject("""{"created":5,"answers":{"editing":{"oidField":"fid","oid":9}},"layers":[{"updates":[{"attributes":{"name":"x","fid":9},"geometry":{"x":1,"y":2}}]}]}"""))
        val moved = on(Collecting.move("Pole", "/a", "fid", 8, com.graticula.forms.Vertex(39.9, 32.8)))
        val c = Collecting.changed(listOf(edited, moved), "m")
        assertEquals(1, c.length()); assertEquals(9L, c.getJSONObject(0).getLong("oid")); assertEquals("x", c.getJSONObject(0).getJSONObject("attributes").getString("name"))
        assertEquals(5L, Collecting.shapes(listOf(edited), "m").getJSONObject(0).getLong("record"))
        assertTrue(Collecting.concerns(edited, "m", "a", 9)); assertTrue(Collecting.concerns(moved, "m", "a", 8)); assertFalse(Collecting.concerns(edited, "m", "a", 8)); assertFalse(Collecting.concerns(edited, "m", "b", 9))
    }

    /** Giving up a move leaves the pole where it was: it is not asked as if the pole were deleted. */
    @Test fun whatGivingUpUndoes() {
        val moved = Collecting.move("Pole", "/a", "fid", 8, com.graticula.forms.Vertex(39.9, 32.8))
        assertEquals(Collecting.Kind.MOVE, Collecting.kind(moved, false)); assertEquals(Collecting.Kind.DELETION, Collecting.kind(Collecting.deletion("Pole", "/a", 7), false))
        assertEquals(Collecting.Kind.CHANGE, Collecting.kind(JSONObject("""{"answers":{"editing":{"oid":1}},"layers":[{"updates":[]}]}"""), false)); assertEquals(Collecting.Kind.CHANGE, Collecting.kind(JSONObject("""{"editing":{"oid":1}}"""), false))
        assertEquals(Collecting.Kind.NEW, Collecting.kind(JSONObject("""{"answers":{},"layers":[{"adds":[]}]}"""), false)); assertEquals(Collecting.Kind.REVISION, Collecting.kind(JSONObject("""{"editing":{"oid":1}}"""), true))
    }

    @Test fun whatThePageCalculated() {
        val c = Collecting.calculated(JSONObject("""{"rules":{"a":{"visible":false},"b":{"visible":true,"required":true,"editable":false,"choices":[{"name":"1","label":"One"}]}},"values":{"a":null},"problems":["other-layers"]}"""))
        assertFalse(c.rules["a"]!!.visible); assertEquals(null, c.rules["a"]!!.required); assertEquals(true, c.rules["b"]!!.required); assertEquals("One", c.rules["b"]!!.choices!![0].labels[""]); assertTrue(c.problem!!.isNotEmpty())
    }

    /** Every word the app says is there in every language it speaks. */
    @Test fun everyWordIsTranslated() {
        val src = java.io.File("src/main/java").walk().filter { it.extension == "kt" && it.name != "Strings.kt" }.joinToString("") { it.readText() }
        val said = Regex("""\bt\("((?:[^"\\]|\\.)*)"""").findAll(src).map { it.groupValues[1] }.toSet() + Tab.entries.map { it.word }
        for ((lang, words) in Strings.languages) {
            val known = com.graticula.forms.Strings.languages[lang].orEmpty().keys + com.graticula.mobile.Words.shared[lang].orEmpty().keys + words.keys
            assertEquals(lang, emptyList<String>(), said.filter { it !in known })
        }
    }
}
