package com.graticula.field

import com.graticula.forms.Calculated
import com.graticula.forms.Choice
import com.graticula.forms.FormDoc
import com.graticula.forms.FormItem
import com.graticula.forms.FormState
import com.graticula.forms.Question
import com.graticula.forms.Rule
import com.graticula.forms.Supported
import com.graticula.forms.Vertex
import com.graticula.mobile.Offline
import org.json.JSONArray
import org.json.JSONObject

/** The map to open, and the draft it is opened to finish. */
data class OpenMap(val item: MapItem, val draft: String? = null, /** What the map is opened to show: a task's place. */ val task: Task? = null, /** The area on this phone it is opened from. */ val area: String? = null, /** The area that is to be taken again. */ val again: String? = null)

/** One thing "Add" offers: a Graticula form that fills this layer, or one of the layer's own templates (ADR-399 §5.3). */
data class Offer(val layer: LayerInfo, val name: String, val form: FormDoc?, val template: String?) {
    /** How its place is given: a point, a line or an area, or null where the form asks for none. */
    val place: String? get() = if (form != null) form.place()?.type else when (layer.geometryType) { "esriGeometryPoint" -> "geopoint"; "esriGeometryPolyline" -> "geotrace"; "esriGeometryPolygon" -> "geoshape"; else -> null }
}

/** The form on the screen, over the map it was opened from. */
class Filled(val doc: FormDoc, val layer: String, val arcade: Boolean, val original: JSONObject?, val draft: String?, val begin: (FormState) -> Unit)

private fun questions(nodes: List<com.graticula.forms.FormNode>): List<Question> = nodes.flatMap { n -> if (n is Question) listOf(n) else if ((n as com.graticula.forms.Group).repeat) emptyList() else questions(n.body) }
private fun FormDoc.place(): Question? = layers.firstOrNull { it.repeat.isEmpty() }?.location?.let { name -> questions(root.body).firstOrNull { it.name == name } }

object Collecting {
    /** The same layer written two ways, with the server's address and without it. */
    fun sameLayer(a: String, b: String) = path(a) == path(b)
    private fun path(url: String) = url.substringBefore('?').trimEnd('/').let { if ("/rest/services/" in it) it.substringAfter("/rest/services/") else it }.lowercase()
    /** What tells one layer of a server from the next, however its address is written. */
    fun layerPath(url: String) = path(url)
    private fun service(url: String) = path(url).let { p -> Regex("/(featureserver)(/\\d+)?$").replace(p, "/featureserver") }

    /** A layer's id is its author's text; in a file's name it is only letters, digits and dashes. */
    fun fileName(map: String, form: String) = "$map-$form".replace(Regex("[^A-Za-z0-9_-]"), "_").take(150)

    /** The forms whose answers go to a layer of this map, by layer. One that this app cannot fill in is left to its web page. */
    suspend fun forms(app: FieldApp, layers: List<LayerInfo>): Map<String, List<FormDoc>> {
        val listed: List<FormItem> = try { app.api.forms() } catch (e: Offline) { app.store.list() }
        val near = listed.filter { f -> f.url != null && layers.any { it.url.isNotEmpty() && service(it.url) == service(f.url!!) } }
        val out = HashMap<String, MutableList<FormDoc>>()
        for (f in near) {
            val text = try { app.api.formJson(f.id).also { app.store.keepForm(f.id, it) } } catch (e: Offline) { app.store.form(f.id) } catch (e: com.graticula.mobile.Refused) { null } ?: continue
            val doc = runCatching { FormDoc.parse(text) }.getOrNull() ?: continue
            if (Supported.gaps(doc).isNotEmpty()) continue
            val to = doc.layers.firstOrNull { it.repeat.isEmpty() } ?: continue
            layers.filter { it.url.isNotEmpty() && sameLayer(it.url, to.url) }.forEach { out.getOrPut(it.id) { ArrayList() }.add(doc) }
        }
        val kept = app.areas.forms(); app.store.keepList(listed.filter { f -> near.any { it.id == f.id } || f.id in kept })
        return out
    }

