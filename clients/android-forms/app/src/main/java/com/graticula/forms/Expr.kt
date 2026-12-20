package com.graticula.forms

import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.temporal.ChronoUnit
import java.util.UUID
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.floor
import kotlin.math.pow
import kotlin.math.sqrt

/**
 * The XLSForm expression language — XPath 1.0 with ODK's functions — as far as ADR-363 §5.6's first slice needs it.
 *
 * The web form's evaluator is `wwwroot/forms/xlsform-eval.js`; this is a second one, and ADR-363 condition 1 is what keeps
 * the two from disagreeing unseen. An expression this one cannot parse throws [ExprError] at load, so the form is refused
 * rather than filled in with a rule silently ignored.
 */
class ExprError(message: String) : Exception(message)

/** What an expression reads: `${name}`, `.`, and a bare name (a choice's column inside a choice_filter). */
interface Scope {
    fun ref(name: String): String
    fun current(): String
    fun path(name: String): String = throw ExprError("A path ($name) is not something this app reads here.")
    /** Every answer to `name` in the submission, across a repeat's items: what count() and sum() read. */
    fun all(name: String): List<String> = listOf(ref(name))
}

sealed class Node {
    data class Lit(val v: Any) : Node()
    data class Ref(val name: String) : Node()
    object Current : Node()
    data class Path(val name: String) : Node()
    data class Neg(val e: Node) : Node()
    data class Bin(val op: String, val l: Node, val r: Node) : Node()
    data class Call(val fn: String, val args: List<Node>) : Node()
}

object Expr {
    private val cache = HashMap<String, Node>()

    fun parse(text: String): Node = cache.getOrPut(text) { Parser(tokenize(text)).parseAll() }

    fun eval(text: String, scope: Scope): Any = evaluate(parse(text), scope)

    fun bool(text: String, scope: Scope): Boolean = toBool(eval(text, scope))

    fun str(text: String, scope: Scope): String = toStr(eval(text, scope))

    /** The functions this evaluator knows; a form calling another is refused at load. */
    val functions = setOf(
        "if", "not", "true", "false", "boolean", "boolean-from-string", "number", "int", "string", "round", "floor",
        "ceiling", "abs", "pow", "sqrt", "min", "max", "concat", "string-length", "contains", "starts-with",
        "ends-with", "substr", "substring", "substring-before", "substring-after", "normalize-space", "translate",
        "selected", "count-selected", "selected-at", "join", "coalesce", "today", "now", "date", "decimal-date-time",
        "date-time", "format-date", "format-date-time", "regex", "uuid", "once", "position", "jr:choice-name", "count", "sum"
    )

    fun functionsIn(n: Node, out: MutableSet<String>) {
        when (n) {
            is Node.Call -> { out.add(n.fn); n.args.forEach { functionsIn(it, out) } }
            is Node.Bin -> { functionsIn(n.l, out); functionsIn(n.r, out) }
            is Node.Neg -> functionsIn(n.e, out)
            else -> {}
        }
    }

    // ------------------------------------------------------------------------------------------------ tokens

    private sealed class Tok {
        data class Num(val v: Double) : Tok()
        data class Str(val v: String) : Tok()
        data class Ref(val name: String) : Tok()
        data class Name(val v: String) : Tok()
        data class Op(val v: String) : Tok()
    }

    private fun tokenize(s: String): List<Tok> {
        val out = ArrayList<Tok>()
        var i = 0
        while (i < s.length) {
            val c = s[i]
            when {
                c.isWhitespace() -> i++
                c == '$' && i + 1 < s.length && s[i + 1] == '{' -> {
                    val end = s.indexOf('}', i)
                    if (end < 0) throw ExprError("An unclosed \${ in: $s")
                    out.add(Tok.Ref(s.substring(i + 2, end).trim())); i = end + 1
                }
                c == '\'' || c == '"' -> {
                    val end = s.indexOf(c, i + 1)
                    if (end < 0) throw ExprError("An unclosed quote in: $s")
                    out.add(Tok.Str(s.substring(i + 1, end))); i = end + 1
                }
                c.isDigit() || (c == '.' && i + 1 < s.length && s[i + 1].isDigit()) -> {
                    var j = i
                    while (j < s.length && (s[j].isDigit() || s[j] == '.')) j++
                    out.add(Tok.Num(s.substring(i, j).toDouble())); i = j
                }
                c == '.' -> { out.add(Tok.Op(".")); i++ }
                c == '!' && i + 1 < s.length && s[i + 1] == '=' -> { out.add(Tok.Op("!=")); i += 2 }
                c == '<' || c == '>' -> {
                    if (i + 1 < s.length && s[i + 1] == '=') { out.add(Tok.Op("$c=")); i += 2 } else { out.add(Tok.Op("$c")); i++ }
                }
                c in "=+-*(),|" -> { out.add(Tok.Op(c.toString())); i++ }
                c.isLetter() || c == '_' -> {
                    var j = i
                    while (j < s.length && (s[j].isLetterOrDigit() || s[j] in "_-:.")) j++
                    // A trailing '-' or '.' belongs to the operator after the name, not to it.
                    while (j > i + 1 && s[j - 1] in "-.") j--
                    out.add(Tok.Name(s.substring(i, j))); i = j
                }
                else -> throw ExprError("Unexpected '$c' in: $s")
            }
        }
        return out
    }

