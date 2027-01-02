package com.graticula.forms

import android.net.Uri
import com.graticula.mobile.Account
import com.graticula.mobile.Offline
import com.graticula.mobile.Portal
import com.graticula.mobile.Refused
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

/** A form as the list names it. [url]: the service its answers go to, once it has one. */
data class FormItem(val id: String, val title: String, val owner: String, val access: String, val modified: Long, val snippet: String?, val url: String? = null)

/** The server as an app that fills in forms asks it: the forms, one form with its lists, and a submission sent (ADR-363 §5.4). */
open class FormsPortal(account: Account, clientId: String, redirect: String, private val agent: String) : Portal(account, clientId, redirect, agent) {
    suspend fun forms(): List<FormItem> {
        val body = get("$portal/sharing/rest/search?" + form(
            "q" to "type:\"Form\"", "num" to "100", "sortField" to "modified", "sortOrder" to "desc", "f" to "json",
        ))
        val arr = body.getJSONArray("results")
        return (0 until arr.length()).map { i ->
            val o = arr.getJSONObject(i)
            FormItem(o.getString("id"), o.optString("title"), o.optString("owner"), o.optString("access"),
                o.optLong("modified"), o.optStringOrNull("snippet"), o.optStringOrNull("url"))
        }
    }

    /**
     * The form, with each CSV its select_*_from_file questions read put inside it under "files" (ADR-363 condition 4):
     * kept on the device as one document, the lists are there offline. A CSV that cannot be read is left out, and the
     * form names it as a reason it cannot be filled in.
     */
    suspend fun formJson(id: String): String {
        val doc = JSONObject(getText("$portal/forms/$id/form.json"))
        val names = LinkedHashSet<String>()
        fun walk(n: JSONObject) {
            if (n.optString("kind") == "question" && n.optString("type").endsWith("_from_file")) n.optStringOrNull("file")?.let { names.add(it) }
            n.optJSONArray("body")?.let { b -> for (i in 0 until b.length()) walk(b.getJSONObject(i)) }
        }
        doc.optJSONObject("form")?.optJSONObject("root")?.let { walk(it) }
        if (names.isNotEmpty()) {
            val files = JSONObject()
            for (name in names) {
                for (path in listOf(name, "media/$name")) {
                    val text = runCatching { getText("$portal/sharing/rest/content/items/$id/resources/" + path.split('/').joinToString("/") { enc(it).replace("+", "%20") }) }.getOrNull()
                    if (text != null && !(text.trimStart().startsWith("{") && text.contains("\"error\""))) { files.put(name, text); break }
                }
            }
            doc.put("files", files)
        }
        return doc.toString()
    }

    fun webForm(id: String): Uri = Uri.parse("$portal/forms/$id")

