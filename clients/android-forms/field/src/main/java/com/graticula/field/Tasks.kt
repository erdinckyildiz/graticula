package com.graticula.field

import com.graticula.forms.Choice
import com.graticula.forms.FormDoc
import com.graticula.forms.FormNode
import com.graticula.forms.Group
import com.graticula.forms.Layer
import com.graticula.forms.Question
import com.graticula.forms.optStringOrNull
import com.graticula.forms.toStrings
import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneOffset
import kotlin.math.cos
import kotlin.math.hypot

/**
 * One thing that waits for the person: a step of a job, or a task of a map's task layer (ADR-401 §5.1). [raw] is all of it, as the phone
 * keeps it; what a list needs is read out of it here.
 */
class Task(val raw: JSONObject) {
    val key: String get() = raw.getString("key")
    val job: Boolean get() = raw.getString("kind") == "job"
    /** What is to be done, and what it belongs to. */
    val title: String get() = raw.optString("title")
    val about: String get() = raw.optString("about")
    /** The workflow or the map it comes from. */
    val from: String get() = raw.optString("from")
    val instructions: String? get() = raw.optStringOrNull("instructions")
    /** 0 none, 1 low, 2 medium, 3 high, 4 critical. */
    val priority: Int get() = raw.optInt("priority")
    val due: LocalDate? get() = raw.optStringOrNull("due")?.let { runCatching { LocalDate.parse(it) }.getOrNull() }
    /** Whether it is the person's own; what is not, anybody of theirs may take. */
    val mine: Boolean get() = raw.optBoolean("mine")
    /** A map's task that was begun, or a step the person took. */
    val begun: Boolean get() = raw.optBoolean("begun")
    /** Whether the person may do it here. */
    val open: Boolean get() = raw.optBoolean("may", true)
    /** Its shape as ArcGIS writes one, in longitude and latitude. */
    val shape: JSONObject? get() = raw.optJSONObject("shape")
    val place: Pair<Double, Double>? get() = shape?.let(Tasks::middle)
    fun overdue(today: LocalDate) = due?.isBefore(today) == true
}

/** What is known of tasks without asking anybody — no Android in it, so that it is tested as it is. */
object Tasks {
    private fun <T : Any> JSONArray?.each(read: (JSONObject) -> T?): List<T> = if (this == null) emptyList() else (0 until length()).mapNotNull { read(getJSONObject(it)) }
    private val PRIORITIES = listOf("none", "low", "medium", "high", "critical")

    // -------------------------------------------------------------------------------------------- a job's steps

    /** The steps of one job that wait on the person, out of `/content/workflows/work?full=true`. */
    fun ofJob(o: JSONObject): List<Task> {
        val item = o.getString("item"); val job = o.getJSONObject("job")
        return job.optJSONArray("at").each { at ->
            if (!at.optBoolean("mine") || at.optString("state") != "active") return@each null
            val takes = at.optBoolean("takes")
            Task(JSONObject().put("key", "job:${job.getString("id")}:${at.getString("step")}").put("kind", "job").put("item", item).put("id", job.getString("id")).put("number", job.optInt("number"))
                .put("step", at.getString("step")).put("since", at.optLong("since")).put("title", at.optString("name")).put("about", "#${job.optInt("number")} ${job.optString("title")}").put("from", o.optString("workflow"))
                .put("does", at.optString("kind")).put("instructions", at.opt("instructions")).put("priority", PRIORITIES.indexOf(job.optString("priority")).coerceAtLeast(0)).put("due", job.opt("due"))
                .put("mine", !takes).put("begun", !at.isNull("taken")).put("takes", takes).put("released", !at.isNull("taken") && at.optJSONObject("assign")?.optString("to") in listOf("anyone", "group"))
                .put("shape", esri(job.optJSONObject("location"))).put("needs", at.optJSONArray("needs") ?: JSONArray()).put("needsFile", at.optBoolean("needsFile") && (job.optJSONArray("files")?.length() ?: 0) == 0)
                .put("answers", at.opt("answers")).put("url", at.opt("url")).put("fields", job.optJSONObject("template")?.optJSONArray("fields") ?: JSONArray()).put("values", job.optJSONObject("fields") ?: JSONObject())
                .put("files", job.optJSONArray("files") ?: JSONArray()).put("said", said(job)).put("change", job.optJSONObject("may")?.optBoolean("change") != false))
        }
    }

