package com.graticula.forms

import android.content.Context
import org.json.JSONObject
import java.io.File
import java.util.UUID

/**
 * What the device keeps (ADR-363 §5.7): each form opened once, so it opens again with no signal, and each submission
 * not yet sent (the Outbox) or sent (Sent), as files in the app's private storage.
 */
class Store(context: Context) {
    private val root = context.filesDir
    private val forms = File(root, "forms").apply { mkdirs() }
    private val outbox = File(root, "outbox").apply { mkdirs() }
    private val sent = File(root, "sent").apply { mkdirs() }
    private val drafts = File(root, "drafts").apply { mkdirs() }

    /** A submission being filled in, kept after every change, so neither a rotation nor the system closing the app loses it. */
    fun saveDraft(name: String, json: JSONObject): Kept {
        val f = File(drafts, "$name.json")
        f.writeText(json.toString())
        return Kept(f, json)
    }
    fun drafts(formId: String? = null) = list(drafts, formId).sortedByDescending { it.json.optLong("saved") }

    fun keepForm(id: String, json: String) = File(forms, "$id.json").writeText(json)
    fun form(id: String): String? = File(forms, "$id.json").takeIf { it.exists() }?.readText()

    /** The list of forms as it last came from the server, so the forms opened before can be reached with no signal. */
    fun keepList(items: List<FormItem>) = File(root, "list.json").writeText(org.json.JSONArray(items.map {
        JSONObject().put("id", it.id).put("title", it.title).put("owner", it.owner).put("access", it.access).put("modified", it.modified).put("snippet", it.snippet).put("url", it.url)
    }).toString())
    fun list(): List<FormItem> = runCatching {
        val a = org.json.JSONArray(File(root, "list.json").readText())
        (0 until a.length()).map { a.getJSONObject(it) }.filter { File(forms, it.getString("id") + ".json").exists() }
            .map { FormItem(it.getString("id"), it.optString("title"), it.optString("owner"), it.optString("access"), it.optLong("modified"), it.optStringOrNull("snippet"), it.optStringOrNull("url")) }
    }.getOrDefault(emptyList())

    data class Kept(val file: File, val json: JSONObject) {
        val formId get() = json.optString("formId")
        val created get() = json.optLong("created")
        val message get() = json.optString("message")
    }

    fun queue(record: JSONObject): Kept {
        val f = File(outbox, UUID.randomUUID().toString() + ".json")
        f.writeText(record.toString())
        return Kept(f, record)
    }

    fun outbox(formId: String? = null) = list(outbox, formId)
    fun sent(formId: String? = null) = list(sent, formId)

    private fun list(dir: File, formId: String?) = (dir.listFiles() ?: emptyArray())
        .mapNotNull { f -> runCatching { Kept(f, JSONObject(f.readText())) }.getOrNull() }
        .filter { formId == null || it.formId == formId }
        .sortedByDescending { it.created }

    fun markSent(k: Kept) {
        k.json.put("sentAt", System.currentTimeMillis()).remove("message")
        k.json.remove("answers")
        k.json.optJSONArray("attachments")?.let { a -> for (i in 0 until a.length()) File(a.getJSONObject(i).optString("path")).delete() }
        File(sent, k.file.name).writeText(k.json.toString())
        k.file.delete()
    }

    fun save(k: Kept) { k.file.writeText(k.json.toString()) }

    /** Where a photo or a signature waits until its submission is sent. */
    val media = File(root, "media").apply { mkdirs() }

    fun markFailed(k: Kept, message: String) {
        k.json.put("message", message)
        k.file.writeText(k.json.toString())
    }

    fun discard(k: Kept) { k.file.delete() }

    /** What waits to be sent under a draft's name: the draft is a newer version of it, and it stays until that is finished. */
    fun original(name: String): Kept? = File(outbox, "$name.json").takeIf { it.exists() }?.let { f -> runCatching { Kept(f, JSONObject(f.readText())) }.getOrNull() }
    /** Whether a newer version of it is a draft. */
    fun revised(k: Kept) = File(drafts, k.file.name).exists()
    /** The newer version takes the place of what waits. */
    fun replace(k: Kept, record: JSONObject): Kept { k.file.writeText(record.toString()); return Kept(k.file, record) }
    /** What waits is given up, and its newer version with it. */
    fun giveUp(k: Kept) { File(drafts, k.file.name).delete(); k.file.delete() }

    /** Whether the server has taken a part of it. */
    fun arrived(k: Kept): Boolean {
        val editing = k.json.optJSONObject("answers")?.has("editing") == true
        return (k.json.optJSONObject("attached")?.length() ?: 0) > 0 || (k.json.optJSONObject("done")?.length() ?: 0) > k.json.optInt("given", if (editing) 1 else 0)
    }

    fun clearAll() { listOf(forms, outbox, sent, drafts, media).forEach { d -> d.listFiles()?.forEach { it.delete() } }; File(root, "list.json").delete() }
}
