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
        val code = uri.getQueryParameter("code") ?: throw Refused("The sign-in page sent no code back.", 400)
        if (uri.getQueryParameter("state") != account.state) throw Refused("The sign-in answer was not for this request.", 400)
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
            throw Refused("Your sign-in has ended. Sign in again.", 498)
        }
    }

    suspend fun loadSelf() {
        val self = get("$portal/sharing/rest/community/self?f=json")
        account.username = self.optString("username").ifEmpty { account.username }
        account.fullName = self.optString("fullName").ifEmpty { null }
        val type = self.optString("userLicenseTypeId")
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

    suspend fun formJson(id: String): String = getText("$portal/forms/$id/form.json")

    fun webForm(id: String): Uri = Uri.parse("$portal/forms/$id")

    /** One submission, as `fill.js` `sendLayer` sends it: GlobalIDs, all or nothing. */
    suspend fun submit(record: JSONObject) {
        val url = record.getString("submitUrl").let { if (it.startsWith("http")) it else portal + it }
        val result = post("$url/applyEdits", form(
            "f" to "json", "useGlobalIds" to "true", "rollbackOnFailure" to "true",
            "adds" to record.getJSONArray("adds").toString(),
        ))
        val adds = result.optJSONArray("addResults")
        val first = adds?.optJSONObject(0)
        if (first == null || !first.optBoolean("success")) {
            val err = first?.optJSONObject("error")
            val msg = err?.optString("description")?.ifEmpty { null } ?: err?.optString("message") ?: "The server did not take the record."
            // An earlier attempt that did arrive: the GlobalID is already there (fill.js treats it so too).
            if (Regex("duplicate|unique", RegexOption.IGNORE_CASE).containsMatchIn(msg)) return
            throw Refused(msg, 400)
        }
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
                    ?: "The server answered $status."
                throw Refused(msg, code)
            }
            text
        } catch (e: IOException) {
            throw Offline("The server could not be reached.")
        } finally {
            c.disconnect()
        }
    }
}

object BuildInfo { const val VERSION = "0.1.0" }
