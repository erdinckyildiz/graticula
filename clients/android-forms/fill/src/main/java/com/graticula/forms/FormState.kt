package com.graticula.forms

import kotlin.math.floor

import org.json.JSONArray
import org.json.JSONObject
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.util.UUID

/**
 * One row being filled in: the form's root, or one item of a repeat. Each has its own answers and its own GlobalID,
 * and becomes one row of the layer its repeat was published to — as `fill.js` builds them.
 */
class Instance(val group: Group, val parent: Instance?, val id: String = "{" + UUID.randomUUID().toString().uppercase() + "}") {
    val values = HashMap<String, String>()
    val touched = HashSet<String>()
    val repeats = HashMap<String, MutableList<Instance>>()
    val shown = HashMap<String, Boolean>()

    /** A question's answer here, or in the item or form around this one — XLSForm's `${name}` from inside a repeat. */
    fun lookup(name: String): String? = values[name] ?: parent?.lookup(name)

    /** Every answer to `name` below this instance: `count()` and `sum()` read a repeat's questions this way. */
    fun all(name: String): List<String> {
        val out = ArrayList<String>()
        values[name]?.let { out.add(it) }
        repeats.values.forEach { items -> items.forEach { out.addAll(it.all(name)) } }
        return out
    }

    /** This item and each item around it answered: an untouched item inside an answered one is still not sent. */
    fun answeredUp(): Boolean = parent == null || (answered() && parent.answeredUp())

    fun answered(): Boolean = touched.any { (values[it] ?: "").isNotEmpty() } || repeats.values.any { l -> l.any { it.answered() } }
}

/** What a form's own rules, calculated elsewhere, say of one question, group or note: a web map form's Arcade (ADR-399 §5.3). */
data class Rule(val visible: Boolean = true, val required: Boolean? = null, val editable: Boolean? = null, val label: String? = null, val choices: List<Choice>? = null)

/** The row that is being changed: its object id, and its answers as they were. */
class Editing(val oid: Long, val oidField: String, val before: Map<String, String>)

/** A photo, a signature or a file the person attached; kept as a file in the app's storage until it is sent. */
data class Attached(val path: String, val name: String, val type: String)

/**
 * One submission being filled in: the answers, and what the form's rules make of them.
 *
 * Relevance, calculations and validity are recomputed from all answers after every change, as `fill.js` does. A
 * question that is not relevant keeps its answer while hidden and does not send it — XLSForm's rule.
 */
class FormState(val form: FormDoc, val language: String, private val username: String, private val device: String = "graticula-forms") {
    val root = Instance(form.root, null)
    val files = HashMap<String, MutableMap<String, Attached>>() // instance id -> question -> file
    val started: String = Expr.nowLocal()
    private val repeatNames = HashSet<String>()
    /** Rules by the name of what they are about, empty for a form that has none but its own. */
    var rules: Map<String, Rule> = emptyMap()
        set(v) { field = v; recompute() }
    /** Whether something else than this decides what is shown: what it hides it empties itself. */
    var ruled = false
    var editing: Editing? = null
    private var fixedPlace = false

    init {
        fun index(nodes: List<FormNode>): Unit = nodes.forEach { n -> if (n is Group) { if (n.repeat) repeatNames.add(n.name); index(n.body) } }
        index(form.root.body)
        prepare(root)
        recompute()
    }

    /** A new instance's first answers: metadata, defaults, and one item in each repeat — Survey123's and fill.js's start. */
    private fun prepare(inst: Instance) {
        fun walk(nodes: List<FormNode>): Unit = nodes.forEach { n ->
            when (n) {
                is Question -> {
                    when (n.type) {
                        "start" -> inst.values[n.name] = started
                        "today" -> inst.values[n.name] = LocalDate.now().toString()
                        "username" -> inst.values[n.name] = username
                        "deviceid" -> inst.values[n.name] = device
                    }
                    val d = n.default
                    if (d != null && n.calculation == null) {
                        inst.values[n.name] = if (d.contains("(") || d.contains("\${")) runCatching { Expr.str(d, scope(inst, n.name)) }.getOrDefault("") else d
                        // XLSForm writes a multi-select default with spaces; the answer is kept with commas, as fill.js keeps it.
                        if (n.type == "select_multiple") inst.values[n.name] = inst.values[n.name].orEmpty().split(Regex("[\\s,]+")).filter { it.isNotEmpty() }.joinToString(",")
                    }
                }
                is Group -> if (n.repeat) {
                    // A repeat_count's items are made by the count (recompute), as fill.js makes them.
                    inst.repeats[n.name] = if (n.repeatCount != null || n.startsEmpty) mutableListOf() else mutableListOf(Instance(n, inst).also { prepare(it) })
                } else walk(n.body)
            }
        }
        walk(inst.group.body)
    }

