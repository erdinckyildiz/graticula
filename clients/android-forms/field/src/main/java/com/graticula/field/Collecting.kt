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
data class OpenMap(val item: MapItem, val draft: String? = null)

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
        app.store.keepList(listed.filter { f -> near.any { it.id == f.id } })
        return out
    }

    /** What "Add" offers, in the map's order from its top layer down: a layer with a form is filled in through it. */
    fun offers(layers: List<LayerInfo>, forms: Map<String, List<FormDoc>>): List<Offer> = layers.asReversed().flatMap { l ->
        val of = forms[l.id].orEmpty()
        if (of.isNotEmpty()) of.map { Offer(l, it.title, it, null) }
        else if (l.create) l.templates.map { Offer(l, it.name.ifEmpty { l.title }, null, it.key) } else emptyList()
    }

    fun place(points: List<Vertex>) = com.graticula.forms.Vertices.text(points)

    /** A point put elsewhere, kept and sent as a submission is. */
    fun move(title: String, url: String, oidField: String, oid: Long, to: Vertex): JSONObject {
        val feature = JSONObject().put("attributes", JSONObject().put(oidField, oid)).put("geometry", JSONObject().put("x", to.lon).put("y", to.lat).put("spatialReference", JSONObject().put("wkid", 4326)))
        return JSONObject().put("formId", "").put("title", title).put("created", System.currentTimeMillis())
            .put("layers", JSONArray().put(JSONObject().put("url", url).put("submitUrl", url).put("updates", JSONArray().put(feature)))).put("attachments", JSONArray()).put("done", JSONObject()).put("attached", JSONObject())
    }

    /** A feature's deletion, kept and sent as a submission is. */
    fun deletion(title: String, url: String, oid: Long): JSONObject = JSONObject().put("formId", "").put("title", title).put("deletes", true).put("created", System.currentTimeMillis())
        .put("layers", JSONArray().put(JSONObject().put("url", url).put("submitUrl", url).put("deletes", JSONArray().put(oid)))).put("attachments", JSONArray()).put("done", JSONObject()).put("attached", JSONObject())

    /** Where what waits is, to be drawn on the map: the new and the moved. */
    fun shapes(waiting: List<JSONObject>, map: String): JSONArray {
        val out = JSONArray()
        for (r in waiting) {
            if (r.optJSONObject("map")?.optString("id") != map) continue
            val layers = r.optJSONArray("layers") ?: continue
            for (i in 0 until layers.length()) for (kind in listOf("adds", "updates")) {
                val rows = layers.getJSONObject(i).optJSONArray(kind) ?: continue
                for (j in 0 until rows.length()) rows.getJSONObject(j).optJSONObject("geometry")?.let { out.put(it) }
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