    /** What "Add" offers, in the map's order from its top layer down: a layer with a form is filled in through it. */
    fun offers(layers: List<LayerInfo>, forms: Map<String, List<FormDoc>>): List<Offer> = layers.asReversed().flatMap { l ->
        val of = forms[l.id].orEmpty()
        if (of.isNotEmpty()) of.map { Offer(l, it.title, it, null) }
        else if (l.create) l.templates.map { Offer(l, it.name.ifEmpty { l.title }, null, it.key) } else emptyList()
    }

    fun place(points: List<Vertex>) = com.graticula.forms.Vertices.text(points)

    /** Corners placed and not finished, as the phone keeps them: a shape that was walked outlives the screen it was drawn on. */
    fun sketch(who: String, map: String, offer: Offer, points: List<Vertex>): JSONObject = JSONObject().put("who", who).put("map", map).put("layer", offer.layer.id).put("template", offer.template ?: "").put("form", offer.form?.id ?: "")
        .put("points", JSONArray(points.map { JSONArray(listOf(it.lat, it.lon, it.alt, it.accuracy)) }))

    /** The offer and the corners a kept sketch goes on with, or null where it is another person's, another map's, or nothing offers it now. */
    fun resume(kept: JSONObject, who: String, map: String, offers: List<Offer>): Pair<Offer, List<Vertex>>? {
        if (kept.optString("who") != who || kept.optString("map") != map) return null
        val offer = offers.firstOrNull { it.layer.id == kept.optString("layer") && (it.template ?: "") == kept.optString("template") && (it.form?.id ?: "") == kept.optString("form") } ?: return null
        val a = kept.optJSONArray("points") ?: return null
        return offer to (0 until a.length()).map { i -> a.getJSONArray(i).let { p -> Vertex(p.getDouble(0), p.getDouble(1), p.getDouble(2), p.getDouble(3)) } }
    }

    /** A point put elsewhere, kept and sent as a submission is. */
    fun move(title: String, url: String, oidField: String, oid: Long, to: Vertex): JSONObject {
        val feature = JSONObject().put("attributes", JSONObject().put(oidField, oid)).put("geometry", JSONObject().put("x", to.lon).put("y", to.lat).put("spatialReference", JSONObject().put("wkid", 4326)))
        return JSONObject().put("formId", "").put("title", title).put("created", System.currentTimeMillis())
            .put("layers", JSONArray().put(JSONObject().put("url", url).put("submitUrl", url).put("updates", JSONArray().put(feature)))).put("attachments", JSONArray()).put("done", JSONObject()).put("attached", JSONObject())
    }

    /** A feature's deletion, kept and sent as a submission is. */
    fun deletion(title: String, url: String, oid: Long): JSONObject = JSONObject().put("formId", "").put("title", title).put("deletes", true).put("created", System.currentTimeMillis())
        .put("layers", JSONArray().put(JSONObject().put("url", url).put("submitUrl", url).put("deletes", JSONArray().put(oid)))).put("attachments", JSONArray()).put("done", JSONObject()).put("attached", JSONObject())

    /** The features of a map that are not where the map has them any more, by what waits: to be deleted, or put elsewhere. */
    fun gone(waiting: List<JSONObject>, map: String): JSONArray {
        val out = JSONArray()
        for (r in waiting) {
            if (r.optJSONObject("map")?.optString("id") != map) continue
            val layers = r.optJSONArray("layers") ?: continue
            fun add(oid: Long) { out.put(JSONObject().put("layer", r.optString("layer")).put("oid", oid)) }
            for (i in 0 until layers.length()) {
                val l = layers.getJSONObject(i)
                l.optJSONArray("deletes")?.let { d -> for (j in 0 until d.length()) add(d.getLong(j)) }
                l.optJSONArray("updates")?.let { u -> for (j in 0 until u.length()) u.getJSONObject(j).let { f -> if (f.has("geometry")) f.getJSONObject("attributes").let { a -> add(oidOf(r, a)) } } }
            }
        }
        return out
    }

    private fun oidOf(r: JSONObject, a: JSONObject) = a.getLong(r.optJSONObject("answers")?.optJSONObject("editing")?.optString("oidField") ?: a.keys().next())

