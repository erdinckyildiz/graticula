package com.graticula.field

import android.Manifest
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.Logout
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.outlined.LocationOff
import androidx.compose.material.icons.outlined.LocationOn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.core.location.LocationManagerCompat
import androidx.core.view.WindowCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.lifecycleScope
import com.graticula.mobile.*
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {
    val app get() = application as FieldApp
    private var signedIn by mutableStateOf(false)
    private var signingIn by mutableStateOf(false)
    private var signInError by mutableStateOf<String?>(null)
    /** Counts the times the screen came to the front: what the phone allows may have been changed in its settings meanwhile. */
    var front by mutableIntStateOf(0)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        signedIn = (app.account.signedIn || app.state.value.on) && app.account.portal != null
        handle(intent)
        setContent {
            GraticulaTheme {
                SideEffect { WindowCompat.getInsetsController(window, window.decorView).isAppearanceLightStatusBars = !signedIn }
                if (signedIn) ShareScreen(this, leave = { launch { app.signOut(); signedIn = false } }, signInAgain = { launch { openBrowser(app.api.authorizeUrl()) } })
                else WelcomeScreen(
                    app.account, app.api, "Field", t("Share where you are with your team while you work, and stop whenever you like."), signingIn, signInError,
                    clearError = { signInError = null }, launch = ::launch, openBrowser = ::openBrowser,
                )
            }
        }
    }

    override fun onResume() { super.onResume(); front++ }

    override fun onNewIntent(intent: Intent) { super.onNewIntent(intent); handle(intent) }

    /** The browser returning from the organisation's sign-in page. */
    private fun handle(intent: Intent?) {
        val uri = intent?.data ?: return
        if (uri.scheme != "graticula-field") return
        // Once: the same intent comes back when the screen is made again.
        intent.data = null
        signingIn = true
        signInError = null
        launch {
            try { app.api.finishSignIn(uri); signedIn = true; front++; app.send() } catch (e: Exception) { signInError = e.message } finally { signingIn = false }
        }
    }

    fun openBrowser(uri: Uri) = startActivity(Intent(Intent.ACTION_VIEW, uri))
    fun launch(block: suspend () -> Unit) { lifecycleScope.launch { block() } }
}

