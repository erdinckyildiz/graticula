package com.graticula.forms

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.lifecycleScope
import androidx.core.view.WindowCompat
import kotlinx.coroutines.launch
import com.graticula.mobile.*

/** The screens, as a stack held here: the app is small enough that a navigation library would be the larger part. */
sealed class Screen {
    object Welcome : Screen()
    object Forms : Screen()
    data class Home(val item: FormItem) : Screen()
    data class Fill(val item: FormItem, val form: FormDoc, val draft: String? = null) : Screen()
    data class Done(val item: FormItem, val queued: Boolean, val message: String?) : Screen()
}

class MainActivity : ComponentActivity() {
    private val app get() = application as FormsApp
    val account get() = app.account
    val api get() = app.api
    val news get() = app.news
    lateinit var store: Store

    var stack by mutableStateOf(listOf<Screen>())
    var signInError by mutableStateOf<String?>(null)
    var signingIn by mutableStateOf(false)
    /** Bumped whenever the account changes, because the account lives in SharedPreferences, which Compose cannot see. */
    var accountTick by mutableIntStateOf(0)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        store = Store(this)
        stack = listOf(if (account.portal != null && (account.signedIn || account.anonymous)) Screen.Forms else Screen.Welcome)
        handle(intent)
        setContent {
            GraticulaTheme {
                BackHandler(enabled = stack.size > 1) { pop() }
                // The status bar's icons are dark on the white screens and light over the blue bar.
                val white = stack.last().let { it is Screen.Welcome || it is Screen.Done }
                SideEffect { WindowCompat.getInsetsController(window, window.decorView).isAppearanceLightStatusBars = white }
                when (val s = stack.last()) {
                    is Screen.Welcome -> WelcomeScreen(
                        account, api, "Forms", t("Fill in your organization's forms, online or with no signal."), signingIn, signInError,
                        clearError = { signInError = null }, launch = ::launch, openBrowser = ::openBrowser,
                        without = t("Without signing in you see only forms shared with everyone."),
                        withoutSigningIn = { account.anonymous = true; reset(Screen.Forms) },
                    )
                    is Screen.Forms -> FormsScreen(this)
                    is Screen.Home -> HomeScreen(this, s.item)
                    is Screen.Fill -> key(s) { FillScreen(filling(s.item), s.form, s.draft) }
                    is Screen.Done -> DoneScreen(this, s)
                }
            }
        }
    }

    override fun onResume() { super.onResume(); news.start() }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    /** The browser returning from the organisation's sign-in page. */
    private fun handle(intent: Intent?) {
        val uri = intent?.data ?: return
        if (uri.scheme != "graticula-forms") return
        signingIn = true
        signInError = null
        launch {
            try {
                api.finishSignIn(uri)
                accountTick++
                news.start()
                stack = listOf(Screen.Forms)
            } catch (e: Exception) {
                signInError = e.message
                stack = listOf(Screen.Welcome)
            } finally {
                signingIn = false
            }
        }
    }

    private fun filling(item: FormItem) = Filling(
        account, store, ::launch, send = { kept -> api.send(kept.json) { store.save(kept) } }, leave = ::pop,
        finished = { queued, message -> replace(Screen.Done(item, queued, message)) },
    )

    fun push(s: Screen) { stack = stack + s }
    fun pop() { if (stack.size > 1) stack = stack.dropLast(1) }
    fun replace(s: Screen) { stack = stack.dropLast(1) + s }
    fun reset(s: Screen) { stack = listOf(s) }

    fun openBrowser(uri: Uri) = startActivity(Intent(Intent.ACTION_VIEW, uri))

    fun launch(block: suspend () -> Unit) { lifecycleScope.launch { block() } }
}