    fun addItem(parent: Instance, repeat: Group): Instance {
        val item = Instance(repeat, parent).also { prepare(it) }
        parent.repeats.getOrPut(repeat.name) { mutableListOf() }.add(item)
        recompute()
        return item
    }

    fun removeItem(parent: Instance, repeat: Group, item: Instance) {
        parent.repeats[repeat.name]?.remove(item)
        files.remove(item.id)
        recompute()
    }

    fun scope(inst: Instance, self: String, choice: Choice? = null) = object : Scope {
        override fun ref(name: String): String = inst.lookup(name) ?: if (name in repeatNames) countOf(inst, name) else ""
        override fun current() = inst.values[self] ?: ""
        override fun path(name: String): String =
            if (choice != null) (if (name == "name") choice.name else choice.filters[name] ?: "") else ""
        override fun all(name: String): List<String> =
            if (name in repeatNames) List(countOf(inst, name).toInt()) { "" } else top(inst).all(name)
    }

    /** The questions of the form itself, groups opened and repeats left closed: the ones one row answers. */
    private fun ownQuestions(): List<Question> {
        fun walk(nodes: List<FormNode>): List<Question> = nodes.flatMap { n -> if (n is Question) listOf(n) else if ((n as Group).repeat) emptyList() else walk(n.body) }
        return walk(root.group.body)
    }

    /**
     * Answers given before the person gives any: what a new feature starts with, by question, and where it is. They are not the person's
     * own yet, so leaving the form at once loses nothing.
     */
    fun begin(start: JSONObject, place: String?) {
        ownQuestions().forEach { q -> if (start.has(q.name) && !start.isNull(q.name)) root.values[q.name] = answerOf(q, start.get(q.name)) }
        form.layers.firstOrNull { it.repeat.isEmpty() }?.location?.let { name -> if (place != null) { root.values[name] = place; root.touched.add(name) } }
        recompute()
    }

    /** One row of the form's layer put back into its questions, to be changed; what its repeats hold stays as it is. */
    fun edit(attributes: JSONObject, place: String?, oid: Long, oidField: String) {
        val layer = form.layers.first { it.repeat.isEmpty() }
        root.repeats.clear()
        val before = HashMap<String, String>()
        ownQuestions().forEach { q ->
            val column = layer.columns[q.name]
            val v = if (q.name == layer.location) place ?: "" else if (column == null || attributes.isNull(column)) "" else answerOf(q, attributes.get(column))
            root.values[q.name] = v; before[q.name] = v
        }
        editing = Editing(oid, oidField, before)
        // A place one answer cannot hold, a line of two parts for one, is neither asked nor changed.
        fixedPlace = place == null
        recompute()
    }

    /** Whether anything is different from the row being changed. */
    fun changed(): Boolean = editing?.let { e -> files[root.id]?.isNotEmpty() == true || ownQuestions().any { it.type !in Supported.silent && (root.values[it.name] ?: "") != (e.before[it.name] ?: "") } } ?: root.answered()

    /** The row's answers as the layer's attributes, each column there and null where nothing was answered: what Arcade reads. */
    fun attributes(): JSONObject {
        val layer = form.layers.first { it.repeat.isEmpty() }
        val o = JSONObject()
        ownQuestions().forEach { q -> val column = layer.columns[q.name] ?: return@forEach; o.put(column, (root.values[q.name] ?: "").ifEmpty { null }?.let { stored(q, it) } ?: JSONObject.NULL) }
        return o
    }

