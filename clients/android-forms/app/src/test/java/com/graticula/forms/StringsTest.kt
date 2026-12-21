package com.graticula.forms

import org.junit.Assert.assertTrue
import org.junit.Test

/** ADR-363 condition 5: every language has every word, and a translation keeps each `{n}` its English key has. */
class StringsTest {
    private val slot = Regex("""\{\d+\}""")

    @Test fun every_language_has_every_key_and_its_placeholders() {
        val all = Strings.languages
        val keys = all.values.flatMap { it.keys }.toSet()
        val wrong = mutableListOf<String>()
        for ((lang, words) in all) {
            for (k in keys) {
                val v = words[k]
                if (v == null) { wrong += "$lang lacks \"$k\""; continue }
                if (slot.findAll(k).map { it.value }.toSet() != slot.findAll(v).map { it.value }.toSet()) wrong += "$lang \"$k\" -> \"$v\""
            }
        }
        assertTrue(wrong.joinToString("\n"), wrong.isEmpty())
    }
}
