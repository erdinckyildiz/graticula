package com.graticula.mobile

import android.content.Context
import android.net.Uri
import android.util.Base64
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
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

/**
 * An organisation's server as the apps talk to it: the sign-in, who signed in, and requests in their name. Graticula Forms and
 * Graticula Field each name their own OAuth app (ADR-363 §5.3, ADR-398 §5.6).
 */
open class Portal(protected val account: Account, private val clientId: String, private val redirect: String, private val agent: String) {
    companion object {
        /** `dev.example.com` → `https://dev.example.com`; a path base is kept, a trailing slash and `/home` are not. */
        fun normalize(input: String): String {
            var s = input.trim().trimEnd('/')
            if (!s.startsWith("http://") && !s.startsWith("https://")) s = "https://$s"
            s = s.removeSuffix("/home").removeSuffix("/sharing/rest").removeSuffix("/sharing")
            return s.trimEnd('/')
        }

        fun enc(s: String) = URLEncoder.encode(s, "UTF-8")
        fun form(vararg p: Pair<String, String?>) =
            p.filter { it.second != null }.joinToString("&") { enc(it.first) + "=" + enc(it.second!!) }
    }

    protected val portal get() = account.portal ?: throw IllegalStateException("No organisation chosen.")
    private val refreshing = Mutex()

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
            "client_id" to clientId, "response_type" to "code", "redirect_uri" to redirect,
            "code_challenge" to challenge, "code_challenge_method" to "S256", "state" to state, "expiration" to "20160",
        ))
    }

    /** The browser came back to `graticula-forms://auth/?code=…&state=…`. */
    suspend fun finishSignIn(uri: Uri) {
        uri.getQueryParameter("error")?.let { throw Refused(uri.getQueryParameter("error_description") ?: it, 401) }
        val code = uri.getQueryParameter("code") ?: throw Refused(t("The sign-in page sent no code back."), 400)
        if (uri.getQueryParameter("state") != account.state) throw Refused(t("The sign-in answer was not for this request."), 400)
        val body = post("$portal/sharing/rest/oauth2/token", form(
            "client_id" to clientId, "grant_type" to "authorization_code", "code" to code,
            "redirect_uri" to redirect, "code_verifier" to account.verifier,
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

    /** The token, renewed when it is about to end; once, however many ask for it at a time. */
    protected suspend fun fresh(): String? = refreshing.withLock {
        val token = account.token ?: return@withLock null
        if (System.currentTimeMillis() < account.expires - 60_000) return@withLock token
        val refresh = account.refresh ?: return@withLock token
        try {
            keep(post("$portal/sharing/rest/oauth2/token", form(
                "client_id" to clientId, "grant_type" to "refresh_token", "refresh_token" to refresh,
            ), auth = false))
            account.token
        } catch (e: Refused) {
            // A server that is starting or failing has not refused anybody.
            if (e.code >= 500 || e.code == 429) throw Offline(t("The server could not be reached."))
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

    // ------------------------------------------------------------------------------------------- what is new (ADR-400)

    /** A page of this organisation's; null for an address that is not a path on it. */
    fun page(path: String): Uri? = if (path.startsWith("/") && !path.startsWith("//") && account.portal != null) Uri.parse(portal + path) else null

    /** How many are unread, and the newest of them. */
    suspend fun news(): Pair<Int, List<Told>> = get("$portal/notifications?unread=true&num=50").let { it.optInt("unread") to Told.all(it.getJSONArray("notifications")) }

    suspend fun newsRead(id: String) { postJson("$portal/notifications/read", JSONObject().put("ids", org.json.JSONArray(listOf(id)))) }

    // ------------------------------------------------------------------------------------------- http

    protected suspend fun get(url: String, auth: Boolean = true): JSONObject = JSONObject(getText(url, auth))

    protected suspend fun getText(url: String, auth: Boolean = true): String = request("GET", url, null, auth)

    protected suspend fun post(url: String, body: String, auth: Boolean = true): JSONObject = JSONObject(request("POST", url, body, auth))

    protected suspend fun postJson(url: String, body: JSONObject): JSONObject = JSONObject(request("POST", url, body.toString(), true, json = true))

    /** Whether an address is this organisation's: the person's token goes nowhere else. */
    fun own(url: String) = url.startsWith("$portal/")

    /** A file of this server's, a picture for one, in the person's name. */
    suspend fun bytes(url: String): ByteArray = withContext(Dispatchers.IO) {
        val token = if (own(url)) fresh() else null
        val c = (URL(url).openConnection() as HttpURLConnection)
        try {
            c.connectTimeout = 15_000
            c.readTimeout = 60_000
            c.setRequestProperty("User-Agent", agent)
            if (token != null) c.setRequestProperty("Authorization", "Bearer $token")
            // Read to its end and left open, the connection serves the next of many: an area asks for thousands.
            if (c.responseCode >= 400) throw Refused(t("The server answered {0}.", c.responseCode), c.responseCode)
            c.inputStream.use { it.readBytes() }
        } catch (e: IOException) {
            c.disconnect(); throw Offline(t("The server could not be reached."))
        }
    }

    private suspend fun request(method: String, url: String, body: String?, auth: Boolean, json: Boolean = false): String = withContext(Dispatchers.IO) {
        val token = if (auth && own(url)) fresh() else null
        val c = (URL(url).openConnection() as HttpURLConnection)
        try {
            c.requestMethod = method
            c.connectTimeout = 15_000
            c.readTimeout = 30_000
            c.setRequestProperty("Accept", "application/json")
            c.setRequestProperty("User-Agent", agent)
            if (token != null) c.setRequestProperty("Authorization", "Bearer $token")
            var payload = body
            if (token != null && method == "POST" && !json) payload = (payload?.let { "$it&" } ?: "") + "token=" + URLEncoder.encode(token, "UTF-8")
            if (payload != null) {
                c.doOutput = true
                c.setRequestProperty("Content-Type", if (json) "application/json" else "application/x-www-form-urlencoded")
                c.outputStream.use { it.write(payload.toByteArray()) }
            }
            val status = c.responseCode
            val text = (if (status >= 400) c.errorStream else c.inputStream)?.bufferedReader()?.readText() ?: ""
            val answer = runCatching { JSONObject(text) }.getOrNull()
            val err = answer?.optJSONObject("error")
            if (status >= 400 || err != null) {
                val code = err?.optInt("code", status) ?: status
                val msg = err?.optString("message")?.ifEmpty { null }
                    ?: answer?.optString("error_description")?.ifEmpty { null }
                    ?: answer?.optString("message")?.ifEmpty { null }
                    ?: t("The server answered {0}.", status)
                throw Refused(t(msg), code)
            }
            text
        } catch (e: IOException) {
            throw Offline(t("The server could not be reached."))
        } finally {
            c.disconnect()
        }
    }
}
