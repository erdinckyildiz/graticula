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
