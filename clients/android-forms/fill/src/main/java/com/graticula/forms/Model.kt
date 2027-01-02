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
) : FormNode() {
    /** A repeat that has no item until one is added, which XLSForm has no word for: a photo nobody has to take. */
    val startsEmpty: Boolean get() = parameters["none"] == "true"
}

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
    /** A select_*_from_file question's CSV, uploaded with the form; its type is read as the plain select's. */
    val file: String? = null,
    /** The longest recording an audio question takes, in seconds. */
    val maxDuration: Int? = null,
) : FormNode()

data class Choice(val name: String, val labels: Map<String, String>, val filters: Map<String, String>)

data class Layer(
    val repeat: String,
    val url: String,
    val submitUrl: String?,
    val location: String?,
    val columns: Map<String, String>,
    val attachments: List<String>,
    /** The column its GlobalIDs are in, `globalid` in a form's own layer; empty for a layer that has none. */
    val globalId: String = "globalid",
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
    /** The ground the form names for its location questions — `osm`, `topo` or `none` — or null when it names none. */
    val basemap: String? = null,
) {
    companion object {
        fun parse(text: String): FormDoc {
            val doc = JSONObject(text)
            val form = doc.getJSONObject("form")
            if (form.optString("format") != "graticula-form/1") {
                throw IllegalArgumentException(t("This form is in a format this app does not read ({0}).", form.optString("format")))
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
            // A select_*_from_file question's list is a CSV uploaded with the form. The app downloads each with the form
            // (Api.formJson) and keeps it inside the form's JSON, so it is there offline too (ADR-363 condition 4).
            doc.optJSONObject("files")?.let { f ->
                f.keys().forEach { name -> if (!choices.containsKey(name)) choices[name] = Csv.choices(f.getString(name)) }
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
                            o.optString("globalId", "globalid"),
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
                form.optStringOrNull("basemap"),
            )
        }

        private fun node(o: JSONObject): FormNode {
            val kind = o.getString("kind")
            val name = o.optString("name")
            val labels = strings(o.optJSONObject("labels"))
            val relevant = o.optStringOrNull("relevant")
            return if (kind == "question") {
                val type = o.getString("type")
                val file = if (type.endsWith("_from_file")) o.optStringOrNull("file") else null
                Question(
                    name, labels, relevant,
                    if (file != null) type.removeSuffix("_from_file") else type,
                    o.optStringOrNull("list") ?: file,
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
                    file,
                    o.optInt("maxDuration").takeIf { it > 0 },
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

/**
 * The language a form's texts are shown in: the one of its languages that is the device's, or its default, or its first
 * (ADR-363 §5.9). A form names a language as XLSForm does, "Deutsch (de)", or by its name alone, as `fill.js`
 * `formLanguageCode` reads it.
 */
object FormLanguage {
    fun code(name: String): String? = Regex("""\(([a-z]{2,3})(-[^)]*)?\)""", RegexOption.IGNORE_CASE).find(name)?.groupValues?.get(1)?.lowercase()
        ?: when {
            Regex("türkçe|turkish", RegexOption.IGNORE_CASE).containsMatchIn(name) -> "tr"
            Regex("deutsch|german", RegexOption.IGNORE_CASE).containsMatchIn(name) -> "de"
            Regex("español|espanol|spanish", RegexOption.IGNORE_CASE).containsMatchIn(name) -> "es"
            Regex("english|ingilizce", RegexOption.IGNORE_CASE).containsMatchIn(name) -> "en"
            Regex("العربية|arabic", RegexOption.IGNORE_CASE).containsMatchIn(name) -> "ar"
            Regex("हिन्दी|हिंदी|hindi", RegexOption.IGNORE_CASE).containsMatchIn(name) -> "hi"
            else -> name.lowercase().takeIf { it.length in 2..3 }
        }

    fun pick(form: FormDoc, device: String): String =
        form.languages.firstOrNull { code(it) == device } ?: form.defaultLanguage?.takeIf { it in form.languages } ?: form.languages.firstOrNull() ?: ""
}

fun JSONObject.optStringOrNull(key: String): String? = if (isNull(key)) null else optString(key).ifEmpty { null }

fun JSONArray?.toStrings(): List<String> = if (this == null) emptyList() else (0 until length()).map { getString(it) }

/** A CSV list as XLSForm reads one: a header row, then name, label (or label::language) and filter columns. */
object Csv {
    fun rows(text: String): List<List<String>> {
        val out = ArrayList<List<String>>()
        var row = ArrayList<String>()
        val cell = StringBuilder()
        var quoted = false
        var i = 0
        val s = text.removePrefix("\uFEFF")
        while (i < s.length) {
            val c = s[i]
            if (quoted) {
                if (c == '"' && i + 1 < s.length && s[i + 1] == '"') { cell.append('"'); i++ }
                else if (c == '"') quoted = false
                else cell.append(c)
            } else when (c) {
                '"' -> quoted = true
                ',' -> { row.add(cell.toString()); cell.setLength(0) }
                '\r' -> {}
                '\n' -> { row.add(cell.toString()); cell.setLength(0); out.add(row); row = ArrayList() }
                else -> cell.append(c)
            }
            i++
        }
        if (cell.isNotEmpty() || row.isNotEmpty()) { row.add(cell.toString()); out.add(row) }
        return out.filter { r -> r.any { it.isNotBlank() } }
    }

    fun choices(text: String): List<Choice> {
        val all = rows(text)
        if (all.isEmpty()) return emptyList()
        val head = all[0].map { it.trim() }
        val at = head.indexOf("name")
        if (at < 0) return emptyList()
        return all.drop(1).mapNotNull { r ->
            val name = r.getOrNull(at)?.trim().orEmpty()
            if (name.isEmpty()) return@mapNotNull null
            val labels = HashMap<String, String>()
            val filters = HashMap<String, String>()
            head.forEachIndexed { i, h ->
                val v = r.getOrNull(i).orEmpty()
                when {
                    h == "label" -> labels[""] = v
                    h.startsWith("label::") -> labels[h.removePrefix("label::")] = v
                    h != "name" && h.isNotEmpty() -> filters[h] = v
                }
            }
            Choice(name, labels, filters)
        }
    }
}

/** The question types this app renders (ADR-363 §5.6): every type the web form has. */
object Supported {
    val shown = setOf(
        "text", "integer", "decimal", "range", "select_one", "select_multiple", "date", "time", "dateTime", "note",
        "acknowledge", "geopoint", "geotrace", "geoshape", "barcode", "image", "rank", "audio", "video", "file",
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
                        expr(n.repeatCount, n.name)
                        walk(n.body)
                    }
                    is Question -> {
                        if (n.type !in all) out.add(t("“{0}”, a {1} question", plain(n.labels[""] ?: n.labels.values.firstOrNull() ?: n.name), n.type))
                        if (n.file != null && form.choices[n.file].isNullOrEmpty()) out.add(t("The list {0}, which was not uploaded with the form or could not be read", n.file))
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
