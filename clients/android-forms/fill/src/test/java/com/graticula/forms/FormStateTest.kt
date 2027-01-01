package com.graticula.forms

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class FormStateTest {
    private fun q(name: String, type: String, extra: String = "") =
        """{"kind":"question","name":"$name","type":"$type","list":${if (type.startsWith("select")) "\"l\"" else "null"},"labels":{"":"$name?"}$extra}"""

    private fun doc(vararg body: String) = FormDoc.parse(
        """{"id":"f1","title":"T","form":{"format":"graticula-form/1","title":"T","root":{"kind":"repeat","name":"","labels":{},
           "body":[${body.joinToString(",")}]},
           "choices":{"l":[{"name":"a","labels":{"":"A"},"filters":{"g":"1"}},{"name":"b","labels":{"":"B"},"filters":{"g":"2"}}]}},
           "publication":{"layers":[{"repeat":"","url":"/rest/x/0","submitUrl":"/rest/x_submit/0","columns":{"park":"park","n":"n","pick":"pick","d":"d"},"attachments":[]}]}}"""
    )

    @Test fun required_relevant_and_constraint() {
        val f = doc(q("park", "text", ""","required":"yes""""), q("n", "integer", ""","relevant":"${'$'}{park} != ''","constraint":". < 10","constraintMessages":{"":"Under ten."}"""))
        val s = FormState(f, "en", "alex")
        val r = s.root
        assertEquals(listOf("park"), s.problems().map { it.second.name })
        val n = f.root.body[1]
        assertFalse(s.shown(r, n))
        s.set(r, "park", "Riverside")
        assertTrue(s.shown(r, n))
        s.set(r, "n", "12")
        assertEquals("Under ten.", s.problem(r, n as Question))
        s.set(r, "n", "3")
        assertNull(s.problem(r, n))
    }

    @Test fun a_hidden_answer_is_not_sent() {
        val f = doc(q("park", "text"), q("n", "integer", ""","relevant":"${'$'}{park} = 'x'""""))
        val s = FormState(f, "en", "alex")
        s.set(s.root, "n", "4")
        s.set(s.root, "park", "y")
        val a = adds(s.record(), 0).getJSONObject(0).getJSONObject("attributes")
        assertEquals("y", a.getString("park"))
        assertFalse(a.has("n"))
        assertTrue(a.getString("globalid").startsWith("{"))
    }

    @Test fun values_are_converted_as_the_web_form_converts_them() {
        val f = doc(q("n", "integer"), q("pick", "select_multiple"), q("d", "date"))
        val s = FormState(f, "en", "alex")
        s.set(s.root, "n", "7"); s.set(s.root, "pick", "a b"); s.set(s.root, "d", "2026-12-19")
        val a = adds(s.record(), 0).getJSONObject(0).getJSONObject("attributes")
        assertEquals(7L, a.getLong("n"))
        assertEquals("a,b", a.getString("pick")) // stored with commas, as fill.js and Survey123 store it
        assertTrue(a.get("d") is Long)
        assertEquals("/rest/x_submit/0", s.record().getJSONArray("layers").getJSONObject(0).getString("submitUrl"))
    }

    @Test fun a_list_from_a_csv_uploaded_with_the_form_is_its_choices() {
        // ADR-363 condition 4: select_one_from_file reads the CSV kept inside the form's JSON, header, quotes and all.
        val csv = "\uFEFFname,label,label::Türkçe (tr),zone\r\noak,Oak,Meşe,north\r\npine,\"Pine, Scots\",Çam,south\r\n\r\n"
        val json = """{"id":"f2","title":"T","form":{"format":"graticula-form/1","title":"T","root":{"kind":"repeat","name":"","labels":{},
           "body":[{"kind":"question","name":"zone","type":"text","labels":{"":"Zone"}},
                   {"kind":"question","name":"tree","type":"select_one_from_file","file":"trees.csv","list":null,"labels":{"":"Tree"},"choiceFilter":"zone = ${'$'}{zone}"}]},
           "choices":{}},"files":{"trees.csv":${org.json.JSONObject.quote(csv)}},
           "publication":{"layers":[{"repeat":"","url":"/rest/x/0","submitUrl":"/rest/x_submit/0","columns":{"zone":"zone","tree":"tree"},"attachments":[]}]}}"""
        val f = FormDoc.parse(json)
        assertTrue(Supported.gaps(f).isEmpty())
        val tree = f.root.body[1] as Question
        assertEquals("select_one", tree.type)
        assertEquals("trees.csv", tree.list)
        val s = FormState(f, "Türkçe (tr)", "alex")
        assertEquals(listOf("oak", "pine"), f.choices["trees.csv"]!!.map { it.name })
        assertEquals("north", f.choices["trees.csv"]!![0].filters["zone"])
        assertEquals("Pine, Scots", f.choices["trees.csv"]!![1].labels[""])
        assertEquals("Çam", s.label(f.choices["trees.csv"]!![1].labels))
        s.set(s.root, "zone", "south")
        assertEquals(listOf("pine"), s.choices(s.root, tree).map { it.name })
        // The list missing — not uploaded, or not read — is a reason the app cannot fill the form in.
        val missing = FormDoc.parse(json.replace(""""files":{"trees.csv":""", """"nofiles":{"trees.csv":"""))
        assertEquals(1, Supported.gaps(missing).size)
    }

    @Test fun a_choice_filter_reads_the_choices_columns() {
        val f = doc(q("park", "text"), q("pick", "select_one", ""","choiceFilter":"g = ${'$'}{park}""""))
        val s = FormState(f, "en", "alex")
        s.set(s.root, "park", "2")
        assertEquals(listOf("b"), s.choices(s.root, f.root.body[1] as Question).map { it.name })
    }

    @Test fun calculations_follow_answers() {
        val f = doc(q("park", "text"), q("c", "calculate", ""","calculation":"concat('at ', ${'$'}{park})""""))
        val s = FormState(f, "en", "alex")
        s.set(s.root, "park", "Riverside")
        assertEquals("at Riverside", s.root.values["c"])
    }

    private fun adds(record: org.json.JSONObject, layer: Int) = record.getJSONArray("layers").getJSONObject(layer).getJSONArray("adds")

    @Test fun a_repeat_count_makes_its_items_and_sends_them_answered_or_not() {
        val f = FormDoc.parse(
            """{"id":"f1","title":"T","form":{"format":"graticula-form/1","title":"T","root":{"kind":"repeat","name":"","labels":{},
               "body":[${q("k", "integer")},{"kind":"repeat","name":"floors","labels":{},"repeatCount":"${'$'}{k}","body":[${q("n", "integer")}]}]},
               "choices":{}},
               "publication":{"layers":[{"repeat":"","url":"/x/0","columns":{"k":"k"},"attachments":[]},
                 {"repeat":"floors","url":"/x/1","submitUrl":"/xs/1","parentRepeat":"","columns":{"n":"n"},"attachments":[]}]}}"""
        )
        assertTrue(Supported.gaps(f).isEmpty())
        val s = FormState(f, "en", "alex")
        assertEquals(0, s.root.repeats["floors"]!!.size)
        s.set(s.root, "k", "3")
        assertEquals(3, s.root.repeats["floors"]!!.size)
        s.set(s.root.repeats["floors"]!![0], "n", "5")
        s.set(s.root, "k", "2")
        assertEquals(2, s.root.repeats["floors"]!!.size)
        assertEquals("5", s.root.repeats["floors"]!![0].values["n"])
        assertEquals(2, adds(s.record(), 1).length())
    }

    @Test fun ranking_audio_video_and_file_are_in_the_slice() {
        listOf("rank", "audio", "video", "file").forEach { assertTrue(it, it in Supported.all) }
    }

    @Test fun a_repeat_sends_its_answered_items_to_its_own_layer_under_the_parent() {
        val f = FormDoc.parse(
            """{"id":"f1","title":"T","form":{"format":"graticula-form/1","title":"T","root":{"kind":"repeat","name":"","labels":{},
               "body":[${q("park", "text")},{"kind":"repeat","name":"floors","labels":{},"body":[${q("n", "integer")}]},
               ${q("total", "calculate", ""","calculation":"count(${'$'}{floors})"""")}, ${q("s", "calculate", ""","calculation":"sum(${'$'}{n})"""")}]},
               "choices":{}},
               "publication":{"layers":[{"repeat":"","url":"/x/0","columns":{"park":"park","total":"total","s":"s"},"attachments":[]},
                 {"repeat":"floors","url":"/x/1","submitUrl":"/xs/1","parentRepeat":"","columns":{"n":"n"},"attachments":[]}]}}"""
        )
        val s = FormState(f, "en", "alex")
        val floors = f.root.body[1] as Group
        s.set(s.root, "park", "P")
        s.set(s.root.repeats["floors"]!![0], "n", "2")
        s.set(s.addItem(s.root, floors), "n", "5")
        s.addItem(s.root, floors) // nobody answers this one
        assertEquals("3", s.root.values["total"])
        assertEquals("7", s.root.values["s"])
        val record = s.record()
        assertEquals(2, record.getJSONArray("layers").length())
        val parent = adds(record, 0).getJSONObject(0).getJSONObject("attributes").getString("globalid")
        val kids = adds(record, 1)
        assertEquals(2, kids.length())
        assertEquals(parent, kids.getJSONObject(0).getJSONObject("attributes").getString("parentglobalid"))
        assertEquals("/xs/1", record.getJSONArray("layers").getJSONObject(1).getString("submitUrl"))
    }

    @Test fun a_geopoint_becomes_the_rows_geometry() {
        val g = FormState.geometryOf("geopoint", "41.0123 28.9784 35.0 4.5")!!
        assertEquals(28.9784, g.getDouble("x"), 1e-9)
        assertEquals(41.0123, g.getDouble("y"), 1e-9)
    }

    @Test fun a_line_and_an_area_are_sent_as_fill_js_sends_them() {
        // The expected text is JSON.stringify of fill.js geometryOf for the same answers.
        assertEquals("""{"paths":[[[29,41.5],[29.1,41.6]]],"spatialReference":{"wkid":4326}}""",
            sorted(FormState.geometryOf("geotrace", "41.5 29 0 0;41.6 29.1 12.5 4.5")!!))
        assertEquals("""{"rings":[[[29,41],[30,41],[30,42],[29,41]]],"spatialReference":{"wkid":4326}}""",
            sorted(FormState.geometryOf("geoshape", "41 29 0 0;41 30 0 0;42 30 0 0")!!))
        // An area the person closed is not closed twice.
        assertEquals(4, FormState.geometryOf("geoshape", "41 29 0 0;41 30 0 0;42 30 0 0;41 29 0 0")!!.getJSONArray("rings").getJSONArray(0).length())
        assertNull(FormState.geometryOf("geoshape", ""))
    }

    private fun sorted(o: org.json.JSONObject): String {
        val name = if (o.has("paths")) "paths" else "rings"
        return """{"$name":${o.getJSONArray(name)},"spatialReference":${o.getJSONObject("spatialReference")}}"""
    }

    @Test fun a_line_needs_two_points_and_an_area_three() {
        val f = doc(q("l", "geotrace"), q("a", "geoshape"))
        assertTrue(Supported.gaps(f).isEmpty())
        val s = FormState(f, "", "alex")
        s.set(s.root, "l", "41 29 0 0")
        s.set(s.root, "a", "41 29 0 0;41 30 0 0")
        assertEquals(listOf("l", "a"), s.problems().map { it.second.name })
        s.set(s.root, "l", "41 29 0 0;41 30 0 0")
        s.set(s.root, "a", "41 29 0 0;41 30 0 0;42 30 0 0")
        assertTrue(s.problems().isEmpty())
    }

    @Test fun every_question_type_the_web_has_is_in_the_app() {
        listOf("barcode", "geotrace", "geoshape", "audio").forEach { assertTrue(it, it in Supported.all) }
        val f = doc(q("s", "image", ""","appearance":["draw"]"""), q("p", "image", ""","appearance":["annotate"],"parameters":{"max-pixels":"640"}"""),
            q("r", "audio", ""","maxDuration":30"""))
        assertTrue(Supported.gaps(f).isEmpty())
        assertEquals(640, Pictures.edge(f.root.body[1] as Question))
        assertEquals(30, (f.root.body[2] as Question).maxDuration)
    }

    @Test fun the_forms_language_is_the_devices_then_its_default_then_its_first() {
        fun form(extra: String) = FormDoc.parse("""{"id":"f","form":{"format":"graticula-form/1","title":"T"$extra,"root":{"kind":"repeat","name":"","labels":{},"body":[]},"choices":{}}}""")
        val f = form(""","languages":["English (en)","Türkçe (tr)","العربية (ar)"],"defaultLanguage":"Türkçe (tr)"""")
        assertEquals("العربية (ar)", FormLanguage.pick(f, "ar"))
        assertEquals("Türkçe (tr)", FormLanguage.pick(f, "de"))
        assertEquals("Deutsch", FormLanguage.pick(form(""","languages":["Deutsch"]"""), "hi"))
        assertEquals("", FormLanguage.pick(form(""), "hi"))
        assertEquals("pt", FormLanguage.code("Português (pt-BR)"))
    }

    @Test fun an_unknown_type_or_function_is_a_gap() {
        val f = doc(q("g", "hologram"), q("c", "calculate", ""","calculation":"pulldata('a','b','c','d')""""))
        val gaps = Supported.gaps(f)
        assertTrue(gaps.any { it.contains("hologram") })
        assertTrue(gaps.any { it.contains("pulldata") })
    }
}
