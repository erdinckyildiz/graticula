package com.graticula.forms

import android.net.Uri
import com.graticula.mobile.Account
import com.graticula.mobile.Offline
import com.graticula.mobile.Portal
import com.graticula.mobile.Refused
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

class Api(account: Account) : Portal(account, CLIENT_ID, REDIRECT, AGENT) {
    companion object {
        const val CLIENT_ID = "graticula-forms"
        const val REDIRECT = "graticula-forms://auth/"
        private const val AGENT = "GraticulaForms/" + BuildInfo.VERSION + " Android"
    }

    // ------------------------------------------------------------------------------------------- forms

    data class Item(val id: String, val title: String, val owner: String, val access: String, val modified: Long, val snippet: String?)

    suspend fun forms(): List<Item> {
        val body = get("$portal/sharing/rest/search?" + form(
            "q" to "type:\"Form\"", "num" to "100", "sortField" to "modified", "sortOrder" to "desc", "f" to "json",
        ))
        val arr = body.getJSONArray("results")
        return (0 until arr.length()).map { i ->
            val o = arr.getJSONObject(i)
            Item(o.getString("id"), o.optString("title"), o.optString("owner"), o.optString("access"),
                o.optLong("modified"), o.optStringOrNull("snippet"))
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
            val adds = layer.getJSONArray("adds")
            val pending = org.json.JSONArray()
            for (i in 0 until adds.length()) {
                val gid = adds.getJSONObject(i).getJSONObject("attributes").getString("globalid")
                if (!done.has(gid)) pending.put(adds.getJSONObject(i))
            }
            if (pending.length() == 0) continue
            val result = post(absolute(layer.getString("submitUrl")) + "/applyEdits", form(
                "f" to "json", "useGlobalIds" to "true", "rollbackOnFailure" to "true", "adds" to pending.toString(),
            ))
            val results = result.optJSONArray("addResults")
            val refusals = ArrayList<String>()
            for (i in 0 until pending.length()) {
                val gid = pending.getJSONObject(i).getJSONObject("attributes").getString("globalid")
                val r = results?.optJSONObject(i)
                if (r != null && r.optBoolean("success")) { done.put(gid, r.optLong("objectId", -1)); continue }
                val err = r?.optJSONObject("error")
                val msg = err?.optString("description")?.ifEmpty { null } ?: err?.optString("message") ?: t("The server did not take the record.")
                // A row an earlier attempt delivered: its GlobalID is already there (fill.js reads it so too).
                if (Regex("duplicate|unique", RegexOption.IGNORE_CASE).containsMatchIn(msg)) done.put(gid, -1) else refusals.add(msg)
            }
            save()
            if (refusals.isNotEmpty()) throw Refused(refusals.distinct().joinToString(" "), 400)
        }
        val files = record.optJSONArray("attachments") ?: org.json.JSONArray()
        for (i in 0 until files.length()) {
            val f = files.getJSONObject(i)
            val key = f.getString("globalid") + "/" + f.getString("question")
            if (attached.has(key)) continue
            val oid = done.optLong(f.getString("globalid"), Long.MIN_VALUE)
            if (oid == Long.MIN_VALUE) throw Refused(t("The row of {0} was not added.", f.getString("question")), 400)
            if (oid == -1L) throw Refused(t("The record reached the server on an earlier attempt, but this device could not learn which row it became, so {0} could not be attached.", f.getString("name")), 400)
            val answer = upload(
                absolute(f.getString("submitUrl")) + "/" + oid + "/addAttachment?parentGlobalId=" + URLEncoder.encode(f.getString("globalid"), "UTF-8"),
                f.getString("question"), java.io.File(f.getString("path")), f.getString("name"), f.getString("type"),
            )
            val r = answer.optJSONObject("addAttachmentResult")
            if (r != null && !r.optBoolean("success", true)) {
                throw Refused(r.optJSONObject("error")?.optString("description")?.ifEmpty { null } ?: t("The attachment was refused."), 400)
            }
            attached.put(key, true)
            save()
        }
    }

    private fun absolute(url: String) = if (url.startsWith("http")) url else portal + url

    /** `multipart/form-data`: `f`, then `keywords` (the question, before the file, as fill.js sends it), then the file. */
    private suspend fun upload(url: String, keywords: String, file: java.io.File, name: String, type: String): JSONObject = withContext(Dispatchers.IO) {
        val token = fresh()
        val boundary = "----graticula" + System.nanoTime()
        val c = URL(url).openConnection() as HttpURLConnection
        try {
            c.requestMethod = "POST"
            c.doOutput = true
            c.connectTimeout = 15_000
            c.readTimeout = 120_000
            c.setRequestProperty("Accept", "application/json")
            c.setRequestProperty("User-Agent", AGENT)
            if (token != null) c.setRequestProperty("Authorization", "Bearer $token")
            c.setRequestProperty("Content-Type", "multipart/form-data; boundary=$boundary")
            c.outputStream.use { out ->
                fun field(n: String, v: String) = out.write("--$boundary\r\nContent-Disposition: form-data; name=\"$n\"\r\n\r\n$v\r\n".toByteArray())
                field("f", "json")
                field("keywords", keywords)
                if (token != null) field("token", token)
                out.write("--$boundary\r\nContent-Disposition: form-data; name=\"attachment\"; filename=\"$name\"\r\nContent-Type: $type\r\n\r\n".toByteArray())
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

object BuildInfo { const val VERSION = "0.1.0" }