    private fun said(job: JSONObject): JSONArray = JSONArray(job.optJSONArray("events").each { e -> if (e.optString("kind") == "comment") JSONObject().put("by", e.optString("by")).put("at", e.optLong("at")).put("text", e.optString("text")) else null })

    /** A job's place, written as GeoJSON, as the map page takes one. */
    fun esri(g: JSONObject?): JSONObject? {
        val c = g?.optJSONArray("coordinates") ?: return null
        return when (g.optString("type")) {
            "Point" -> JSONObject().put("x", c.getDouble(0)).put("y", c.getDouble(1))
            "LineString" -> JSONObject().put("paths", JSONArray().put(c))
            "Polygon" -> JSONObject().put("rings", c)
            else -> null
        }
    }

    /** Where to go for a shape: the point, or the middle of what it covers. */
    fun middle(s: JSONObject): Pair<Double, Double>? {
        if (s.has("x")) return if (s.isNull("x")) null else s.getDouble("x") to s.getDouble("y")
        val parts = s.optJSONArray("paths") ?: s.optJSONArray("rings") ?: return s.optJSONArray("points")?.let { middle(JSONObject().put("paths", JSONArray().put(it))) }
        val all = (0 until parts.length()).flatMap { i -> parts.getJSONArray(i).let { p -> (0 until p.length()).map { p.getJSONArray(it) } } }
        if (all.isEmpty()) return null
        val x = all.map { it.getDouble(0) }; val y = all.map { it.getDouble(1) }
        return (x.min() + x.max()) / 2 to (y.min() + y.max()) / 2
    }

    // ------------------------------------------------------------------------------------- a map's task layer

    /** What a map's task configuration says of its layer: the fields, and which code each state has in the layer's list. */
    class Layered(val map: MapItem, val url: String, val oid: String, val assignee: String, val status: String, val type: String?, val codes: Map<String, Int>, val info: JSONObject, val where: String?) {
        fun field(name: String): String? = info.optJSONArray("fields").each { f -> f.optString("name").takeIf { it.equals(name, true) } }.firstOrNull()
        fun named(field: String?, value: Any?): String? {
            if (field == null || value == null || value == JSONObject.NULL) return null
            val d = info.optJSONArray("fields").each { f -> f.takeIf { it.optString("name").equals(field, true) } }.firstOrNull()?.optJSONObject("domain")
            return d?.optJSONArray("codedValues").each { c -> c.optString("name").takeIf { c.get("code").toString() == value.toString() } }.firstOrNull()
        }
        val may: Boolean get() = info.optString("capabilities").split(',').any { it.trim().equals("Update", true) || it.trim().equals("Editing", true) }
        /** The ones of the person, and those nobody has, that are not done. */
        fun query(me: String): String {
            val q = { s: String -> s.replace("'", "''") }
            val own = "$status <> ${codes["completed"]} and ($assignee = '${q(me)}' or $status = ${codes["unassigned"]})"
            return if (where.isNullOrBlank()) own else "($where) and ($own)"
        }
    }