private fun android.content.Context.may(p: String) = ContextCompat.checkSelfPermission(this, p) == android.content.pm.PackageManager.PERMISSION_GRANTED

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ShareScreen(at: MainActivity, leave: () -> Unit, signInAgain: () -> Unit) {
    val app = at.app
    val s by app.state.collectAsStateWithLifecycle()
    var menu by remember { mutableStateOf(false) }
    var leaving by remember { mutableStateOf(false) }
    var refused by remember { mutableStateOf(false) }
    var problem by remember { mutableStateOf<String?>(null) }
    val front = at.front
    val located = remember(front, s.on) { LocationManagerCompat.isLocationEnabled(at.getSystemService(android.location.LocationManager::class.java)) }
    val coarse = remember(front, s.on) { !at.may(Manifest.permission.ACCESS_FINE_LOCATION) && at.may(Manifest.permission.ACCESS_COARSE_LOCATION) }

    LaunchedEffect(front) {
        try {
            if (app.account.fullName == null) runCatching { app.api.loadSelf() }
            app.refresh(); problem = null
        } catch (e: Offline) { problem = if (s.about == null) t("No connection. Connect once to learn whether you may share your location.") else null }
        catch (e: Refused) { if (e.code == 498 || e.code == 401 || !app.account.signedIn) problem = t("Your sign-in has ended. Sign in again.") else problem = t(e.message ?: "") }
    }

    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        if (at.may(Manifest.permission.ACCESS_COARSE_LOCATION) || at.may(Manifest.permission.ACCESS_FINE_LOCATION)) { refused = false; ShareService.start(at) } else refused = true
    }
    fun start() {
        val wanted = listOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION) + if (Build.VERSION.SDK_INT >= 33) listOf(Manifest.permission.POST_NOTIFICATIONS) else emptyList()
        if (wanted.all { at.may(it) }) ShareService.start(at) else ask.launch(wanted.toTypedArray())
    }

    Scaffold(
        containerColor = Page,
        topBar = {
            TopAppBar(
                title = {
                    Column {
                        Text("Graticula Field", fontWeight = FontWeight.SemiBold)
                        Text(app.account.orgName ?: app.account.portal ?: "", fontSize = 13.sp, color = Color.White.copy(alpha = 0.85f))
                    }
                },
                actions = {
                    Box {
                        IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, t("More")) }
                        DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                            DropdownMenuItem(text = { Text(t("Sign out")) }, leadingIcon = { Icon(Icons.AutoMirrored.Outlined.Logout, null) }, onClick = { menu = false; leaving = true })
                        }
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, actionIconContentColor = Color.White),
            )
        },
    ) { pad ->
        Column(Modifier.fillMaxSize().padding(pad).verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            AccountCard(app.account)
            val about = s.about
            Box1 {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(if (s.on) Icons.Outlined.LocationOn else Icons.Outlined.LocationOff, null, tint = if (s.on) Good else Muted, modifier = Modifier.size(30.dp))
                    Spacer(Modifier.width(12.dp))
                    Column(Modifier.weight(1f).semantics(mergeDescendants = true) { liveRegion = LiveRegionMode.Polite }) {
                        Text(if (s.on) t("You are sharing your location") else t("You are not sharing your location"), fontWeight = FontWeight.SemiBold, fontSize = 18.sp, color = Ink, modifier = Modifier.semantics { heading() })
                        if (s.on) Text(t("Since {0}", hour(s.since)), color = Muted)
                    }
                }
                if (s.on) {
                    val last = s.last
                    Text(
                        if (last == null) t("Looking for your position…")
                        else if (last.accuracy == null) t("Last position at {0}", hour(last.at)) else t("Last position at {0}, accurate to {1} m", hour(last.at), Math.round(last.accuracy)),
                        color = Ink,
                    )
                    if (s.sentAt > s.since) Text(t("Last sent at {0}", hour(s.sentAt)), color = Muted)
                }
                if (s.waiting > 0 && (!s.on || s.trouble != null)) Text(if (s.waiting == 1) t("1 position waits to be sent") else t("{0} positions wait to be sent", s.waiting), color = Muted)
                s.trouble?.let { Note(it, if (s.offline) Muted else Bad) }
                if (s.signInEnded) OutlinedButton(onClick = signInAgain) { Text(t("Sign in")) }
                if (s.on) Button(
                    onClick = { ShareService.stop(at) }, modifier = Modifier.fillMaxWidth().heightIn(min = 54.dp), shape = RoundedCornerShape(10.dp),
                    colors = ButtonDefaults.buttonColors(containerColor = Bad),
                ) { Text(t("Stop sharing"), fontSize = 16.sp) }
                else if (about?.mayShare == true) Button(
                    onClick = ::start, modifier = Modifier.fillMaxWidth().heightIn(min = 54.dp), shape = RoundedCornerShape(10.dp),
                ) { Text(t("Start sharing"), fontSize = 16.sp) }
                else if (about != null) Text(
                    if (!about.enabled) t("Location sharing is turned off in this organization.") else t("No view shows your location, so there is nobody to share it with. An administrator of your organization can add you to one."),
                    color = Ink,
                )
                problem?.let { Note(it) }
                if (!located && (s.on || about?.mayShare == true)) {
                    Note(t("Location is off on this phone."))
                    OutlinedButton(onClick = { at.startActivity(Intent(Settings.ACTION_LOCATION_SOURCE_SETTINGS)) }) { Text(t("Open the phone's location settings")) }
                }
                if (refused) {
                    Note(t("Without the location permission nothing can be shared."))
                    OutlinedButton(onClick = { at.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", at.packageName, null))) }) { Text(t("Open the app's settings")) }
                } else if (coarse) Note(t("This phone gives the app an approximate location only."))
                if (s.clockWrong) Note(t("This phone's clock is ahead, so positions were left out. Set its time to automatic."))
            }
            if (!s.on && s.interrupted > 0) Box1 {
                Text(t("Sharing ended by itself at {0}", hour(s.interrupted)), fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.semantics { heading() })
                Text(t("The phone ended the app or was turned off. Some phones end apps to save battery; the battery settings can except this app."), color = Muted)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { at.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) }) { Text(t("Battery settings")) }
                    TextButton(onClick = { app.seen() }) { Text(t("Close")) }
                }
            }
            if (about != null && about.mayShare) Box1 {
                Text(t("Who sees you while you share"), fontWeight = FontWeight.SemiBold, color = Ink, modifier = Modifier.semantics { heading() })
                Text(if (about.seenBy.isEmpty()) t("No one else yet.") else about.seenBy.joinToString("\n"), color = Ink)
                Text(if (about.days == 1) t("They see where you are and where you were. Positions are deleted after 1 day.") else t("They see where you are and where you were. Positions are deleted after {0} days.", about.days), color = Muted, fontSize = 14.sp)
            }
            if (about != null && about.enabled && (about.sees || about.mayShare)) OutlinedButton(onClick = { at.openBrowser(app.api.page()) }, modifier = Modifier.fillMaxWidth().heightIn(min = 50.dp), shape = RoundedCornerShape(10.dp)) {
                Text(if (about.sees) t("See your team on the map") else t("See your own positions on the map"))
            }
            Spacer(Modifier.height(8.dp))
        }
    }

    if (leaving) AlertDialog(
        onDismissRequest = { leaving = false },
        title = { Text(t("Sign out?")) },
        text = { Text(listOfNotNull(if (s.on) t("Sharing stops.") else null, if (s.waiting > 0) t("Positions that could not be sent are deleted from this phone.") else null).ifEmpty { listOf(t("You can sign in again at any time.")) }.joinToString(" ")) },
        confirmButton = { TextButton(onClick = { leaving = false; if (s.on) ShareService.stop(at); leave() }) { Text(t("Sign out")) } },
        dismissButton = { TextButton(onClick = { leaving = false }) { Text(t("Cancel")) } },
    )
}

@Composable
private fun Box1(content: @Composable () -> Unit) = Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
    Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) { content() }
}

@Composable
private fun Note(words: String, color: Color = Bad) = Text(words, color = color, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
