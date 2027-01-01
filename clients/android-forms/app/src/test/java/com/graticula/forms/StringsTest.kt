package com.graticula.forms

import com.graticula.mobile.Words
import org.junit.Assert.assertEquals
import org.junit.Test

/** ADR-363 condition 5: every language has every word, and a translation keeps each `{n}` its English key has. */
class StringsTest {
    @Test fun every_language_has_every_key_and_its_placeholders() = assertEquals(emptyList<String>(), Words.wrong(Strings.languages))
}