    /** Reads a map's `tasks-configuration.json` against the map and its layer; null where it names nothing this can read. */
    fun layer(map: MapItem, configuration: JSONObject, op: JSONObject, url: String, info: JSONObject): Layered? {
        val schema = configuration.optJSONObject("fieldSchema") ?: return null
        fun name(of: String) = schema.optJSONObject(of)?.optStringOrNull("name")
        val fields = info.optJSONArray("fields").each { it }
        fun there(n: String?) = fields.firstOrNull { n != null && it.optString("name").equals(n, true) }
        val status = there(name("statusField")) ?: return null
        val assignee = there(name("assigneeField")) ?: return null
        val names = schema.optJSONObject("statusField")?.optJSONObject("codedValueDomain")?.optJSONObject("keyMap")
        val listed = status.optJSONObject("domain")?.optJSONArray("codedValues").each { it }
        val codes = listOf("unassigned", "assigned", "inProgress", "completed").mapIndexed { i, key -> key to (listed.firstOrNull { it.optString("name") == names?.optString(key) }?.optInt("code", i) ?: i) }.toMap()
        return Layered(map, url, info.optString("objectIdField", "objectid"), assignee.getString("name"), status.getString("name"), there(name("taskTypeField"))?.optString("name"), codes, info, op.optJSONObject("layerDefinition")?.optStringOrNull("definitionExpression"))
    }

    fun ofRow(l: Layered, row: JSONObject, me: String): Task? {
        val a = row.optJSONObject("attributes") ?: return null
        fun v(field: String?) = field?.let { a.opt(it) }?.takeIf { it != JSONObject.NULL }
        val oid = (v(l.oid) as? Number)?.toLong() ?: return null
        val words = v(l.field("esritask_description"))?.toString()?.trim()?.ifEmpty { null }; val type = l.named(l.type, v(l.type))
        val status = (v(l.status) as? Number)?.toInt() ?: l.codes["unassigned"]
        val due = (v(l.field("esritask_duedate")) as? Number)?.toLong()?.let { Instant.ofEpochMilli(it).atZone(ZoneOffset.UTC).toLocalDate().toString() }
        return Task(JSONObject().put("key", "layer:${Collecting.layerPath(l.url)}:$oid").put("kind", "layer").put("title", type ?: words?.lineSequence()?.first()?.take(80) ?: "#$oid").put("about", if (type == null) "#$oid" else words?.lineSequence()?.first()?.take(120) ?: "#$oid")
            .put("from", l.map.title).put("map", l.map.json()).put("url", l.url).put("oid", oid).put("oidField", l.oid).put("statusField", l.status).put("assigneeField", l.assignee).put("notesField", l.field("esritask_notes"))
            .put("codes", JSONObject(l.codes as Map<*, *>)).put("instructions", words).put("priority", ((v(l.field("esritask_priority")) as? Number)?.toInt() ?: 0).coerceIn(0, 4)).put("due", due)
            .put("mine", v(l.assignee)?.toString().equals(me, true) && status != l.codes["unassigned"]).put("begun", status == l.codes["inProgress"]).put("takes", status == l.codes["unassigned"])
            .put("notes", v(l.field("esritask_notes"))).put("shape", row.optJSONObject("geometry")?.let { g -> JSONObject(g.toString()).also { it.remove("spatialReference") } })
            .put("needs", JSONArray()).put("needsFile", false).put("photos", l.info.optBoolean("hasAttachments")).put("may", l.may))
    }

    // ------------------------------------------------------------------------------------------ the list

    enum class Order { DUE, NEAR }

    /** The list as it reads: what is late, then what is due today, then what weighs more, then what is due sooner; or what is nearest first. */
    fun sorted(all: List<Task>, today: LocalDate, order: Order = Order.DUE, here: Pair<Double, Double>? = null): List<Task> {
        val due = compareByDescending<Task> { it.overdue(today) }.thenByDescending { it.due == today }.thenByDescending { it.priority }.thenBy { it.due ?: LocalDate.MAX }.thenBy { it.about }
        return if (order == Order.NEAR && here != null) all.sortedWith(compareBy<Task> { it.place?.let { p -> metres(here, p) } ?: Double.MAX_VALUE }.then(due)) else all.sortedWith(due)
    }