    /**
     * One submission, as `fill.js` `sendRecord` sends it: each layer's rows by GlobalID, parents first and all or nothing
     * per layer, then each file to the row it belongs to. What has arrived is written into the record as it arrives
     * ([save]), so a submission cut off halfway resumes rather than sending its rows twice.
     */
    suspend fun send(record: JSONObject, save: () -> Unit) {
        val done = record.optJSONObject("done") ?: JSONObject().also { record.put("done", it) }
        val attached = record.optJSONObject("attached") ?: JSONObject().also { record.put("attached", it) }
        val layers = record.getJSONArray("layers")
        for (li in 0 until layers.length()) {
            val layer = layers.getJSONObject(li)
            val adds = layer.optJSONArray("adds") ?: JSONArray()
            val updates = layer.optJSONArray("updates") ?: JSONArray()
            val deletes = layer.optJSONArray("deletes") ?: JSONArray()
            // A layer without GlobalIDs takes its rows all the same; one cut off while its answer was on its way may then arrive twice.
            val global = layer.optString("globalId", "globalid")
            val ids = layer.optJSONArray("ids")
            fun idOf(i: Int) = ids?.getString(i) ?: adds.getJSONObject(i).getJSONObject("attributes").getString("globalid")
            val waiting = (0 until adds.length()).filter { !done.has(idOf(it)) }
            val changed = "changed/$li"
            if (waiting.isEmpty() && (done.has(changed) || updates.length() + deletes.length() == 0)) continue
            val first = !done.has(changed)
            val result = post(absolute(layer.getString("submitUrl")) + "/applyEdits", form(
                "f" to "json", "useGlobalIds" to (if (global.isNotEmpty() && waiting.isNotEmpty()) "true" else null), "rollbackOnFailure" to "true",
                "adds" to (if (waiting.isNotEmpty()) JSONArray(waiting.map { adds.getJSONObject(it) }).toString() else null),
                "updates" to (if (first && updates.length() > 0) updates.toString() else null),
                "deletes" to (if (first && deletes.length() > 0) deletes.join(",") else null),
            ))
            val refusals = ArrayList<String>()
            fun why(r: JSONObject?): String {
                val err = r?.optJSONObject("error")
                return err?.optString("description")?.ifEmpty { null } ?: err?.optString("message")?.ifEmpty { null } ?: t("The server did not take the record.")
            }
            val results = result.optJSONArray("addResults")
            waiting.forEachIndexed { at, i ->
                val r = results?.optJSONObject(at)
                if (r != null && r.optBoolean("success")) { done.put(idOf(i), r.optLong("objectId", -1)); return@forEachIndexed }
                val msg = why(r)
                // A row an earlier attempt delivered: its GlobalID is already there (fill.js reads it so too).
                if (global.isNotEmpty() && Regex("duplicate|unique", RegexOption.IGNORE_CASE).containsMatchIn(msg)) done.put(idOf(i), -1) else refusals.add(msg)
            }
            if (first && updates.length() + deletes.length() > 0) {
                fun bad(name: String, n: Int) = (0 until n).map { result.optJSONArray(name)?.optJSONObject(it) }.filter { it?.optBoolean("success") != true }
                // A row that is no longer there: its deletion has nothing left to do, and its change is said as that rather than by its number.
                for (b in bad("updateResults", updates.length())) refusals.add(if (gone(layer.getString("url"), b)) t("It is no longer on the server, so your changes cannot be sent. Someone has deleted it.") else why(b))
                for (b in bad("deleteResults", deletes.length())) if (!gone(layer.getString("url"), b)) refusals.add(why(b))
                if (refusals.isEmpty()) done.put(changed, true)
            }
            save()
            if (refusals.isNotEmpty()) throw Refused(refusals.distinct().joinToString(" "), 400)
        }
        val files = record.optJSONArray("attachments") ?: JSONArray()
        for (i in 0 until files.length()) {
            val f = files.getJSONObject(i)
            val key = f.getString("globalid") + "/" + f.getString("question")
            if (attached.has(key)) continue
            val oid = done.optLong(f.getString("globalid"), Long.MIN_VALUE)
            if (oid == Long.MIN_VALUE) throw Refused(t("The row of {0} was not added.", f.getString("question")), 400)
            if (oid == -1L) throw Refused(t("The record reached the server on an earlier attempt, but this device could not learn which row it became, so {0} could not be attached.", f.getString("name")), 400)
            val answer = upload(
                absolute(f.getString("submitUrl")) + "/" + oid + "/addAttachment" + (if (f.optBoolean("global", true)) "?parentGlobalId=" + URLEncoder.encode(f.getString("globalid"), "UTF-8") else ""),
                // A layer's own photo (`__photo`) belongs to no question of a form, so none is named.
                f.getString("question").takeUnless { it.startsWith("__") }, java.io.File(f.getString("path")), f.getString("name"), f.getString("type"),
            )
            val r = answer.optJSONObject("addAttachmentResult")
            if (r != null && !r.optBoolean("success", true)) {
                throw Refused(r.optJSONObject("error")?.optString("description")?.ifEmpty { null } ?: t("The attachment was refused."), 400)
            }
            attached.put(key, true)
            save()
        }
    }

    /** Whether the row a change was refused for is not there any more, asked of the layer and not read out of the refusal's words. */
    private suspend fun gone(url: String, refusal: JSONObject?): Boolean {
        val oid = refusal?.optLong("objectId", -1) ?: -1
        if (oid < 0) return false
        return try { get(absolute(url) + "/query?f=json&returnCountOnly=true&where=1%3D1&objectIds=$oid").optInt("count", -1) == 0 } catch (e: Refused) { false }
    }

    fun absolute(url: String) = if (url.startsWith("http")) url else portal + url

    /** `multipart/form-data`: `f`, then `keywords` (the question, before the file, as fill.js sends it), then the file. */
    protected suspend fun upload(url: String, keywords: String?, file: java.io.File, name: String, type: String, part: String = "attachment"): JSONObject = withContext(Dispatchers.IO) {
        val token = if (own(url)) fresh() else null
        val boundary = "----graticula" + System.nanoTime()
        val c = URL(url).openConnection() as HttpURLConnection
        try {
            c.requestMethod = "POST"
            c.doOutput = true
            c.connectTimeout = 15_000
            c.readTimeout = 120_000
            c.setRequestProperty("Accept", "application/json")
            c.setRequestProperty("User-Agent", agent)
            if (token != null) c.setRequestProperty("Authorization", "Bearer $token")
            c.setRequestProperty("Content-Type", "multipart/form-data; boundary=$boundary")
            c.outputStream.use { out ->
                fun field(n: String, v: String) = out.write("--$boundary\r\nContent-Disposition: form-data; name=\"$n\"\r\n\r\n$v\r\n".toByteArray())
                field("f", "json")
                if (keywords != null) field("keywords", keywords)
                if (token != null) field("token", token)
                out.write("--$boundary\r\nContent-Disposition: form-data; name=\"$part\"; filename=\"$name\"\r\nContent-Type: $type\r\n\r\n".toByteArray())
                file.inputStream().use { it.copyTo(out) }
                out.write("\r\n--$boundary--\r\n".toByteArray())
            }
            val status = c.responseCode
            val text = (if (status >= 400) c.errorStream else c.inputStream)?.bufferedReader()?.readText() ?: ""
            val json = runCatching { JSONObject(text) }.getOrNull() ?: JSONObject()
            json.optJSONObject("error")?.let { throw Refused(it.optString("message").ifEmpty { t("The attachment was refused.") }, it.optInt("code", status)) }
            if (status >= 400) throw Refused(t("The server answered {0}.", status), status)
            json
        } catch (e: IOException) {
            throw Offline(t("The server could not be reached."))
        } finally { c.disconnect() }
    }

}