    private class Parser(val t: List<Tok>) {
        var p = 0
        fun peekOp(vararg ops: String): String? {
            val k = t.getOrNull(p) ?: return null
            if (k is Tok.Op && k.v in ops) return k.v
            if (k is Tok.Name && k.v in ops) return k.v
            if (k is Tok.Op && k.v == "*" && "*" in ops) return "*"
            return null
        }

        fun parseAll(): Node {
            if (t.isEmpty()) throw ExprError("An empty expression.")
            val n = or()
            if (p != t.size) throw ExprError("Unexpected text after position $p.")
            return n
        }

        fun or(): Node { var l = and(); while (peekOp("or") != null) { p++; l = Node.Bin("or", l, and()) }; return l }
        fun and(): Node { var l = eq(); while (peekOp("and") != null) { p++; l = Node.Bin("and", l, eq()) }; return l }
        fun eq(): Node { var l = rel(); while (true) { val o = peekOp("=", "!=") ?: return l; p++; l = Node.Bin(o, l, rel()) } }
        fun rel(): Node { var l = add(); while (true) { val o = peekOp("<", "<=", ">", ">=") ?: return l; p++; l = Node.Bin(o, l, add()) } }
        fun add(): Node { var l = mul(); while (true) { val o = peekOp("+", "-") ?: return l; p++; l = Node.Bin(o, l, mul()) } }
        fun mul(): Node { var l = unary(); while (true) { val o = peekOp("*", "div", "mod") ?: return l; p++; l = Node.Bin(o, l, unary()) } }
        fun unary(): Node = if (peekOp("-") != null) { p++; Node.Neg(unary()) } else primary()

        fun primary(): Node {
            val k = t.getOrNull(p++) ?: throw ExprError("The expression ends too early.")
            return when (k) {
                is Tok.Num -> Node.Lit(k.v)
                is Tok.Str -> Node.Lit(k.v)
                is Tok.Ref -> Node.Ref(k.name)
                is Tok.Op -> when (k.v) {
                    "." -> Node.Current
                    "(" -> { val e = or(); expect(")"); e }
                    else -> throw ExprError("Unexpected '${k.v}'.")
                }
                is Tok.Name -> {
                    val next = t.getOrNull(p)
                    if (next is Tok.Op && next.v == "(") {
                        p++
                        val args = ArrayList<Node>()
                        if (!(t.getOrNull(p) is Tok.Op && (t[p] as Tok.Op).v == ")")) {
                            args.add(or())
                            while (t.getOrNull(p) is Tok.Op && (t[p] as Tok.Op).v == ",") { p++; args.add(or()) }
                        }
                        expect(")")
                        Node.Call(k.v, args)
                    } else Node.Path(k.v)
                }
            }
        }

        fun expect(op: String) {
            val k = t.getOrNull(p++)
            if (!(k is Tok.Op && k.v == op)) throw ExprError("Expected '$op'.")
        }
    }

    // ------------------------------------------------------------------------------------------------ values

    private val dateRx = Regex("""^\d{4}-\d{2}-\d{2}$""")
    private val xpathNumber = Regex("""^-?(\d+(\.\d*)?|\.\d+)$""")
    private val dateTimeRx = Regex("""^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}.*$""")

    fun toNum(v: Any): Double = when (v) {
        is Double -> v
        is Boolean -> if (v) 1.0 else 0.0
        else -> {
            val s = v.toString().trim()
            when {
                s.isEmpty() -> Double.NaN
                dateRx.matches(s) -> LocalDate.parse(s).toEpochDay().toDouble()
                dateTimeRx.matches(s) -> runCatching { decimalDateTime(s) }.getOrDefault(Double.NaN)
                // XPath 1.0's Number: digits with an optional point and a leading minus; no exponent, no
                // Infinity (the shared corpus, JavaRosa's vectors).
                xpathNumber.matches(s) -> s.toDouble()
                else -> Double.NaN
            }
        }
    }

    fun toStr(v: Any): String = when (v) {
        is Double -> if (v.isNaN()) "NaN" else if (v == floor(v) && abs(v) < 1e15) v.toLong().toString() else v.toString()
        is Boolean -> if (v) "true" else "false"
        else -> v.toString()
    }