    /** Where the row is, as an ArcGIS geometry. */
    fun place(): JSONObject? = form.layers.firstOrNull { it.repeat.isEmpty() }?.location?.let { name -> ownQuestions().firstOrNull { it.name == name }?.let { geometryOf(it.type, root.values[name] ?: "") } }

    /** Answers the form's own rules calculated or cleared, by question. */
    fun take(values: JSONObject) {
        var moved = false
        ownQuestions().forEach { q -> if (values.has(q.name)) { val v = if (values.isNull(q.name)) "" else answerOf(q, values.get(q.name)); if (root.values[q.name] != v) { root.values[q.name] = v; moved = true } } }
        if (moved) recompute()
    }

    private fun top(inst: Instance): Instance = inst.parent?.let { top(it) } ?: inst
    private fun countOf(inst: Instance, repeat: String): String {
        var at: Instance? = inst
        while (at != null) { at.repeats[repeat]?.let { return it.size.toString() }; at = at.parent }
        return "0"
    }

    fun set(inst: Instance, name: String, value: String) {
        inst.values[name] = value
        inst.touched.add(name)
        recompute()
    }

    fun attach(inst: Instance, q: Question, file: Attached?) {
        val m = files.getOrPut(inst.id) { HashMap() }
        if (file == null) m.remove(q.name) else m[q.name] = file
        set(inst, q.name, file?.name ?: "")
    }

    fun fileOf(inst: Instance, q: Question): Attached? = files[inst.id]?.get(q.name)

    fun recompute() {
        // Twice, so a calculation that reads one further down the form settles; XLSForm forbids cycles.
        repeat(2) { walk(root, root.group.body, true) }
    }

    private fun walk(inst: Instance, nodes: List<FormNode>, parentShown: Boolean) {
        nodes.forEach { n ->
            val shown = parentShown && !(fixedPlace && n.name == form.layers.firstOrNull { it.repeat.isEmpty() }?.location) && rules[n.name]?.visible != false && (n.relevant == null || runCatching { Expr.bool(n.relevant!!, scope(inst, n.name)) }.getOrDefault(true))
            inst.shown[n.name] = shown
            when (n) {
                is Group -> if (n.repeat) {
                    if (n.repeatCount != null && shown) fitCount(inst, n)
                    (inst.repeats[n.name] ?: emptyList<Instance>()).forEach { walk(it, n.body, shown) }
                } else walk(inst, n.body, shown)
                is Question -> if (n.calculation != null && shown) {
                    inst.values[n.name] = runCatching { Expr.str(n.calculation, scope(inst, n.name)) }.getOrDefault("").let { if (it == "NaN") "" else it }
                }
            }
        }
    }

    /**
     * `repeat_count`: the repeat has as many items as its expression says, 0 to 200, as fill.js keeps it. Items are added
     * at the end and taken from the end; a taken item's answers and files go with it.
     */
    private fun fitCount(inst: Instance, g: Group) {
        val n = runCatching { Expr.eval(g.repeatCount!!, scope(inst, g.name)).let { Expr.toNum(it) } }.getOrDefault(0.0)
        val count = if (n.isNaN()) 0 else floor(n).toInt().coerceIn(0, 200)
        val list = inst.repeats.getOrPut(g.name) { mutableListOf() }
        while (list.size < count) list.add(Instance(g, inst).also { prepare(it) })
        while (list.size > count) files.remove(list.removeAt(list.size - 1).id)
    }

    fun shown(inst: Instance, n: FormNode) = inst.shown[n.name] ?: true

    fun required(inst: Instance, q: Question) = rules[q.name]?.required ?: flag(inst, q.required, q.name)
    fun readOnly(inst: Instance, q: Question) = rules[q.name]?.editable?.not() ?: false || q.calculation != null && q.type != "calculate" || flag(inst, q.readOnly, q.name)

    private fun flag(inst: Instance, text: String?, self: String): Boolean = when (text?.trim()?.lowercase()) {
        null, "", "no", "false", "false()" -> false
        "yes", "true", "true()" -> true
        else -> runCatching { Expr.bool(text, scope(inst, self)) }.getOrDefault(false)
    }

