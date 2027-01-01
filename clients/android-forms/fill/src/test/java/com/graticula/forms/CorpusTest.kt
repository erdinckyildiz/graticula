package com.graticula.forms

import java.io.File
import java.util.TimeZone
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * ADR-363 condition 1: this app's evaluator against the expression corpus the web form's is also held to
 * (`tests/forms-corpus/expressions.json`; the web's half is `tests/studio-js/forms-corpus.test.js`). Both read one
 * file, so the two cannot disagree unseen. Every case runs, and the failures are reported together.
 */
class CorpusTest {
    private fun corpus(): File {
        var dir: File? = File("").absoluteFile
        while (dir != null) {
            val f = File(dir, "tests/forms-corpus/expressions.json")
            if (f.isFile) return f
            dir = dir.parentFile
        }
        throw AssertionError("tests/forms-corpus/expressions.json is not above ${File("").absolutePath}")
    }

    @Test fun every_case_in_the_shared_corpus() {
        val zone = TimeZone.getDefault()
        TimeZone.setDefault(TimeZone.getTimeZone("UTC"))
        try {
            val cases = JSONObject(corpus().readText()).getJSONArray("cases")
            assertTrue(cases.length() > 100)
            val wrong = mutableListOf<String>()
            for (i in 0 until cases.length()) {
                val c = cases.getJSONObject(i)
                val expr = c.getString("expr")
                val values = c.optJSONObject("values") ?: JSONObject()
                val current = c.optString("current", "")
                val scope = object : Scope {
                    override fun ref(name: String): String = when (val v = values.opt(name)) {
                        null -> ""
                        is JSONArray -> if (v.length() > 0) v.getString(0) else ""
                        else -> v.toString()
                    }
                    override fun current() = current
                    override fun all(name: String): List<String> = when (val v = values.opt(name)) {
                        null -> emptyList()
                        is JSONArray -> (0 until v.length()).map { v.getString(it) }
                        else -> listOf(v.toString())
                    }
                }
                val got = try { Expr.str(expr, scope) } catch (e: Exception) { "threw ${e.javaClass.simpleName}: ${e.message}" }
                if (got != c.getString("expect")) wrong += "$expr ${values} . = '$current' -> '$got', expected '${c.getString("expect")}'"
            }
            assertTrue("${wrong.size} of ${cases.length()} disagree with the corpus:\n" + wrong.joinToString("\n"), wrong.isEmpty())
        } finally {
            TimeZone.setDefault(zone)
        }
    }
}