    fun toBool(v: Any): Boolean = when (v) {
        is Boolean -> v
        is Double -> !v.isNaN() && v != 0.0
        else -> v.toString().isNotEmpty()
    }

    private fun decimalDateTime(s: String): Double {
        val local = LocalDateTime.parse(s.take(19).let { if (it.length == 16) "$it:00" else it })
        return local.atZone(ZoneId.systemDefault()).toInstant().toEpochMilli() / 86_400_000.0
    }

    private fun compare(op: String, a: Any, b: Any): Boolean {
        if (op == "=" || op == "!=") {
            val eq = when {
                a is Boolean || b is Boolean -> toBool(a) == toBool(b)
                a is Double || b is Double -> toNum(a) == toNum(b)
                else -> toStr(a) == toStr(b)
            }
            return if (op == "=") eq else !eq
        }
        val x = toNum(a); val y = toNum(b)
        return when (op) { "<" -> x < y; "<=" -> x <= y; ">" -> x > y; else -> x >= y }
    }

    private fun evaluate(n: Node, s: Scope): Any = when (n) {
        is Node.Lit -> n.v
        is Node.Ref -> s.ref(n.name)
        is Node.Current -> s.current()
        is Node.Path -> s.path(n.name)
        is Node.Neg -> -toNum(evaluate(n.e, s))
        is Node.Bin -> when (n.op) {
            "or" -> toBool(evaluate(n.l, s)) || toBool(evaluate(n.r, s))
            "and" -> toBool(evaluate(n.l, s)) && toBool(evaluate(n.r, s))
            "=", "!=", "<", "<=", ">", ">=" -> compare(n.op, evaluate(n.l, s), evaluate(n.r, s))
            "+" -> toNum(evaluate(n.l, s)) + toNum(evaluate(n.r, s))
            "-" -> toNum(evaluate(n.l, s)) - toNum(evaluate(n.r, s))
            "*" -> toNum(evaluate(n.l, s)) * toNum(evaluate(n.r, s))
            "div" -> toNum(evaluate(n.l, s)) / toNum(evaluate(n.r, s))
            "mod" -> toNum(evaluate(n.l, s)) % toNum(evaluate(n.r, s))
            else -> throw ExprError("Unknown operator ${n.op}.")
        }
        is Node.Call -> call(n.fn, n.args, s)
    }

    // A multi-select answer: XForms separates the choices with spaces, this product (as Survey123) with commas, and a
    // choice name holds neither, so both are separators, as in the web form's evaluator.
    private fun words(v: Any) = toStr(v).split(Regex("[\\s,]+")).filter { it.isNotEmpty() }