    /** Good enough to say how far a job is, over the distances people drive. */
    fun metres(a: Pair<Double, Double>, b: Pair<Double, Double>): Double = hypot((b.first - a.first) * cos(Math.toRadians((a.second + b.second) / 2)), b.second - a.second) * 111_320

    /** The same address, or a shared map twice, is one task. */
    fun once(all: List<Task>): List<Task> = all.distinctBy { it.key }

    /**
     * The tasks as they are once what waits on the phone is sent: what was done is gone from the list, what was taken is the person's, and
     * one that was begun is begun. What the server refused stays, and is to be corrected.
     */
    fun overlaid(all: List<Task>, waiting: List<JSONObject>): List<Task> {
        val by = waiting.filter { it.has("task") }.groupBy { it.getJSONObject("task").getString("key") }
        return all.mapNotNull { t ->
            var raw = t.raw
            for (r in by[t.key].orEmpty().sortedBy { it.optLong("created") }) {
                val act = r.getJSONObject("task").optString("act")
                raw = JSONObject(raw.toString())
                if (r.optString("message").isNotEmpty() && act != "done") { raw.put("refused", r.optString("message")); continue }
                when (act) { "finish" -> return@mapNotNull null; "take" -> raw.put("mine", true).put("takes", false); "start" -> raw.put("mine", true).put("takes", false).put("begun", true); "release" -> raw.put("mine", false).put("takes", true).put("begun", false) }
            }
            if (raw === t.raw) t else Task(raw)
        }
    }

    fun find(all: List<Task>, words: String): List<Task> = words.trim().let { w -> if (w.isEmpty()) all else all.filter { t -> listOf(t.title, t.about, t.from, t.instructions ?: "").any { it.contains(w, true) } } }

    /** Which task a notification's address is about: a workflow's job, or a row of a map's task layer. */
    fun linked(link: String, all: List<Task>): List<Task> {
        Regex("""/studio/workflow\.html\?id=([0-9a-fA-F]+)#job=(\d+)""").find(link)?.let { m -> return all.filter { it.job && it.raw.optString("item").equals(m.groupValues[1], true) && it.raw.optInt("number").toString() == m.groupValues[2] } }
        Regex("""#task=(\d+):(\d+)""").find(link)?.let { m -> return all.filter { !it.job && it.raw.optString("url").endsWith("/" + m.groupValues[1]) && it.raw.optLong("oid").toString() == m.groupValues[2] } }
        return emptyList()
    }

    fun concerns(link: String) = "/studio/workflow.html?" in link || "#task=" in link

    // ------------------------------------------------------------------------------------------ doing one

    /** What the words of the form are; given, so that this needs no phone. */
    class Say(val one: String, val photo: String, val comment: String, val notes: String, val place: String, val others: String, val yes: String, val no: String, val more: String = photo)

    private fun ask(name: String, label: String, type: String, required: Boolean = false, list: String? = null, look: List<String> = emptyList(), locked: Boolean = false, whole: Map<String, String> = emptyMap()) =
        Question(name, mapOf("" to label), null, type, list, emptyMap(), if (required) "yes" else null, emptyMap(), null, emptyMap(), null, null, if (locked) "yes" else null, null, look, whole)

    /** The name a job's field has in the form: a field may be called `photo` too. */
    private fun f(name: String) = "f_$name"
    private val KINDS = mapOf("text" to "text", "long" to "text", "number" to "decimal", "date" to "date", "choice" to "select_one", "yesno" to "select_one")