    fun choices(inst: Instance, q: Question): List<Choice> {
        rules[q.name]?.choices?.let { return it }
        val all = form.choices[q.list] ?: return emptyList()
        val filter = q.choiceFilter ?: return all
        return all.filter { c -> runCatching { Expr.bool(filter, scope(inst, q.name, c)) }.getOrDefault(true) }
    }

    fun label(m: Map<String, String>): String = pick(m)

    /** A label or hint with each `${name}` replaced by that answer, as XLSForm shows them. */
    fun text(inst: Instance, n: FormNode): String = rules[n.name]?.label ?: text(inst, n.labels)

    fun text(inst: Instance, m: Map<String, String>): String =
        Regex("""\$\{([^}]+)\}""").replace(pick(m)) { r -> inst.lookup(r.groupValues[1].trim()) ?: "" }

    fun pick(m: Map<String, String>): String =
        m[language] ?: m[""] ?: form.defaultLanguage?.let { m[it] } ?: m.values.firstOrNull() ?: ""

    /** The problem with one question's answer, in the form's words when it has them; null when there is none. */
    fun problem(inst: Instance, q: Question): String? {
        if (!shown(inst, q) || q.type in Supported.silent || q.type == "note") return null
        // An item of a repeat nobody answered is not sent (fill.js), so it is not held to its rules either.
        if (!inst.answeredUp()) return null
        val v = inst.values[q.name] ?: ""
        if (v.isEmpty()) {
            return if (required(inst, q)) pick(q.requiredMessages).ifEmpty { t("This question needs an answer.") } else null
        }
        when (q.type) {
            "integer" -> if (v.toLongOrNull() == null) return t("Enter a whole number.")
            "decimal", "range" -> if (v.toDoubleOrNull() == null) return t("Enter a number.")
        }
        if (q.type == "geotrace" || q.type == "geoshape") {
            val need = Vertices.needed(q.type)
            if (Vertices.parse(v).size < need) return t("Add at least {0} points.", need)
        }
        val c = q.constraint ?: return null
        val ok = runCatching { Expr.bool(c, scope(inst, q.name)) }.getOrDefault(true)
        return if (ok) null else pick(q.constraintMessages).ifEmpty { t("This answer is not allowed.") }
    }

    /** Every problem in the submission, items of repeats included, in the order the form shows them. */
    fun problems(): List<Triple<Instance, Question, String>> {
        val out = ArrayList<Triple<Instance, Question, String>>()
        fun walk(inst: Instance, nodes: List<FormNode>) {
            nodes.forEach { n ->
                if (!shown(inst, n)) return@forEach
                when (n) {
                    is Question -> problem(inst, n)?.let { out.add(Triple(inst, n, it)) }
                    is Group -> if (n.repeat) (inst.repeats[n.name] ?: emptyList<Instance>()).filter { n.repeatCount != null || it.answered() }.forEach { walk(it, n.body) } else walk(inst, n.body)
                }
            }
        }
        walk(root, root.group.body)
        return out
    }