    /** The answers that wait to be changed, by feature: the map shows them as they will be. */
    fun changed(waiting: List<JSONObject>, map: String): JSONArray {
        val out = JSONArray()
        for (r in waiting) {
            if (r.optJSONObject("map")?.optString("id") != map) continue
            val layers = r.optJSONArray("layers") ?: continue
            for (i in 0 until layers.length()) { val u = layers.getJSONObject(i).optJSONArray("updates") ?: continue
                for (j in 0 until u.length()) { val a = u.getJSONObject(j).getJSONObject("attributes"); if (a.length() > 1) out.put(JSONObject().put("layer", r.optString("layer")).put("oid", oidOf(r, a)).put("attributes", a)) } }
        }
        return out
    }

    /** What giving a record up would undo. */
    enum class Kind { NEW, CHANGE, MOVE, DELETION, REVISION, /** A task done, taken or given back: undone, it waits as it did. */ TASK }
    fun kind(r: JSONObject, revision: Boolean): Kind = when {
        revision -> Kind.REVISION
        r.has("task") || r.has("forTask") -> Kind.TASK
        r.optBoolean("deletes") -> Kind.DELETION
        r.has("editing") || r.optJSONObject("answers")?.has("editing") == true -> Kind.CHANGE
        !r.has("answers") && r.optJSONArray("layers")?.optJSONObject(0)?.has("updates") == true -> Kind.MOVE
        else -> Kind.NEW
    }

    /** Whether this draft changes that feature. */
    fun drafts(r: JSONObject, map: String, layer: String, oid: Long) = r.optJSONObject("map")?.optString("id") == map && r.optString("layer") == layer && r.optJSONObject("editing")?.optLong("oid") == oid

    /** Whether a record waits to change, move or delete this feature, or to add a file to it. */
    fun concerns(r: JSONObject, map: String, layer: String, oid: Long): Boolean {
        if (r.optJSONObject("map")?.optString("id") != map || r.optString("layer") != layer) return false
        if (r.optJSONObject("answers")?.optJSONObject("editing")?.optLong("oid") == oid) return true
        return gone(listOf(r), map).let { a -> (0 until a.length()).any { a.getJSONObject(it).getLong("oid") == oid } }
    }

    /** Where what waits is, to be drawn on the map: the new and the moved. Each names its record by when it was made. */
    fun shapes(waiting: List<JSONObject>, map: String): JSONArray {
        val out = JSONArray()
        for (r in waiting) {
            if (r.optJSONObject("map")?.optString("id") != map) continue
            val layers = r.optJSONArray("layers") ?: continue
            for (i in 0 until layers.length()) for (kind in listOf("adds", "updates")) {
                val rows = layers.getJSONObject(i).optJSONArray(kind) ?: continue
                for (j in 0 until rows.length()) rows.getJSONObject(j).optJSONObject("geometry")?.let { out.put(JSONObject(it.toString()).put("record", r.optLong("created"))) }
            }
        }
        return out
    }

    /** What the page calculated of a form's Arcade, as the filler takes it. */
    fun calculated(o: JSONObject): Calculated {
        val rules = HashMap<String, Rule>()
        o.optJSONObject("rules")?.let { r -> r.keys().forEach { name -> rules[name] = rule(r.getJSONObject(name)) } }
        val problems = o.optJSONArray("problems").let { a -> if (a == null) emptyList() else (0 until a.length()).map { a.getString(it) } }
        val said = problems.firstOrNull()?.let { if (it == "other-layers") t("A rule of this form reads another layer, which this app does not do yet.") else t("A rule of this form could not be calculated: {0}", it) }
        return Calculated(rules, o.optJSONObject("values") ?: JSONObject(), said)
    }

    private fun flag(o: JSONObject, name: String) = if (o.has(name)) o.getBoolean(name) else null
    private fun rule(o: JSONObject) = Rule(o.optBoolean("visible", true), flag(o, "required"), flag(o, "editable"), if (o.has("label")) o.getString("label") else null,
        o.optJSONArray("choices")?.let { a -> (0 until a.length()).map { a.getJSONObject(it) }.map { Choice(it.getString("name"), mapOf("" to it.optString("label")), emptyMap()) } })
}