    /**
     * The task as a form of the app's own filler, which brings its drafts, its checks, its photos and its sending (ADR-401 §5.3): what the
     * step needs first, then a photo and words, then the job's other fields.
     */
    fun form(t: Task, say: Say): FormDoc {
        val r = t.raw; val body = ArrayList<FormNode>(); val lists = HashMap<String, List<Choice>>(); val files = ArrayList<String>()
        fun choices(name: String, of: List<Pair<String, String>>) { lists[name] = of.map { (v, l) -> Choice(v, mapOf("" to l), emptyMap()) } }
        if (t.job) {
            val needs = r.optJSONArray("needs").toStrings()
            val fields = r.optJSONArray("fields").each { o ->
                val name = o.getString("name"); val type = o.optString("type"); val list = f(name)
                if (type == "choice") choices(list, o.optJSONArray("options").toStrings().map { it to it }) else if (type == "yesno") choices(list, listOf("yes" to say.yes, "no" to say.no))
                val long = (lists[list]?.size ?: 0) > 5
                name to ask(f(name), o.optString("label").ifEmpty { name }, KINDS[type] ?: "text", name in needs || o.optBoolean("required"), if (KINDS[type] == "select_one") list else null, if (type == "long") listOf("multiline") else if (long) listOf("minimal") else emptyList(), !r.optBoolean("change", true))
            }
            val answers = r.optJSONArray("answers").toStrings()
            if (answers.isNotEmpty()) { choices("answer", answers.map { it to it }); body.add(ask("answer", t.title, "select_one", true, "answer")) }
            if (r.optString("does") == "location") body.add(ask("place", say.place, "geopoint", true))
            body.addAll(fields.filter { it.first in needs }.map { it.second })
            photos(body, files, say, r.optBoolean("needsFile"))
            body.add(ask("comment", say.comment, "text", look = listOf("multiline")))
            fields.filter { it.first !in needs }.map { it.second }.takeIf { it.isNotEmpty() }?.let { body.add(Group("others", mapOf("" to say.others), null, false, it)) }
        } else {
            // A task that can only be read asks nothing.
            if (t.open && r.optBoolean("photos")) photos(body, files, say, false)
            if (t.open && !r.isNull("notesField") && r.has("notesField")) body.add(ask("notes", say.notes, "text", look = listOf("multiline")))
        }
        val layers = listOf(Layer("", r.optString("url"), null, if (r.optString("does") == "location") "place" else null, emptyMap(), listOf("photo"), "")) + if (files.isNotEmpty()) listOf(Layer("photos", r.optString("url"), null, null, emptyMap(), listOf("another"), "")) else emptyList()
        return FormDoc("task", t.title, null, emptyList(), Group("", emptyMap(), null, false, body), lists, layers, null, "")
    }

    private fun photos(body: MutableList<FormNode>, files: MutableList<String>, say: Say, required: Boolean) {
        if (required) body.add(ask("photo", say.one, "image", true))
        // None to begin with: the button alone is there until somebody wants one.
        body.add(Group("photos", mapOf("" to if (required) say.more else say.photo), if (required) "\${photo} != ''" else null, true, listOf(ask("another", say.one, "image")), mapOf("none" to "true"))); files.add("another")
    }

    /** What the form starts with: what the job or the row already says. */
    fun start(t: Task): JSONObject {
        val o = JSONObject()
        if (t.job) t.raw.optJSONObject("values")?.let { v -> v.keys().forEach { k -> if (!v.isNull(k)) o.put(f(k), v.get(k).toString()) } } else if (!t.raw.isNull("notes")) t.raw.optString("notes").takeIf { it.isNotEmpty() }?.let { o.put("notes", it) }
        return o
    }

