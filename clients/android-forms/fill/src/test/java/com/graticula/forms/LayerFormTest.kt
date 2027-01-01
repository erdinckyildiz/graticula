package com.graticula.forms

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** A layer's own form (ADR-399 §5.3): a row begun, changed and sent by the columns' own types. */
class LayerFormTest {
    private val doc = FormDoc.parse(
        """{"id":"m-layer-1-edit","title":"Poles","form":{"format":"graticula-form/1","title":"Poles","root":{"kind":"group","name":"","labels":{},"body":[
        {"kind":"question","name":"__place","type":"geopoint","labels":{"":"Location"},"required":"yes"},
        {"kind":"question","name":"kind","type":"select_one","list":"kind","labels":{"":"Kind"},"parameters":{"as":"integer"}},
        {"kind":"question","name":"height","type":"decimal","labels":{"":"Height"},"parameters":{"as":"decimal"}},
        {"kind":"question","name":"note","type":"text","labels":{"":"Note"},"parameters":{"as":"text"}},
        {"kind":"question","name":"seen","type":"time","labels":{"":"Seen"},"parameters":{"as":"timeText"}}]},
        "choices":{"kind":[{"name":"1","labels":{"":"Wood"}},{"name":"2","labels":{"":"Steel"}}]}},
        "publication":{"layers":[{"repeat":"","url":"/rest/services/p/FeatureServer/0","location":"__place","columns":{"kind":"kind","height":"height","note":"note","seen":"seen"},"attachments":[],"globalId":""}]}}"""
    )
    private fun state() = FormState(doc, "en", "ayse")
    private val row = JSONObject("""{"objectid":7,"kind":1,"height":4.5,"note":"old","seen":"08:30:00"}""")

    @Test fun whatANewFeatureStartsWithIsNotThePersonsOwn() {
        val s = state(); s.begin(JSONObject("""{"kind":2}"""), null)
        assertEquals("2", s.root.values["kind"]); assertFalse(s.changed())
        s.begin(JSONObject(), "39.9 32.8 0 0"); assertTrue(s.changed())
        val add = s.record().getJSONArray("layers").getJSONObject(0).getJSONArray("adds").getJSONObject(0)
        assertEquals(2L, add.getJSONObject("attributes").getLong("kind")); assertEquals(32.8, add.getJSONObject("geometry").getDouble("x"), 1e-9)
        assertFalse("a layer without GlobalIDs is given none", add.getJSONObject("attributes").has("globalid"))
    }

    /** What waits is opened from its own answers: until something is written it is the same record, and after writing it back it is again. */
    @Test fun aRecordOpenedAgainIsTheSameUntilItIsChanged() {
        val s = state(); s.edit(row, "39.9 32.8 0 0", 7, "objectid"); s.set(s.root, "height", "5")
        val again = state().also { it.load(JSONObject(s.save().toString())) }
        assertEquals(s.answers(), again.answers())
        again.set(again.root, "height", "6"); assertFalse(s.answers() == again.answers())
        again.set(again.root, "height", "5"); assertEquals(s.answers(), again.answers()); assertTrue("still different from the row", again.changed())
        assertEquals("old", again.firstWords())
    }

    @Test fun onlyWhatChangedIsSent() {
        val s = state(); s.edit(row, "39.9 32.8 0 0", 7, "objectid")
        assertEquals("08:30", s.root.values["seen"]); assertEquals("4.5", s.root.values["height"]); assertFalse(s.changed())
        s.set(s.root, "height", "5"); s.set(s.root, "note", "")
        val r = s.record(); val u = r.getJSONArray("layers").getJSONObject(0).getJSONArray("updates").getJSONObject(0)
        val a = u.getJSONObject("attributes")
        assertEquals(setOf("objectid", "height", "note"), a.keys().asSequence().toSet()); assertEquals(5.0, a.getDouble("height"), 0.0); assertTrue(a.isNull("note")); assertFalse(u.has("geometry"))
        assertEquals(7L, r.getJSONObject("done").getLong(s.root.id))
    }

    @Test fun aPlaceTheAppCannotHoldIsNeitherAskedNorEmptied() {
        val s = state(); s.edit(row, null, 7, "objectid"); s.set(s.root, "note", "new")
        s.rules = mapOf("note" to Rule(label = "x"))
        assertFalse(s.shown(s.root, doc.root.body[0])); assertTrue(s.problems().isEmpty())
        assertFalse(s.record().getJSONArray("layers").getJSONObject(0).getJSONArray("updates").getJSONObject(0).has("geometry"))
        val again = state(); again.load(s.save())
        assertFalse(again.shown(again.root, doc.root.body[0])); assertTrue(again.changed())
    }

    @Test fun calculatedRulesDecide() {
        val s = state(); s.ruled = true
        s.rules = mapOf("note" to Rule(visible = false), "height" to Rule(required = true), "kind" to Rule(choices = listOf(Choice("9", mapOf("" to "Nine"), emptyMap()))))
        val q = doc.root.body.filterIsInstance<Question>().associateBy { it.name }
        assertFalse(s.shown(s.root, q["note"]!!)); assertTrue(s.required(s.root, q["height"]!!)); assertEquals("9", s.choices(s.root, q["kind"]!!).single().name)
        s.take(JSONObject("""{"height":3}""")); assertEquals("3", s.root.values["height"])
        assertEquals(3.0, s.attributes().getDouble("height"), 0.0); assertTrue(s.attributes().isNull("note"))
    }

    @Test fun geometriesBecomeAnswersAndBack() {
        assertEquals("39.9 32.8 0 0", FormState.placeOf(JSONObject("""{"x":32.8,"y":39.9}""")))
        val area = FormState.placeOf(JSONObject("""{"rings":[[[1,2],[3,4],[5,6],[1,2]]]}"""))!!
        assertEquals(3, Vertices.parse(area).size)
        assertNull(FormState.placeOf(JSONObject("""{"paths":[[[1,2],[3,4]],[[5,6],[7,8]]]}""")))
    }
}
