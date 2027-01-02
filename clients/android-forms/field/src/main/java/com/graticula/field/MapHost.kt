package com.graticula.field

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Color
import android.os.Handler
import android.os.Looper
import android.view.ViewGroup
import android.webkit.JavascriptInterface
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.graticula.forms.optStringOrNull
import com.graticula.mobile.Offline
import com.graticula.mobile.Refused
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

/** What may be added to a layer without a form of its own. */
data class Template(val key: String, val name: String)

data class LayerInfo(
    val id: String, val title: String, val visible: Boolean, val url: String, val problem: String, val kind: String, val geometryType: String,
    val create: Boolean, val update: Boolean, val delete: Boolean, val templates: List<Template>, val oidField: String = "objectid",
)

data class Row(val label: String, val value: String, val link: String?)
data class Part(val title: String?, val text: String?, val rows: List<Row>)
data class Found(val layer: String, val layerTitle: String, val oid: Long, val title: String, val parts: List<Part>, val left: Int, val attachments: Boolean, val lon: Double, val lat: Double)

internal fun <T> JSONArray?.each(read: (JSONObject) -> T): List<T> = if (this == null) emptyList() else (0 until length()).map { read(getJSONObject(it)) }

/**
 * The web map, drawn by Studio's own engine in a WebView that holds nothing else (ADR-399 §5.1), and what it says back. It lives as long
 * as the map is open, also while a form covers it: that is where the form's Arcade is calculated.
 */
@SuppressLint("SetJavaScriptEnabled")
class MapHost(context: Context, private val app: FieldApp, private val item: MapItem, /** The area on this phone the map is drawn from. */ private val area: Area? = null) {
    /** Whether the page of this server can take an area; where the frame stands while one is chosen. */
    var takes by mutableStateOf(false)
    var framed by mutableStateOf<JSONArray?>(null)
    sealed class State { object Loading : State(); object Ready : State(); data class Failed(val message: String, val signIn: Boolean = false, /** For want of a connection: tried again by itself. */ val away: Boolean = false) : State() }

    var state by mutableStateOf<State>(State.Loading)
    var layers by mutableStateOf<List<LayerInfo>>(emptyList())
    var found by mutableStateOf<List<Found>>(emptyList())
    /** The layers drawn in part, because there are too many in view, and those that could not be read just now. */
    var partly by mutableStateOf<List<String>>(emptyList())
    var failed by mutableStateOf<List<String>>(emptyList())
    /** Whether what could not be read was out of reach, rather than refused. */
    var away by mutableStateOf(false)
    /** Whether the middle of the map has left the area it is drawn from. */
    var outside by mutableStateOf(false)
    var dragged: () -> Unit = {}
    /** A tap that is not a question about what is there: true when it was taken. */
    var tapped: (Double, Double) -> Boolean = { _, _ -> false }
    /** What was collected and waits, when its shape was tapped: when it was made. */
    var record by mutableStateOf<Long?>(null)

    private val main = Handler(Looper.getMainLooper())
    private val asked = ConcurrentHashMap<Int, CompletableDeferred<JSONObject>>()
    private val next = AtomicInteger()
    private val page = app.api.mapPage()
    private var ended = false
    private var ready = CompletableDeferred<Unit>()
    var view: WebView = make(context)
        private set

