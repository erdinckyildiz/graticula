package com.graticula.forms

import android.content.Context
import android.net.Uri
import android.util.Base64
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.security.MessageDigest
import java.security.SecureRandom

/** The server refused, in its own words. */
class Refused(message: String, val code: Int) : Exception(message)

/** The server could not be reached. */
class Offline(message: String) : Exception(message)

/**
 * The account on this device: which organisation, and — when signed in — who, with the OAuth tokens (ADR-363 §5.3).
 * Kept in the app's private preferences, which no other app reads.
 */
class Account(context: Context) {
    private val prefs = context.getSharedPreferences("account", Context.MODE_PRIVATE)

    var portal: String? get() = prefs.getString("portal", null); set(v) = prefs.edit().putString("portal", v).apply()
    var token: String? get() = prefs.getString("token", null); set(v) = prefs.edit().putString("token", v).apply()
    var refresh: String? get() = prefs.getString("refresh", null); set(v) = prefs.edit().putString("refresh", v).apply()
    var expires: Long get() = prefs.getLong("expires", 0); set(v) = prefs.edit().putLong("expires", v).apply()
    var username: String? get() = prefs.getString("username", null); set(v) = prefs.edit().putString("username", v).apply()
    var fullName: String? get() = prefs.getString("fullName", null); set(v) = prefs.edit().putString("fullName", v).apply()
    var role: String? get() = prefs.getString("role", null); set(v) = prefs.edit().putString("role", v).apply()
    var orgName: String? get() = prefs.getString("orgName", null); set(v) = prefs.edit().putString("orgName", v).apply()
    var verifier: String? get() = prefs.getString("verifier", null); set(v) = prefs.edit().putString("verifier", v).apply()
    var state: String? get() = prefs.getString("state", null); set(v) = prefs.edit().putString("state", v).apply()

    var anonymous: Boolean get() = prefs.getBoolean("anonymous", false); set(v) = prefs.edit().putBoolean("anonymous", v).apply()

    val signedIn get() = token != null

    fun signOut() {
        prefs.edit().remove("token").remove("refresh").remove("expires").remove("username").remove("fullName")
            .remove("role").remove("anonymous").apply()
    }

    fun forget() { prefs.edit().clear().apply() }
}

class Api(private val account: Account) {
    companion object {
        const val CLIENT_ID = "graticula-forms"
        const val REDIRECT = "graticula-forms://auth/"

        /** `dev.example.com` → `https://dev.example.com`; a path base is kept, a trailing slash and `/home` are not. */
        fun normalize(input: String): String {
            var s = input.trim().trimEnd('/')
            if (!s.startsWith("http://") && !s.startsWith("https://")) s = "https://$s"
            s = s.removeSuffix("/home").removeSuffix("/sharing/rest").removeSuffix("/sharing")
            return s.trimEnd('/')
        }

        private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")
        fun form(vararg p: Pair<String, String?>) =
            p.filter { it.second != null }.joinToString("&") { enc(it.first) + "=" + enc(it.second!!) }
    }

    private val portal get() = account.portal ?: throw IllegalStateException("No organisation chosen.")

    // ------------------------------------------------------------------------------------------- sign-in

    /** The address the system browser opens: the organisation's own sign-in page, with PKCE (S256). */
    fun authorizeUrl(): Uri {
        val random = SecureRandom()
        val bytes = ByteArray(32).also { random.nextBytes(it) }
        val verifier = Base64.encodeToString(bytes, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP)
        val challenge = Base64.encodeToString(
            MessageDigest.getInstance("SHA-256").digest(verifier.toByteArray()),
            Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP
        )
        val state = ByteArray(16).also { random.nextBytes(it) }.joinToString("") { "%02x".format(it) }
        account.verifier = verifier
        account.state = state
        return Uri.parse("$portal/sharing/rest/oauth2/authorize?" + form(
            "client_id" to CLIENT_ID, "response_type" to "code", "redirect_uri" to REDIRECT,
            "code_challenge" to challenge, "code_challenge_method" to "S256", "state" to state, "expiration" to "20160",
        ))
    }

    /** The browser came back to `graticula-forms://auth/?code=…&state=…`. */
    suspend fun finishSignIn(uri: Uri) {
        uri.getQueryParameter("error")?.let { throw Refused(uri.getQueryParameter("error_description") ?: it, 401) }
        val code = uri.getQueryParameter("code") ?: throw Refused(t("The sign-in page sent no code back."), 400)
        if (uri.getQueryParameter("state") != account.state) throw Refused(t("The sign-in answer was not for this request."), 400)
        val body = post("$portal/sharing/rest/oauth2/token", form(
            "client_id" to CLIENT_ID, "grant_type" to "authorization_code", "code" to code,
            "redirect_uri" to REDIRECT, "code_verifier" to account.verifier,
        ), auth = false)
        keep(body)
        account.verifier = null
        account.state = null
        loadSelf()
    }