    private fun call(fn: String, a: List<Node>, s: Scope): Any {
        // A reference to a repeat, or to a question inside one, is a node-set to these: every item's answer.
        if ((fn == "count" || fn == "sum" || ((fn == "max" || fn == "min") && a.size == 1)) && a.size == 1 && a[0] is Node.Ref) {
            val all = s.all((a[0] as Node.Ref).name)
            val nums = all.map { toNum(it) }.filter { !it.isNaN() }
            return when (fn) {
                "count" -> all.size.toDouble()
                "sum" -> nums.sum()
                "max" -> nums.maxOrNull() ?: Double.NaN
                else -> nums.minOrNull() ?: Double.NaN
            }
        }
        fun arg(i: Int): Any = evaluate(a[i], s)
        fun str(i: Int) = toStr(arg(i))
        fun num(i: Int) = toNum(arg(i))
        return when (fn) {
            "if" -> if (toBool(arg(0))) arg(1) else arg(2)
            "not" -> !toBool(arg(0))
            "true" -> true
            "false" -> false
            "boolean" -> toBool(arg(0))
            "boolean-from-string" -> str(0).let { it == "true" || it == "1" }
            "number" -> num(0)
            "int" -> num(0).let { if (it.isNaN()) it else (if (it < 0) ceil(it) else floor(it)) }
            "string" -> str(0)
            "round" -> {
                val digits = if (a.size > 1) num(1).toInt() else 0
                val f = 10.0.pow(digits)
                floor(num(0) * f + 0.5) / f
            }
            "floor" -> floor(num(0))
            "ceiling" -> ceil(num(0))
            "abs" -> abs(num(0))
            "pow" -> num(0).pow(num(1))
            "sqrt" -> sqrt(num(0))
            "min" -> a.indices.map { num(it) }.minOrNull() ?: Double.NaN
            "max" -> a.indices.map { num(it) }.maxOrNull() ?: Double.NaN
            "concat" -> a.indices.joinToString("") { str(it) }
            "string-length" -> (if (a.isEmpty()) s.current() else str(0)).length.toDouble()
            "contains" -> str(0).contains(str(1))
            "starts-with" -> str(0).startsWith(str(1))
            "ends-with" -> str(0).endsWith(str(1))
            "substr", "substring" -> {
                val text = str(0)
                if (fn == "substr") {
                    // ODK's substr: zero-based, end excluded, and a negative index counts from the end.
                    fun at(x: Double): Int { val i = x.toInt(); return (if (i < 0) text.length + i else i).coerceIn(0, text.length) }
                    val from = at(num(1))
                    val to = if (a.size > 2) at(num(2)).coerceAtLeast(from) else text.length
                    text.substring(from, to)
                } else {
                    // XPath 1.0: the characters whose one-based position p has round(start) <= p < round(start) + round(length).
                    val start = floor(num(1) + 0.5)
                    val end = if (a.size > 2) start + floor(num(2) + 0.5) else Double.POSITIVE_INFINITY
                    if (start.isNaN() || end.isNaN()) "" else
                        text.filterIndexed { i, _ -> (i + 1).toDouble().let { p -> p >= start && p < end } }
                }
            }
            "substring-before" -> str(0).substringBefore(str(1), "")
            "substring-after" -> str(0).substringAfter(str(1), "")
            "normalize-space" -> str(0).trim().replace(Regex("\\s+"), " ")
            "translate" -> {
                val from = str(1); val to = str(2)
                str(0).mapNotNull { c -> val i = from.indexOf(c); if (i < 0) c else to.getOrNull(i) }.joinToString("")
            }
            "selected" -> str(1).trim() in words(arg(0))
            "count-selected" -> words(arg(0)).size.toDouble()
            "selected-at" -> words(arg(0)).getOrNull(num(1).toInt()) ?: ""
            "join" -> a.drop(1).indices.joinToString(str(0)) { str(it + 1) }
            "coalesce" -> str(0).ifEmpty { str(1) }
            "today" -> LocalDate.now().toString()
            "now" -> LocalDateTime.now().truncatedTo(ChronoUnit.SECONDS).toString()
            "date" -> arg(0).let { v ->
                if (v is Double) LocalDate.ofEpochDay(floor(v).toLong()).toString() else toStr(v).take(10)
            }
            "decimal-date-time" -> num(0)
            "date-time" -> arg(0).let { v ->
                if (v is Double) LocalDateTime.ofEpochSecond(floor(v * 86400).toLong(), 0, java.time.ZoneOffset.UTC).toString() else toStr(v)
            }
            "format-date", "format-date-time" -> formatDate(str(0), str(1))
            "regex" -> Regex(str(1)).containsMatchIn(str(0))
            "uuid" -> UUID.randomUUID().toString()
            "once" -> s.current().ifEmpty { str(0) }
            "position" -> 1.0
            "count" -> if (a.isEmpty()) 0.0 else 1.0
            "sum" -> num(0)
            "jr:choice-name" -> str(0)
            else -> throw ExprError("The function $fn() is not in this app yet.")
        }
    }

    private fun formatDate(value: String, pattern: String): String {
        if (value.isEmpty()) return ""
        val dt = runCatching {
            if (dateRx.matches(value)) LocalDate.parse(value).atStartOfDay() else LocalDateTime.parse(value.take(19))
        }.getOrNull() ?: return ""
        val sb = StringBuilder()
        var i = 0
        while (i < pattern.length) {
            val c = pattern[i]
            if (c == '%' && i + 1 < pattern.length) {
                sb.append(
                    when (pattern[i + 1]) {
                        'Y' -> dt.year.toString()
                        'y' -> "%02d".format(dt.year % 100)
                        'm' -> "%02d".format(dt.monthValue)
                        'n' -> dt.monthValue.toString()
                        'd' -> "%02d".format(dt.dayOfMonth)
                        'e' -> dt.dayOfMonth.toString()
                        'H' -> "%02d".format(dt.hour)
                        'h' -> dt.hour.toString()
                        'M' -> "%02d".format(dt.minute)
                        'S' -> "%02d".format(dt.second)
                        'b' -> dt.format(DateTimeFormatter.ofPattern("MMM"))
                        'a' -> dt.format(DateTimeFormatter.ofPattern("EEE"))
                        else -> pattern[i + 1].toString()
                    }
                )
                i += 2
            } else { sb.append(c); i++ }
        }
        return sb.toString()
    }

    /** Today's date and a time as the form stores them: ISO, local, no zone — as `fill.js` does. */
    fun nowLocal(): String = LocalDateTime.now().truncatedTo(ChronoUnit.SECONDS).toString()
    fun timeOf(t: LocalTime): String = t.truncatedTo(ChronoUnit.SECONDS).toString().let { if (it.length == 5) "$it:00" else it }
}
