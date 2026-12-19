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
        assertEquals(listOf("park"), s.problems().map { it.first.name })
        val n = f.root.body[1]
        assertFalse(s.shown(n))
        s.set("park", "Riverside")
        assertTrue(s.shown(n))
        s.set("n", "12")
        assertEquals("Under ten.", s.problem(n as Question))
        s.set("n", "3")
        assertNull(s.problem(n))
    }

    @Test fun a_hidden_answer_is_not_sent() {
        val f = doc(q("park", "text"), q("n", "integer", ""","relevant":"${'$'}{park} = 'x'""""))
        val s = FormState(f, "en", "alex")
        s.set("n", "4")
        s.set("park", "y")
        val a = s.record().getJSONArray("adds").getJSONObject(0).getJSONObject("attributes")
        assertEquals("y", a.getString("park"))
        assertFalse(a.has("n"))
        assertTrue(a.getString("globalid").startsWith("{"))
    }

    @Test fun values_are_converted_as_the_web_form_converts_them() {
        val f = doc(q("n", "integer"), q("pick", "select_multiple"), q("d", "date"))
        val s = FormState(f, "en", "alex")
        s.set("n", "7"); s.set("pick", "a b"); s.set("d", "2026-12-19")
        val a = s.record().getJSONArray("adds").getJSONObject(0).getJSONObject("attributes")
        assertEquals(7L, a.getLong("n"))
        assertEquals("a b", a.getString("pick"))
        assertTrue(a.get("d") is Long)
        assertEquals("/rest/x_submit/0", s.record().getString("submitUrl"))
    }

    @Test fun a_choice_filter_reads_the_choices_columns() {
        val f = doc(q("park", "text"), q("pick", "select_one", ""","choiceFilter":"g = ${'$'}{park}""""))
        val s = FormState(f, "en", "alex")
        s.set("park", "2")
        assertEquals(listOf("b"), s.choices(f.root.body[1] as Question).map { it.name })
    }

    @Test fun calculations_follow_answers() {
        val f = doc(q("park", "text"), q("c", "calculate", ""","calculation":"concat('at ', ${'$'}{park})""""))
        val s = FormState(f, "en", "alex")
        s.set("park", "Riverside")
        assertEquals("at Riverside", s.values["c"])
    }

    @Test fun an_unknown_type_or_function_is_a_gap() {
        val f = doc(q("g", "geoshape"), q("c", "calculate", ""","calculation":"pulldata('a','b','c','d')""""))
        val gaps = Supported.gaps(f)
        assertTrue(gaps.any { it.contains("geoshape") })
        assertTrue(gaps.any { it.contains("pulldata") })
    }
}