    /**
     * The submission as the Outbox keeps it (ADR-363 §5.4): one entry per layer, parents first, each with its rows as
     * `applyEdits` takes them, and the files to attach afterwards. Answers go under the publication's column names,
     * converted as `fill.js` `attributeValue` converts them; a repeat item nobody answered is not sent (owner decision
     * 2026-11-09, as in `fill.js`).
     */
    fun record(): JSONObject {
        val now = Expr.nowLocal()
        editing?.let { return change(it) }
        val byLayer = LinkedHashMap<String, Pair<Layer, JSONArray>>()
        val ids = HashMap<String, JSONArray>()
        val attachments = JSONArray()

        fun emit(inst: Instance, repeat: String) {
            val layer = form.layers.firstOrNull { it.repeat == repeat } ?: throw IllegalStateException(t("No layer for {0}.", repeat.ifEmpty { form.title }))
            val global = layer.globalId
            val attributes = JSONObject()
            if (global.isNotEmpty()) attributes.put(global, inst.id)
            inst.parent?.let { attributes.put("parentglobalid", it.id) }
            var geometry: JSONObject? = null
            fun fill(nodes: List<FormNode>) {
                nodes.forEach { n ->
                    if (!shown(inst, n)) return@forEach
                    when (n) {
                        is Group -> if (!n.repeat) fill(n.body)
                        is Question -> {
                            if (n.type == "end") inst.values[n.name] = now
                            val v = inst.values[n.name] ?: ""
                            if (n.name == layer.location) { geometry = geometryOf(n.type, v); return@forEach }
                            if (n.name in layer.attachments) {
                                fileOf(inst, n)?.let { f ->
                                    attachments.put(JSONObject().put("url", layer.url).put("submitUrl", layer.submitUrl ?: layer.url)
                                        .put("globalid", inst.id).put("global", global.isNotEmpty()).put("question", n.name).put("path", f.path).put("name", f.name).put("type", f.type))
                                }
                                return@forEach
                            }
                            val column = layer.columns[n.name] ?: return@forEach
                            if (v.isEmpty()) return@forEach
                            attributes.put(column, stored(n, v) ?: return@forEach)
                        }
                    }
                }
            }
            fill(inst.group.body)
            val add = JSONObject().put("attributes", attributes)
            geometry?.let { add.put("geometry", it) }
            byLayer.getOrPut(layer.url) { layer to JSONArray() }.second.put(add)
            ids.getOrPut(layer.url) { JSONArray() }.put(inst.id)

            fun children(nodes: List<FormNode>) {
                nodes.forEach { n ->
                    if (!shown(inst, n) || n !is Group) return@forEach
                    // An item nobody answered is not sent (owner, 2026-11-09), unless a repeat_count asked for it.
                    if (n.repeat) (inst.repeats[n.name] ?: emptyList<Instance>()).filter { n.repeatCount != null || it.answered() }.forEach { emit(it, n.name) }
                    else children(n.body)
                }
            }
            children(inst.group.body)
        }
        emit(root, "")

        val layers = JSONArray()
        byLayer.values.forEach { (layer, adds) ->
            layers.put(JSONObject().put("url", layer.url).put("submitUrl", layer.submitUrl ?: layer.url).put("globalId", layer.globalId).put("ids", ids[layer.url]).put("adds", adds))
        }
        return JSONObject()
            .put("formId", form.id)
            .put("title", form.title)
            .put("created", System.currentTimeMillis())
            .put("layers", layers)
            .put("attachments", attachments)
            .put("done", JSONObject())
            .put("attached", JSONObject())
    }

    /**
     * A changed row as the Outbox keeps it: only what is different, an answer taken away as null, and its new files. What a rule hides is
     * emptied, as it would not have been sent for a new row; a web map form's own rules decide that themselves and have done so by now.
     */
    private fun change(e: Editing): JSONObject {
        val layer = form.layers.first { it.repeat.isEmpty() }
        val attributes = JSONObject().put(e.oidField, e.oid)
        var geometry: JSONObject? = null
        ownQuestions().filter { (it.type !in Supported.silent || it.type == "calculate") && !(fixedPlace && it.name == layer.location) }.forEach { q ->
            val now = if (!ruled && !shown(root, q)) "" else root.values[q.name] ?: ""
            if (now == (e.before[q.name] ?: "") || q.name in layer.attachments) return@forEach
            if (q.name == layer.location) geometry = geometryOf(q.type, now)
            else layer.columns[q.name]?.let { attributes.put(it, if (now.isEmpty()) JSONObject.NULL else stored(q, now) ?: JSONObject.NULL) }
        }
        val attachments = JSONArray()
        files[root.id]?.forEach { (name, f) ->
            attachments.put(JSONObject().put("url", layer.url).put("submitUrl", layer.url).put("globalid", root.id).put("global", false).put("question", name).put("path", f.path).put("name", f.name).put("type", f.type))
        }
        val feature = JSONObject().put("attributes", attributes)
        geometry?.let { feature.put("geometry", it) }
        val updates = JSONArray()
        if (attributes.length() > 1 || geometry != null) updates.put(feature)
        // A change goes to the layer itself: the view a form is sent through takes new rows only.
        return JSONObject().put("formId", form.id).put("title", form.title).put("created", System.currentTimeMillis())
            .put("layers", JSONArray().put(JSONObject().put("url", layer.url).put("submitUrl", layer.url).put("updates", updates)))
            .put("attachments", attachments).put("done", JSONObject().put(root.id, e.oid)).put("attached", JSONObject())
    }

