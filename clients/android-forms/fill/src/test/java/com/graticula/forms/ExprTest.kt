package com.graticula.forms

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ExprTest {
    private fun scope(vararg v: Pair<String, String>, self: String = "") = object : Scope {
        val m = mapOf(*v)
        override fun ref(name: String) = m[name] ?: ""
        override fun current() = self
    }

    @Test fun a_reference_compares_as_a_string_or_a_number() {
        assertTrue(Expr.bool("\${need} = 'bench'", scope("need" to "bench")))
        assertTrue(Expr.bool("\${age} >= 18", scope("age" to "21")))
        assertFalse(Expr.bool("\${age} >= 18", scope("age" to "9")))
        assertTrue(Expr.bool("\${n} = 5", scope("n" to "5.0")))
    }

    @Test fun an_empty_answer_is_not_a_number() {
        assertFalse(Expr.bool("\${age} > 0", scope()))
        assertTrue(Expr.bool("\${age} = ''", scope()))
    }

    @Test fun selected_and_count_selected_read_space_separated_choices() {
        val s = scope("issues" to "litter lights")
        assertTrue(Expr.bool("selected(\${issues}, 'lights')", s))
        assertFalse(Expr.bool("selected(\${issues}, 'bench')", s))
        assertEquals("2", Expr.str("count-selected(\${issues})", s))
    }

    @Test fun precedence_and_arithmetic() {
        assertEquals("7", Expr.str("1 + 2 * 3", scope()))
        assertEquals("2.5", Expr.str("5 div 2", scope()))
        assertEquals("1", Expr.str("7 mod 3", scope()))
        assertEquals("-3", Expr.str("-(1 + 2)", scope()))
        assertTrue(Expr.bool("1 < 2 and not(2 < 1) or false()", scope()))
    }

    @Test fun a_constraint_reads_the_current_answer() {
        assertTrue(Expr.bool(". > 0 and . < 100", scope(self = "42")))
        assertFalse(Expr.bool("string-length(.) <= 3", scope(self = "abcd")))
        assertTrue(Expr.bool("regex(., '^[A-Z]{2}[0-9]+$')", scope(self = "AB12")))
    }

    @Test fun dates_compare_as_days() {
        assertTrue(Expr.bool("\${d} < '2026-12-31'", scope("d" to "2026-12-19")))
        assertTrue(Expr.bool("\${d} <= today()", scope("d" to "2000-01-01")))
        assertEquals("2026-12-20", Expr.str("date(decimal-date-time(\${d}) + 1)", scope("d" to "2026-12-19")))
        assertEquals("19/12/2026", Expr.str("format-date(\${d}, '%d/%m/%Y')", scope("d" to "2026-12-19")))
    }

    @Test fun strings_and_conditionals() {
        assertEquals("Riverside Park!", Expr.str("concat(\${p}, '!')", scope("p" to "Riverside Park")))
        assertEquals("big", Expr.str("if(\${n} > 10, 'big', 'small')", scope("n" to "11")))
        assertEquals("x", Expr.str("coalesce(\${a}, 'x')", scope()))
        assertEquals("3", Expr.str("round(2.5)", scope()))
        assertEquals("2", Expr.str("int(2.9)", scope()))
    }

    @Test fun a_function_the_app_does_not_have_is_found_at_load() {
        val fns = HashSet<String>()
        Expr.functionsIn(Expr.parse("pulldata('x', 'y', 'z', \${a})"), fns)
        assertTrue("pulldata" in fns && "pulldata" !in Expr.functions)
    }

    @Test(expected = ExprError::class) fun broken_text_is_refused() {
        Expr.parse("\${a} = ")
    }
}
