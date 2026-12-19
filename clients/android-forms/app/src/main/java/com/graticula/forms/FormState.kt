package com.graticula.forms

import org.json.JSONArray
import org.json.JSONObject
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.util.UUID

/**
 * One submission being filled in: the answers, and what the form's rules make of them.
 *
 * Relevance, calculations and validity are recomputed from all answers after every change, as `fill.js` does; a form
 * of a few hundred questions recomputes in well under a frame. A question that is not relevant keeps its answer while
 * hidden and does not send it — XLSForm's rule.
 */
class FormState(val form: FormDoc, val language: String, private val username: String) {
    val values = HashMap<String, String>()
    val touched = HashSet<String>()
    private val relevantNow = HashMap<String, Boolean>()
    private val questions = LinkedHashMap<String, Question>()
    val started: String = Expr.nowLocal()

    init {
        fun index(nodes: List<FormNode>): Unit = nodes.forEach { n ->
            when (n) {
                is Question -> questions[n.name] = n
                is Group -> index(n.body)
            }
        }
        index(form.root.body)
        questions.values.forEach { q ->
            when (q.type) {
                "start" -> values[q.name] = started
                "today" -> values[q.name] = LocalDate.now().toString()
                "username" -> values[q.name] = username
                "deviceid" -> values[q.name] = "graticula-forms"
            }
            val d = q.default
            if (d != null && q.calculation == null) {
                values[q.name] = if (d.contains("(") || d.contains("\${")) runCatching { Expr.str(d, scope(q.name)) }.getOrDefault("") else d
            }
        }
        recompute()
    }

    fun scope(self: String, choice: Choice? = null) = object : Scope {
        override fun ref(name: String) = values[name] ?: ""
        override fun current() = values[self] ?: ""
        override fun path(name: String): String =
            if (choice != null) (if (name == "name") choice.name else choice.filters[name] ?: "") else ""
    }

    fun set(name: String, value: String) {
        values[name] = value
        touched.add(name)
        recompute()
    }

    fun recompute() {
        // Twice, so a calculation that reads one further down the form settles; XLSForm forbids cycles.
        repeat(2) {
            relevantNow.clear()
            fun walk(nodes: List<FormNode>, parentShown: Boolean): Unit = nodes.forEach { n ->
                val shown = parentShown && (n.relevant == null || runCatching { Expr.bool(n.relevant!!, scope(n.name)) }.getOrDefault(true))
                relevantNow[n.name] = shown
                if (n is Group) walk(n.body, shown)
                if (n is Question && n.calculation != null && shown) {
                    values[n.name] = runCatching { Expr.str(n.calculation, scope(n.name)) }.getOrDefault("")
                        .let { if (it == "NaN") "" else it }
                }
            }
            walk(form.root.body, true)
        }
    }

    fun shown(n: FormNode) = relevantNow[n.name] ?: true

    fun required(q: Question) = flag(q.required, q.name)
    fun readOnly(q: Question) = q.calculation != null && q.type != "calculate" || flag(q.readOnly, q.name)

    private fun flag(text: String?, self: String): Boolean = when (text?.trim()?.lowercase()) {
        null, "", "no", "false", "false()" -> false
        "yes", "true", "true()" -> true
        else -> runCatching { Expr.bool(text, scope(self)) }.getOrDefault(false)
    }

    fun choices(q: Question): List<Choice> {
        val all = form.choices[q.list] ?: return emptyList()
        val filter = q.choiceFilter ?: return all
        return all.filter { c -> runCatching { Expr.bool(filter, scope(q.name, c)) }.getOrDefault(true) }
    }

    fun label(m: Map<String, String>): String = pick(m)

    fun pick(m: Map<String, String>): String =
        m[language] ?: m[""] ?: form.defaultLanguage?.let { m[it] } ?: m.values.firstOrNull() ?: ""

    /** The problem with one question's answer, in the form's words when it has them; null when there is none. */
    fun problem(q: Question): String? {
        if (!shown(q) || q.type in Supported.silent || q.type == "note") return null
        val v = values[q.name] ?: ""
        if (v.isEmpty()) {
            return if (required(q)) pick(q.requiredMessages).ifEmpty { "This question needs an answer." } else null
        }
        when (q.type) {
            "integer" -> if (v.toLongOrNull() == null) return "Enter a whole number."
            "decimal" -> if (v.toDoubleOrNull() == null) return "Enter a number."
        }
        val c = q.constraint ?: return null
        val ok = runCatching { Expr.bool(c, scope(q.name)) }.getOrDefault(true)
        return if (ok) null else pick(q.constraintMessages).ifEmpty { "This answer is not allowed." }
    }

    fun problems(): List<Pair<Question, String>> = questions.values.mapNotNull { q -> problem(q)?.let { q to it } }

    /**
     * The submission as `applyEdits` takes it (ADR-363 §5.4): one add to the form's own layer, answers under the
     * publication's column names, values converted as `fill.js` `attributeValue` converts them.
     */
    fun record(): JSONObject {
        questions.values.filter { it.type == "end" }.forEach { values[it.name] = Expr.nowLocal() }
        val layer = form.layers.firstOrNull { it.repeat.isEmpty() } ?: throw IllegalStateException("The form has no layer.")
        val attributes = JSONObject()
        attributes.put("globalid", "{" + UUID.randomUUID().toString().uppercase() + "}")
        questions.values.forEach { q ->
            if (!shown(q)) return@forEach
            val column = layer.columns[q.name] ?: return@forEach
            val v = values[q.name] ?: return@forEach
            if (v.isEmpty()) return@forEach
            attributes.put(column, attributeValue(q.type, v) ?: return@forEach)
        }
        return JSONObject()
            .put("formId", form.id)
            .put("title", form.title)
            .put("created", System.currentTimeMillis())
            .put("submitUrl", layer.submitUrl ?: layer.url)
            .put("adds", JSONArray().put(JSONObject().put("attributes", attributes)))
    }

    companion object {
        fun attributeValue(type: String, v: String): Any? = when (type) {
            "integer" -> v.toLongOrNull()
            "decimal" -> v.toDoubleOrNull()
            "date", "today" -> runCatching {
                LocalDate.parse(v.take(10)).atStartOfDay(ZoneId.systemDefault()).toInstant().toEpochMilli()
            }.getOrNull()
            "dateTime", "start", "end" -> runCatching {
                LocalDateTime.parse(v.take(19)).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()
            }.getOrNull()
            else -> v
        }
    }
}