    /** The answers alone, written the same way whenever they are the same: whether two versions of a record differ. */
    fun answers(): String {
        fun out(inst: Instance): String = inst.values.filterValues { it.isNotEmpty() }.toSortedMap().toString() +
            files[inst.id].orEmpty().mapValues { it.value.path }.toSortedMap() + inst.repeats.toSortedMap().map { (name, items) -> name + items.map { it.id + out(it) } }
        return out(root)
    }

    /** The first thing the person wrote, which tells one new record of a kind from the next. */
    fun firstWords(): String? = ownQuestions().firstOrNull { it.type == "text" && !root.values[it.name].isNullOrBlank() }?.let { root.values[it.name]?.trim()?.take(60) }

    /** The answers as a draft keeps them: every item of every repeat with its GlobalID, and the files attached. */
    fun save(): JSONObject {
        fun out(inst: Instance): JSONObject {
            val o = JSONObject().put("id", inst.id)
            o.put("values", JSONObject(inst.values as Map<*, *>))
            o.put("touched", JSONArray(inst.touched.toList()))
            val reps = JSONObject()
            inst.repeats.forEach { (name, items) -> reps.put(name, JSONArray(items.map { out(it) })) }
            o.put("repeats", reps)
            files[inst.id]?.let { m ->
                o.put("files", JSONObject().also { f -> m.forEach { (q, a) -> f.put(q, JSONObject().put("path", a.path).put("name", a.name).put("type", a.type)) } })
            }
            return o
        }
        return JSONObject().put("formId", form.id).put("title", form.title).put("started", started)
            .put("saved", System.currentTimeMillis()).put("root", out(root))
            .also { o -> editing?.let { o.put("editing", JSONObject().put("oid", it.oid).put("oidField", it.oidField).put("fixedPlace", fixedPlace).put("before", JSONObject(it.before as Map<*, *>))) } }
    }

    /** A draft's answers put back; repeats are rebuilt item by item under the same GlobalIDs. */
    fun load(draft: JSONObject) {
        fun into(inst: Instance, o: JSONObject) {
            inst.values.clear(); inst.touched.clear(); inst.repeats.clear()
            o.optJSONObject("values")?.let { v -> v.keys().forEach { k -> inst.values[k] = v.getString(k) } }
            o.optJSONArray("touched")?.let { t -> for (i in 0 until t.length()) inst.touched.add(t.getString(i)) }
            o.optJSONObject("files")?.let { f ->
                val m = files.getOrPut(inst.id) { HashMap() }
                f.keys().forEach { q -> val a = f.getJSONObject(q); m[q] = Attached(a.getString("path"), a.getString("name"), a.getString("type")) }
            }
            val reps = o.optJSONObject("repeats") ?: JSONObject()
            fun groups(nodes: List<FormNode>): List<Group> = nodes.flatMap { n -> if (n is Group) (if (n.repeat) listOf(n) else groups(n.body)) else emptyList() }
            groups(inst.group.body).forEach { g ->
                val arr = reps.optJSONArray(g.name)
                inst.repeats[g.name] = if (arr == null) (if (g.repeatCount != null || g.startsEmpty) mutableListOf() else mutableListOf(Instance(g, inst).also { prepare(it) }))
                else (0 until arr.length()).map { i -> val c = arr.getJSONObject(i); Instance(g, inst, c.getString("id")).also { into(it, c) } }.toMutableList()
            }
        }
        files.clear()
        draft.optJSONObject("root")?.let { into(root, it) }
        draft.optJSONObject("editing")?.let { e -> fixedPlace = e.optBoolean("fixedPlace"); val b = e.getJSONObject("before"); editing = Editing(e.getLong("oid"), e.getString("oidField"), b.keys().asSequence().associateWith { b.getString(it) }); root.repeats.clear() }
        recompute()
    }