    private fun make(context: Context) = WebView(context).apply {
        layoutParams = ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
        setBackgroundColor(Color.rgb(0xF1, 0xF4, 0xF8))
        settings.javaScriptEnabled = true
        settings.domStorageEnabled = true
        settings.allowFileAccess = false
        settings.allowContentAccess = false
        settings.setGeolocationEnabled(false)
        settings.textZoom = 100
        // The page is this server's own and nothing else is opened in here, so nothing else is given the token.
        addJavascriptInterface(Bridge(), "GraticulaFieldApp")
        webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(v: WebView, r: WebResourceRequest) = r.url.toString() != page
            // An area is drawn from the phone, whether there is a connection or not: what is here is not asked for.
            override fun shouldInterceptRequest(v: WebView, r: WebResourceRequest): WebResourceResponse? {
                if (area == null || r.method != "GET") return null
                val (type, file) = app.areas.answer(area, r.url.toString()) ?: return null
                return runCatching { WebResourceResponse(type, if (type.startsWith("text/") || type.endsWith("json")) "utf-8" else null, 200, "OK", mapOf("Cache-Control" to "no-store"), file.inputStream()) }.getOrNull()
            }
            override fun onReceivedError(v: WebView, r: WebResourceRequest, e: WebResourceError) { if (r.isForMainFrame) fail(out(), away = true) }
            override fun onReceivedHttpError(v: WebView, r: WebResourceRequest, a: WebResourceResponse) {
                if (r.isForMainFrame) fail(if (a.statusCode == 404) t("This server is too old for the maps of this app.") else t("The server answered {0}.", a.statusCode))
            }
            override fun onRenderProcessGone(v: WebView, d: RenderProcessGoneDetail): Boolean { (v.parent as? ViewGroup)?.removeView(v); fail(t("The phone ended the map to free memory.")); return true }
        }
        loadUrl(page)
    }

    private fun out() = if (app.areas.ofMap(item.id) != null) t("No connection. An area of this map is on this phone: it opens without one.") else t("No connection. This map was not kept on this phone: it opens when you are connected.")

    private fun fail(words: String, signIn: Boolean = false, away: Boolean = false) {
        if (ended) return
        state = State.Failed(words, signIn, away)
        asked.values.forEach { it.completeExceptionally(Offline(words)) }; asked.clear()
        ready.completeExceptionally(Offline(words))
    }

    /** Waits until the map is drawn: a draft is opened before that. */
    suspend fun drawn() { ready.await() }

    fun again(context: Context) { view.destroy(); layers = emptyList(); found = emptyList(); state = State.Loading; if (ready.isCompleted) ready = CompletableDeferred(); view = make(context) }

    fun end() { ended = true; asked.values.forEach { it.cancel() }; asked.clear(); ready.cancel(); (view.parent as? ViewGroup)?.removeView(view); view.destroy() }

    /** Asks the page for something and waits for its answer. */
    suspend fun call(name: String, body: JSONObject = JSONObject()): JSONObject {
        val id = next.incrementAndGet(); val answer = CompletableDeferred<JSONObject>()
        asked[id] = answer
        main.post { if (!ended) view.evaluateJavascript("window.GraticulaFieldMap && GraticulaFieldMap.call($id, ${JSONObject.quote(name)}, $body)", null) }
        val o = try { withTimeout(60_000) { answer.await() } } catch (e: TimeoutCancellationException) { throw Offline(t("The server could not be reached.")) } finally { asked.remove(id) }
        o.optJSONObject("error")?.let { e -> if (e.optBoolean("offline")) throw Offline(t("The server could not be reached.")) else throw Refused(t(e.optString("message")), e.optInt("status")) }
        return o
    }

    private suspend fun start() {
        try {
            val o = call("open", JSONObject().put("id", item.id).put("rtl", view.resources.configuration.layoutDirection == android.view.View.LAYOUT_DIRECTION_RTL)
                .put("area", area?.let { a -> JSONObject().put("extent", JSONArray(a.extent)).put("zoom", a.zoom).put("ground", a.raw.opt("ground")).put("layers", JSONArray(a.layers.map { it.id })) } ?: JSONObject.NULL))
            layers = o.optJSONArray("layers").each { l ->
                // What another server holds is looked at and not written: the person's sign-in is this organisation's.
                val own = l.optString("url").let { it.startsWith("/") || app.api.own(it) }
                LayerInfo(l.getString("id"), l.optString("title"), l.optBoolean("visible"), l.optString("url"), l.optString("problem"), l.optString("kind"), l.optString("geometryType"),
                own && l.optBoolean("create"), own && l.optBoolean("update"), own && l.optBoolean("delete"), l.optJSONArray("templates").each { Template(it.getString("key"), it.optString("name")) }, l.optString("oidField", "objectid")) }
            state = State.Ready
            ready.complete(Unit)
        } catch (e: Offline) { fail(out(), away = true) }
        catch (e: Refused) { if (e.code == 498 || e.code == 401 || e.code == 499 || !app.account.signedIn) fail(t("Your sign-in has ended. Sign in again."), true) else fail(e.message ?: "") }
    }

    fun show(id: String, on: Boolean) { layers = layers.map { if (it.id == id) it.copy(visible = on) else it } }

    private inner class Bridge {
        /** The person's token, renewed when it is about to end. On the page's own thread, which waits for it. */
        @JavascriptInterface fun token(): String = if (area != null && !app.connected()) "" else runBlocking { runCatching { app.api.token() }.getOrNull() ?: "" }
        @JavascriptInterface fun answer(id: Int, json: String) { asked[id]?.complete(JSONObject(json)) }
        @JavascriptInterface fun tell(name: String, json: String) { val o = JSONObject(json); main.post { if (!ended) told(name, o) } }
    }

    private fun told(name: String, o: JSONObject) {
        when (name) {
            "framed" -> framed = o.getJSONArray("extent")
            "ready" -> { takes = o.optJSONArray("can").let { a -> a != null && (0 until a.length()).any { a.getString(it) == "areas" } }; app.scope.launchMain { start() } }
            "tapped" -> if (tapped(o.getDouble("lon"), o.getDouble("lat"))) return else if (o.has("record")) record = o.getLong("record") else found = o.optJSONArray("found").each { f ->
                Found(f.getString("layer"), f.optString("layerTitle"), f.getLong("oid"), f.optString("title"), f.optJSONArray("parts").each { p -> Part(p.optStringOrNull("title"), p.optStringOrNull("text"), p.optJSONArray("rows").each { Row(it.optString("label"), it.optString("value"), it.optStringOrNull("link")) }) },
                    f.optInt("left"), f.optBoolean("attachments"), f.getDouble("lon"), f.getDouble("lat"))
            }
            "partly" -> { away = o.optBoolean("offline"); partly = o.getJSONArray("cut").let { a -> (0 until a.length()).map { a.getString(it) } }; failed = o.getJSONArray("failed").let { a -> (0 until a.length()).map { a.getString(it) } } }
            "dragged" -> dragged()
            "outside" -> outside = o.optBoolean("on")
            "broke" -> android.util.Log.w("GraticulaField", o.optString("message"))
        }
    }
}

private fun CoroutineScope.launchMain(block: suspend () -> Unit) { launch(Dispatchers.Main) { block() } }
