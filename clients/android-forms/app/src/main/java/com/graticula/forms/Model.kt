package com.graticula.forms

import org.json.JSONArray
import org.json.JSONObject

/**
 * `graticula-form/1`, as `GET /forms/{id}/form.json` answers it (ADR-363 §5.4) — the same model `fill.js` reads.
 */
sealed class FormNode {
    abstract val name: String
    abstract val labels: Map<String, String>
    abstract val relevant: String?
}

data class Group(
    override val name: String,
    override val labels: Map<String, String>,
    override val relevant: String?,
    val repeat: Boolean,
    val body: List<FormNode>,
    val parameters: Map<String, String> = emptyMap(),
    val repeatCount: String? = null,
) : FormNode()

data class Question(
    override val name: String,
    override val labels: Map<String, String>,
    override val relevant: String?,
    val type: String,
    val list: String?,
    val hints: Map<String, String>,
    val required: String?,
    val requiredMessages: Map<String, String>,
    val constraint: String?,
    val constraintMessages: Map<String, String>,
    val calculation: String?,
    val default: String?,
    val readOnly: String?,
    val choiceFilter: String?,
    val appearance: List<String>,
    val parameters: Map<String, String>,
) : FormNode()

data class Choice(val name: String, val labels: Map<String, String>, val filters: Map<String, String>)

data class Layer(
    val repeat: String,
    val url: String,
    val submitUrl: String?,
    val location: String?,
    val columns: Map<String, String>,
    val attachments: List<String>,
)

data class FormDoc(
    val id: String,
    val title: String,
    val defaultLanguage: String?,
    val languages: List<String>,
    val root: Group,
    val choices: Map<String, List<Choice>>,
    val layers: List<Layer>,
    val thankYou: String?,
    val raw: String,
) {
    companion object {
        fun parse(text: String): FormDoc {
            val doc = JSONObject(text)
            val form = doc.getJSONObject("form")
            if (form.optString("format") != "graticula-form/1") {
                throw IllegalArgumentException("This form is in a format this app does not read (${form.optString("format")}).")
            }
            val choices = HashMap<String, List<Choice>>()
            form.optJSONObject("choices")?.let { c ->
                c.keys().forEach { list ->
                    val arr = c.getJSONArray(list)
                    choices[list] = (0 until arr.length()).map { i ->
                        val o = arr.getJSONObject(i)
                        Choice(o.getString("name"), strings(o.optJSONObject("labels")), strings(o.optJSONObject("filters")))
                    }
                }
            }
            val pub = doc.optJSONObject("publication")
            val layers = ArrayList<Layer>()
            pub?.optJSONArray("layers")?.let { arr ->
                for (i in 0 until arr.length()) {
                    val o = arr.getJSONObject(i)
                    layers.add(
                        Layer(
                            o.optString("repeat"),
                            o.getString("url"),
                            o.optStringOrNull("submitUrl"),
                            o.optStringOrNull("location"),
                            strings(o.optJSONObject("columns")),
                            o.optJSONArray("attachments").toStrings(),
                        )
                    )
                }
            }
            return FormDoc(
                doc.getString("id"),
                doc.optString("title").ifEmpty { form.optString("title") },
                form.optStringOrNull("defaultLanguage"),
                form.optJSONArray("languages").toStrings(),
                node(form.getJSONObject("root")) as Group,
                choices,
                layers,
                form.optStringOrNull("thankYou"),
                text,
            )
        }

        private fun node(o: JSONObject): FormNode {
            val kind = o.getString("kind")
            val name = o.optString("name")
            val labels = strings(o.optJSONObject("labels"))
            val relevant = o.optStringOrNull("relevant")
            return if (kind == "question") {
                Question(
                    name, labels, relevant,
                    o.getString("type"),
                    o.optStringOrNull("list"),
                    strings(o.optJSONObject("hints")),
                    o.optStringOrNull("required"),
                    strings(o.optJSONObject("requiredMessages")),
                    o.optStringOrNull("constraint"),
                    strings(o.optJSONObject("constraintMessages")),
                    o.optStringOrNull("calculation"),
                    o.optStringOrNull("default"),
                    o.optStringOrNull("readOnly"),
                    o.optStringOrNull("choiceFilter"),
                    o.optJSONArray("appearance").toStrings(),
                    strings(o.optJSONObject("parameters")),
                )
            } else {
                val body = o.optJSONArray("body")
                Group(name, labels, relevant, kind == "repeat", (0 until (body?.length() ?: 0)).map { node(body!!.getJSONObject(it)) },
                    strings(o.optJSONObject("parameters")), o.optStringOrNull("repeatCount"))
            }
        }

        private fun strings(o: JSONObject?): Map<String, String> {
            if (o == null) return emptyMap()
            val m = LinkedHashMap<String, String>()
            o.keys().forEach { k -> if (!o.isNull(k)) m[k] = o.get(k).toString() }
            return m
        }
    }
}

fun JSONObject.optStringOrNull(key: String): String? = if (isNull(key)) null else optString(key).ifEmpty { null }

fun JSONArray?.toStrings(): List<String> = if (this == null) emptyList() else (0 until length()).map { getString(it) }

/** The question types ADR-363 §5.6's first slice renders. */
object Supported {
    val shown = setOf(
        "text", "integer", "decimal", "range", "select_one", "select_multiple", "date", "time", "dateTime", "note",
        "acknowledge", "geopoint", "image",
    )
    val silent = setOf("calculate", "hidden", "start", "end", "today", "username", "email", "deviceid")
    val all = shown + silent

    /** Every reason this app cannot fill the form in, in words; empty when it can. */
    fun gaps(form: FormDoc): List<String> {
        val out = LinkedHashSet<String>()
        val fns = HashSet<String>()
        fun expr(text: String?, where: String) {
            if (text.isNullOrBlank() || text == "yes" || text == "no") return
            try { Expr.functionsIn(Expr.parse(text), fns) } catch (e: ExprError) { out.add("$where: ${e.message}") }
        }
        fun walk(nodes: List<FormNode>) {
            nodes.forEach { n ->
                expr(n.relevant, n.name)
                when (n) {
                    is Group -> {
                        if (n.repeatCount != null) out.add(t("A repeat with a set number of items ({0})", n.name))
                        walk(n.body)
                    }
                    is Question -> {
                        if (n.type !in all) out.add(t("“{0}”, a {1} question", plain(n.labels[""] ?: n.labels.values.firstOrNull() ?: n.name), n.type))
                        if (n.type == "image" && n.appearance.any { it == "draw" || it == "annotate" }) out.add(t("Drawing on a picture ({0})", n.name))
                        listOf(n.required, n.constraint, n.calculation, n.readOnly, n.choiceFilter).forEach { expr(it, n.name) }
                        if (n.default?.contains("(") == true || n.default?.contains("\${") == true) expr(n.default, n.name)
                    }
                }
            }
        }
        walk(form.root.body)
        (fns - Expr.functions).forEach { out.add(t("The function {0}()", it)) }
        return out.toList()
    }
}