    companion object {
        /** An answer as its column takes it: as its question's type says, or as the layer's field does where the form was made from one. */
        fun stored(q: Question, v: String): Any? = when (q.parameters["as"]) {
            "integer" -> v.toLongOrNull()
            "decimal" -> v.toDoubleOrNull()
            "dateText", "text" -> if (q.parameters["as"] == "dateText") v.take(10) else v
            "timeText" -> if (v.length == 5) "$v:00" else v
            "dateTime" -> attributeValue(if (v.length > 10) "dateTime" else "date", v)
            else -> attributeValue(q.type, v)
        }

        /** What a column holds as the answer that gives it: the other way round from [stored]. */
        fun answerOf(q: Question, v: Any): String {
            val moment = q.type in setOf("date", "today", "dateTime", "start", "end")
            return when {
                moment && v is Number -> java.time.Instant.ofEpochMilli(v.toLong()).atZone(ZoneId.systemDefault()).toLocalDateTime().let {
                    if (q.type == "date" || q.type == "today") it.toLocalDate().toString() else it.toString().take(16).let { s -> if (s.length == 10) s + "T00:00" else s }
                }
                q.type == "time" -> v.toString().take(5)
                v is Number -> if (v.toDouble() == Math.floor(v.toDouble()) && Math.abs(v.toDouble()) < 1e15) v.toLong().toString() else java.math.BigDecimal(v.toString()).stripTrailingZeros().toPlainString()
                else -> v.toString()
            }
        }

        /** A geometry in WGS 84 as a location answer; null for one a single answer cannot hold. */
        fun placeOf(g: JSONObject?): String? {
            if (g == null) return null
            if (g.has("x")) return if (g.isNull("x")) null else Vertices.text(listOf(Vertex(g.getDouble("y"), g.getDouble("x"))))
            val parts = g.optJSONArray("paths") ?: g.optJSONArray("rings") ?: return null
            if (parts.length() != 1) return null
            val p = parts.getJSONArray(0)
            val points = (0 until p.length()).mapTo(ArrayList()) { val at = p.getJSONArray(it); Vertex(at.getDouble(1), at.getDouble(0)) }
            // An area's last corner is its first: the answer is closed when it is sent.
            if (g.has("rings") && points.size > 1 && points.first() == points.last()) points.removeAt(points.size - 1)
            return Vertices.text(points)
        }

        fun attributeValue(type: String, v: String): Any? = when (type) {
            "integer" -> v.toLongOrNull()
            "decimal", "range" -> v.toDoubleOrNull()
            // Comma-separated, as fill.js and Survey123 store a multi-select answer; a draft kept with spaces is sent the same.
            "select_multiple" -> v.split(Regex("[\\s,]+")).filter { it.isNotEmpty() }.joinToString(",")
            "date", "today" -> runCatching {
                LocalDate.parse(v.take(10)).atStartOfDay(ZoneId.systemDefault()).toInstant().toEpochMilli()
            }.getOrNull()
            "dateTime", "start", "end" -> runCatching {
                LocalDateTime.parse(v.take(19)).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()
            }.getOrNull()
            else -> v
        }

        /**
         * A location answer as an ArcGIS geometry in WGS 84, as `fill.js` `geometryOf` writes it: a point, a line of one
         * path, or an area of one ring, closed when the person did not close it.
         */
        fun geometryOf(type: String, v: String): JSONObject? {
            val points = Vertices.parse(v)
            if (points.isEmpty()) return null
            val sr = JSONObject().put("wkid", 4326)
            if (type == "geopoint") return JSONObject().put("x", points[0].lon).put("y", points[0].lat).put("spatialReference", sr)
            val xy = points.mapTo(ArrayList()) { listOf(it.lon, it.lat) }
            if (type == "geoshape" && xy.first() != xy.last()) xy.add(xy.first())
            val path = JSONArray().also { p -> xy.forEach { p.put(JSONArray().put(it[0]).put(it[1])) } }
            return when (type) {
                "geotrace" -> JSONObject().put("paths", JSONArray().put(path)).put("spatialReference", sr)
                "geoshape" -> JSONObject().put("rings", JSONArray().put(path)).put("spatialReference", sr)
                else -> null
            }
        }
    }
}