    /**
     * The form's record turned into what is sent: a job's step that is done, or the change of a task's row. What was in a field and was not
     * changed is not sent, so that what somebody else wrote meanwhile stays.
     */
    fun finish(t: Task, record: JSONObject, me: String): JSONObject {
        val values = record.optJSONObject("answers")?.optJSONObject("root")?.optJSONObject("values") ?: JSONObject()
        fun said(name: String) = values.optString(name).trim().ifEmpty { null }
        val task = JSONObject().put("key", t.key).put("act", "finish").put("kind", t.raw.getString("kind"))
        if (t.job) {
            val before = t.raw.optJSONObject("values") ?: JSONObject(); val changed = JSONObject()
            t.raw.optJSONArray("fields").each { it.getString("name") }.forEach { n -> val now = said(f(n)); val was = if (before.isNull(n)) null else before.get(n).toString().trim().ifEmpty { null }; if (now != was && values.has(f(n))) changed.put(n, now ?: JSONObject.NULL) }
            task.put("item", t.raw.getString("item")).put("id", t.raw.getString("id")).put("step", t.raw.getString("step")).put("name", t.title).put("since", t.raw.optLong("since")).put("answer", said("answer")).put("comment", said("comment")).put("fields", changed)
            said("place")?.let { p -> com.graticula.forms.Vertices.parse(p).firstOrNull()?.let { v -> task.put("location", JSONObject().put("type", "Point").put("coordinates", JSONArray().put(v.lon).put(v.lat))) } }
            return record.put("task", task).put("layers", JSONArray())
        }
        val row = set(t, "completed", me)
        t.raw.optStringOrNull("notesField")?.let { n -> if (said("notes") != t.raw.optStringOrNull("notes")?.trim()?.ifEmpty { null }) row.put(n, said("notes") ?: JSONObject.NULL) }
        // The row is there already, so its photos go to it.
        val done = JSONObject(); record.optJSONArray("attachments").each { a -> a.put("global", false).put("submitUrl", t.raw.getString("url")); done.put(a.getString("globalid"), t.raw.getLong("oid")) }
        return update(record.put("task", task).put("done", done).put("given", done.length()), t, row)
    }

    /** A map's task taken, begun or given back, kept and sent as a record is. */
    fun change(t: Task, act: String, me: String): JSONObject = update(
        JSONObject().put("formId", "").put("title", t.title).put("created", System.currentTimeMillis()).put("attachments", JSONArray()).put("done", JSONObject()).put("attached", JSONObject())
            .put("task", JSONObject().put("key", t.key).put("act", act).put("kind", "layer")), t, set(t, when (act) { "take" -> "assigned"; "start" -> "inProgress"; else -> "unassigned" }, me),
    )

    private fun set(t: Task, state: String, me: String): JSONObject = JSONObject().put(t.raw.getString("oidField"), t.raw.getLong("oid")).put(t.raw.getString("statusField"), t.raw.getJSONObject("codes").getInt(state))
        .also { if (state == "unassigned") it.put(t.raw.getString("assigneeField"), JSONObject.NULL) else if (!t.mine) it.put(t.raw.getString("assigneeField"), me) }

    private fun update(record: JSONObject, t: Task, row: JSONObject): JSONObject = record.put("layers", JSONArray().put(JSONObject().put("url", t.raw.getString("url")).put("submitUrl", t.raw.getString("url")).put("updates", JSONArray().put(JSONObject().put("attributes", row)))))

    /** Whether the person's own sending finished this step before its answer was lost: then there is nothing left to send. */
    fun done(job: JSONObject, name: String, me: String, since: Long): Boolean = job.optJSONArray("events").each { e -> (e.optString("kind") in listOf("finished", "answered") && e.optString("step") == name && e.optString("by").equals(me, true) && e.optLong("at") >= since).takeIf { it } }.isNotEmpty()

    /** A file's name on a job, one for each photo: what was sent before is known by it. */
    fun fileName(a: JSONObject): String = a.getString("name").let { n -> val tag = Integer.toHexString(a.getString("path").hashCode()); n.substringBeforeLast('.') + "-" + tag + "." + n.substringAfterLast('.', "jpg") }

    /** The map an address opens, where it opens one. */
    fun mapOf(url: String?): String? = url?.let { Regex("""[?&](?:webmap|map)=([0-9a-fA-F]{32})""").find(it) }?.groupValues?.get(1)
}