    private fun keep(body: JSONObject) {
        account.token = body.getString("access_token")
        body.optString("refresh_token").ifEmpty { null }?.let { account.refresh = it }
        account.expires = System.currentTimeMillis() + body.optLong("expires_in", 1800) * 1000
        body.optString("username").ifEmpty { null }?.let { account.username = it }
    }

    private suspend fun fresh(): String? {
        val token = account.token ?: return null
        if (System.currentTimeMillis() < account.expires - 60_000) return token
        val refresh = account.refresh ?: return token
        return try {
            keep(post("$portal/sharing/rest/oauth2/token", form(
                "client_id" to CLIENT_ID, "grant_type" to "refresh_token", "refresh_token" to refresh,
            ), auth = false))
            account.token
        } catch (e: Refused) {
            account.signOut()
            throw Refused(t("Your sign-in has ended. Sign in again."), 498)
        }
    }

    suspend fun loadSelf() {
        val self = get("$portal/sharing/rest/community/self?f=json")
        account.username = self.optString("username").ifEmpty { account.username }
        account.fullName = self.optString("fullName").ifEmpty { null }
        val type = self.optString("userLicenseTypeId")
        // Kept in English and translated where it is shown, so it follows the device when its language changes.
        account.role = when {
            type.contains("viewer", ignoreCase = true) -> "Viewer"
            self.optString("role") == "org_admin" -> "Administrator"
            self.optString("role") == "org_publisher" -> "Publisher"
            self.optString("role") == "org_user" -> "User"
            else -> self.optString("roleId").ifEmpty { self.optString("role") }.replaceFirstChar { it.uppercase() }
        }
    }

    suspend fun loadOrg() {
        val info = get("$portal/sharing/rest/portals/self?f=json", auth = false)
        account.orgName = info.optString("name").ifEmpty { null }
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
            c.setRequestProperty("User-Agent", "GraticulaForms/" + BuildInfo.VERSION + " Android")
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

    // ------------------------------------------------------------------------------------------- http

    private suspend fun get(url: String, auth: Boolean = true): JSONObject = JSONObject(getText(url, auth))

    private suspend fun getText(url: String, auth: Boolean = true): String = request("GET", url, null, auth)

    private suspend fun post(url: String, body: String, auth: Boolean = true): JSONObject = JSONObject(request("POST", url, body, auth))

    private suspend fun request(method: String, url: String, body: String?, auth: Boolean): String = withContext(Dispatchers.IO) {
        val token = if (auth) fresh() else null
        val c = (URL(url).openConnection() as HttpURLConnection)
        try {
            c.requestMethod = method
            c.connectTimeout = 15_000
            c.readTimeout = 30_000
            c.setRequestProperty("Accept", "application/json")
            c.setRequestProperty("User-Agent", "GraticulaForms/" + BuildInfo.VERSION + " Android")
            if (token != null) c.setRequestProperty("Authorization", "Bearer $token")
            var payload = body
            if (token != null && method == "POST") payload = (payload?.let { "$it&" } ?: "") + "token=" + URLEncoder.encode(token, "UTF-8")
            if (payload != null) {
                c.doOutput = true
                c.setRequestProperty("Content-Type", "application/x-www-form-urlencoded")
                c.outputStream.use { it.write(payload.toByteArray()) }
            }
            val status = c.responseCode
            val text = (if (status >= 400) c.errorStream else c.inputStream)?.bufferedReader()?.readText() ?: ""
            val json = runCatching { JSONObject(text) }.getOrNull()
            val err = json?.optJSONObject("error")
            if (status >= 400 || err != null) {
                val code = err?.optInt("code", status) ?: status
                val msg = err?.optString("message")?.ifEmpty { null }
                    ?: json?.optString("error_description")?.ifEmpty { null }
                    ?: json?.optString("message")?.ifEmpty { null }
                    ?: t("The server answered {0}.", status)
                throw Refused(msg, code)
            }
            text
        } catch (e: IOException) {
            throw Offline(t("The server could not be reached."))
        } finally {
            c.disconnect()
        }
    }
}

object BuildInfo { const val VERSION = "0.1.0" }
