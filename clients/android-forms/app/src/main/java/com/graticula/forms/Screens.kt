package com.graticula.forms

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.DropdownMenu
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.outlined.Assignment
import androidx.compose.material.icons.automirrored.outlined.Logout
import androidx.compose.material.icons.automirrored.outlined.Send
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.outlined.CloudOff
import androidx.compose.material.icons.outlined.EditNote
import androidx.compose.material.icons.outlined.Inbox
import androidx.compose.material.icons.outlined.Public
import androidx.compose.material.icons.outlined.TaskAlt
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

/** Studio's colours (console.css `--accent`, `--ink`), so the app and the website read as one product. */
val Accent = Color(0xFF1565D8)
val AccentSoft = Color(0xFFE8F0FE)
val Ink = Color(0xFF101826)
val Muted = Color(0xFF5B6475)
val Line = Color(0xFFE1E5EC)
/** Control boundaries: 3.9:1 on white, WCAG 1.4.11 (ux review 54, #5). */
val Outline = Color(0xFF7A8494)
val Page = Color(0xFFF5F7FA)
val Good = Color(0xFF1E7B45)
val Bad = Color(0xFFB3261E)

@Composable
fun GraticulaTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = lightColorScheme(
            primary = Accent, onPrimary = Color.White, primaryContainer = AccentSoft, onPrimaryContainer = Ink,
            secondaryContainer = AccentSoft, onSecondaryContainer = Ink,
            background = Page, surface = Color.White, onSurface = Ink, onBackground = Ink,
            surfaceVariant = Page, onSurfaceVariant = Muted, outline = Outline, outlineVariant = Line,
            error = Bad,
        ),
        content = content,
    )
}

/** The mark: a graticule — two meridians and two parallels in a circle — drawn in the brand colour. */
@Composable
fun Mark(size: Int = 56) {
    androidx.compose.foundation.Canvas(Modifier.size(size.dp)) {
        val r = this.size.minDimension / 2
        val c = center
        val stroke = androidx.compose.ui.graphics.drawscope.Stroke(width = r * 0.11f)
        drawCircle(Accent, r * 0.94f, c, style = stroke)
        drawOval(Accent, topLeft = androidx.compose.ui.geometry.Offset(c.x - r * 0.42f, c.y - r * 0.94f),
            size = androidx.compose.ui.geometry.Size(r * 0.84f, r * 1.88f), style = stroke)
        drawLine(Accent, androidx.compose.ui.geometry.Offset(c.x - r * 0.84f, c.y - r * 0.42f),
            androidx.compose.ui.geometry.Offset(c.x + r * 0.84f, c.y - r * 0.42f), strokeWidth = r * 0.11f)
        drawLine(Accent, androidx.compose.ui.geometry.Offset(c.x - r * 0.84f, c.y + r * 0.42f),
            androidx.compose.ui.geometry.Offset(c.x + r * 0.84f, c.y + r * 0.42f), strokeWidth = r * 0.11f)
    }
}

// ------------------------------------------------------------------------------------------------- welcome

@Composable
fun WelcomeScreen(app: MainActivity) {
    var url by remember { mutableStateOf(app.account.portal?.removePrefix("https://") ?: "") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    val shownError = error ?: app.signInError

    fun go(signIn: Boolean) {
        if (url.isBlank()) { error = t("Enter your organization's address."); return }
        busy = true; error = null; app.signInError = null
        app.account.portal = Api.normalize(url)
        app.launch {
            try {
                app.api.loadOrg()
                if (signIn) app.openBrowser(app.api.authorizeUrl())
                else { app.account.anonymous = true; app.reset(Screen.Forms) }
            } catch (e: Offline) {
                error = t("Could not reach {0}. Check the address and your connection.", app.account.portal)
            } catch (e: Exception) {
                error = t("{0} does not answer as a Graticula organization. ({1})", app.account.portal, e.message)
            } finally { busy = false }
        }
    }

    Surface(Modifier.fillMaxSize(), color = Color.White) {
        Column(
            Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().imePadding().padding(28.dp),
            verticalArrangement = Arrangement.Center,
        ) {
            Mark(64)
            Spacer(Modifier.height(20.dp))
            Text("Graticula", color = Muted, fontSize = 15.sp, fontWeight = FontWeight.Medium, letterSpacing = 1.5.sp)
            Text("Forms", color = Ink, fontSize = 40.sp, fontWeight = FontWeight.SemiBold)
            Spacer(Modifier.height(8.dp))
            Text(t("Fill in your organization's forms, online or with no signal."), color = Muted, fontSize = 16.sp)
            Spacer(Modifier.height(36.dp))
            OutlinedTextField(
                value = url, onValueChange = { url = it; error = null },
                label = { Text(t("Your organization's address")) },
                supportingText = { Text(t("For example {0}", "gis.example.com")) },
                singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Go),
                keyboardActions = KeyboardActions(onGo = { go(true) }),
                modifier = Modifier.fillMaxWidth(),
            )
            if (shownError != null) {
                Spacer(Modifier.height(10.dp))
                Text(shownError, color = Bad, fontSize = 14.sp)
            }
            Spacer(Modifier.height(20.dp))
            Button(
                onClick = { go(true) }, enabled = !busy && !app.signingIn,
                modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp),
            ) {
                if (busy || app.signingIn) CircularProgressIndicator(Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
                else Text(t("Sign in"), fontSize = 16.sp)
            }
            Spacer(Modifier.height(10.dp))
            OutlinedButton(
                onClick = { go(false) }, enabled = !busy && !app.signingIn,
                modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp),
            ) { Text(t("Continue without signing in"), fontSize = 16.sp) }
            Spacer(Modifier.height(14.dp))
            Text(
                t("Without signing in you see only forms shared with everyone."),
                color = Muted, fontSize = 13.sp, modifier = Modifier.fillMaxWidth(),
            )
        }
    }
}

// ------------------------------------------------------------------------------------------------- forms

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FormsScreen(app: MainActivity) {
    var items by remember { mutableStateOf<List<Api.Item>?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var refresh by remember { mutableIntStateOf(0) }
    var confirmOut by remember { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }

    val tick = app.accountTick
    LaunchedEffect(refresh, tick) {
        error = null
        try {
            if (app.account.signedIn && app.account.fullName == null) runCatching { app.api.loadSelf() }
            items = app.api.forms().also { app.store.keepList(it) }
        } catch (e: Offline) {
            // The forms opened on this device before, from the list as it last was.
            if (items == null) items = app.store.list().ifEmpty { null }
            error = t("No connection. Forms you opened before still open.")
        } catch (e: Exception) {
            error = e.message
            if (e is Refused && e.code == 498) app.reset(Screen.Welcome)
        }
    }

    Scaffold(
        containerColor = Page,
        topBar = {
            TopAppBar(
                title = {
                    Column {
                        Text(t("My forms"), fontWeight = FontWeight.SemiBold)
                        Text(app.account.orgName ?: app.account.portal ?: "", fontSize = 13.sp, color = Color.White.copy(alpha = 0.85f))
                    }
                },
                actions = {
                    IconButton(onClick = { refresh++ }) { Icon(Icons.Filled.Refresh, t("Refresh")) }
                    Box {
                        IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, t("More")) }
                        DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                            DropdownMenuItem(
                                text = { Text(if (app.account.signedIn) t("Sign out") else t("Change organization")) },
                                leadingIcon = { Icon(Icons.AutoMirrored.Outlined.Logout, null) },
                                onClick = { menu = false; confirmOut = true },
                            )
                        }
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, actionIconContentColor = Color.White),
            )
        },
    ) { pad ->
        LazyColumn(Modifier.fillMaxSize().padding(pad), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            item(key = "account-$tick") {
                if (app.account.signedIn) AccountCard(app)
                else Row(
                    Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(AccentSoft).padding(start = 14.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Icon(Icons.Outlined.Public, null, tint = Accent, modifier = Modifier.size(20.dp))
                    Spacer(Modifier.width(10.dp))
                    Text(t("Public forms only."), color = Ink, fontSize = 14.sp, modifier = Modifier.weight(1f))
                    TextButton(
                        onClick = { app.openBrowser(app.api.authorizeUrl()) },
                        modifier = Modifier.heightIn(min = 48.dp),
                    ) { Text(t("Sign in"), fontWeight = FontWeight.SemiBold) }
                }
            }
            if (error != null) item { Text(error!!, color = Bad, modifier = Modifier.padding(4.dp)) }
            val list = items
            if (list == null && error == null) item {
                Box(Modifier.fillMaxWidth().padding(40.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
            }
            if (list != null && list.isEmpty()) item {
                Text(t("No forms are shared with you yet."), color = Muted, modifier = Modifier.padding(8.dp))
            }
            items(list ?: emptyList(), key = { it.id }) { item -> FormCard(app, item) }
        }
    }

    if (confirmOut) {
        AlertDialog(
            onDismissRequest = { confirmOut = false },
            title = { Text(if (app.account.signedIn) t("Sign out?") else t("Change organization?")) },
            text = {
                val waiting = app.store.outbox().size
                Text(if (waiting > 0) t("{0} submission(s) in the Outbox are kept on this device and sent when you are back.", waiting) else t("You can sign in again at any time."))
            },
            confirmButton = {
                TextButton(onClick = {
                    confirmOut = false
                    app.account.signOut(); app.store.keepList(emptyList())
                    app.reset(Screen.Welcome)
                }) { Text(if (app.account.signedIn) t("Sign out") else t("Change")) }
            },
            dismissButton = { TextButton(onClick = { confirmOut = false }) { Text(t("Cancel")) } },
        )
    }
}

@Composable
fun AccountCard(app: MainActivity) {
    val a = app.account
    Card(colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
        Row(Modifier.fillMaxWidth().padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(
                Modifier.size(42.dp).clip(CircleShape).background(if (a.signedIn) Accent else Line),
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    (a.fullName ?: a.username ?: "?").split(" ").mapNotNull { it.firstOrNull()?.uppercase() }.take(2).joinToString(""),
                    color = if (a.signedIn) Color.White else Muted, fontWeight = FontWeight.SemiBold,
                )
            }
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                if (a.signedIn) {
                    Text(a.fullName ?: a.username ?: "", fontWeight = FontWeight.SemiBold, color = Ink)
                    Text(a.username?.let { t("Signed in as {0}", it) } ?: t("Signed in"), color = Muted, fontSize = 13.sp)
                } else {
                    Text(t("Not signed in"), fontWeight = FontWeight.SemiBold, color = Ink)
                    Text(t("Public forms only"), color = Muted, fontSize = 13.sp)
                }
            }
            a.role?.takeIf { a.signedIn }?.let { role ->
                Text(
                    t(role), color = Accent, fontSize = 13.sp, fontWeight = FontWeight.SemiBold,
                    modifier = Modifier.clip(RoundedCornerShape(50)).background(AccentSoft).padding(horizontal = 10.dp, vertical = 4.dp),
                )
            }
        }
    }
}

@Composable
fun FormCard(app: MainActivity, item: Api.Item) {
    val waiting = remember(item.id) { app.store.outbox(item.id).size }
    Card(
        Modifier.fillMaxWidth().clickable { app.push(Screen.Home(item)) },
        colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp),
    ) {
        Row(Modifier.padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(48.dp).clip(RoundedCornerShape(10.dp)).background(AccentSoft), contentAlignment = Alignment.Center) {
                Icon(Icons.AutoMirrored.Outlined.Assignment, null, tint = Accent)
            }
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(item.title, fontWeight = FontWeight.SemiBold, color = Ink, fontSize = 16.sp)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    if (item.access == "public") {
                        Icon(Icons.Outlined.Public, null, tint = Muted, modifier = Modifier.size(14.dp))
                        Spacer(Modifier.width(4.dp))
                        Text(t("Public · "), color = Muted, fontSize = 13.sp)
                    }
                    Text(item.owner, color = Muted, fontSize = 13.sp)
                }
            }
            if (waiting > 0) {
                Text("$waiting", color = Color.White, fontSize = 12.sp, fontWeight = FontWeight.Bold,
                    modifier = Modifier.clip(CircleShape).background(Bad).padding(horizontal = 8.dp, vertical = 2.dp))
            }
        }
    }
}

// ------------------------------------------------------------------------------------------------- one form's home

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(app: MainActivity, item: Api.Item) {
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var gaps by remember { mutableStateOf<List<String>>(emptyList()) }
    var tick by remember { mutableIntStateOf(0) }
    val outbox = remember(tick) { app.store.outbox(item.id) }
    val sent = remember(tick) { app.store.sent(item.id) }
    val drafts = remember(tick) { app.store.drafts(item.id) }

    fun collect(draft: String? = null) {
        busy = true; error = null; gaps = emptyList()
        app.launch {
            try {
                val json = try {
                    app.api.formJson(item.id).also { app.store.keepForm(item.id, it) }
                } catch (e: Offline) {
                    app.store.form(item.id) ?: throw Offline(t("No connection, and this form has not been opened on this device before."))
                }
                val form = FormDoc.parse(json)
                val missing = Supported.gaps(form)
                if (missing.isNotEmpty()) gaps = missing else app.push(Screen.Fill(item, form, draft))
            } catch (e: Exception) {
                error = e.message
            } finally { busy = false }
        }
    }

    fun sendAll() {
        busy = true; error = null
        app.launch {
            for (k in outbox) {
                try { app.api.send(k.json) { app.store.save(k) }; app.store.markSent(k) }
                catch (e: Offline) { error = e.message; break }
                catch (e: Exception) { app.store.markFailed(k, e.message ?: t("Refused.")) }
            }
            busy = false; tick++
        }
    }

    Scaffold(
        containerColor = Page,
        topBar = {
            TopAppBar(
                title = { Text(item.title, fontWeight = FontWeight.SemiBold, maxLines = 1) },
                navigationIcon = { IconButton(onClick = { app.pop() }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, t("Back")) } },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, navigationIconContentColor = Color.White),
            )
        },
    ) { pad ->
        Column(Modifier.fillMaxSize().padding(pad).padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Card(colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
                Column(Modifier.padding(18.dp)) {
                    Text(item.title, fontSize = 22.sp, lineHeight = 30.sp, fontWeight = FontWeight.SemiBold, color = Ink)
                    item.snippet?.let { Spacer(Modifier.height(4.dp)); Text(it, color = Muted) }
                    Spacer(Modifier.height(16.dp))
                    Button(
                        onClick = { collect() }, enabled = !busy,
                        modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp),
                    ) {
                        if (busy) CircularProgressIndicator(Modifier.size(20.dp), color = Color.White, strokeWidth = 2.dp)
                        else Text(t("Collect"), fontSize = 16.sp)
                    }
                }
            }
            error?.let { Text(it, color = Bad) }
            if (gaps.isNotEmpty()) {
                Card(modifier = Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
                    Column(Modifier.padding(16.dp)) {
                        Text(t("This app cannot fill in this form yet"), fontWeight = FontWeight.SemiBold, color = Ink)
                        Spacer(Modifier.height(6.dp))
                        Text(t("It uses:"), color = Muted)
                        gaps.forEach { Text("•  $it", color = Ink) }
                        Spacer(Modifier.height(10.dp))
                        OutlinedButton(onClick = { app.openBrowser(app.api.webForm(item.id)) }) { Text(t("Open the web form")) }
                    }
                }
            }
            Card(colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
                Column {
                    BoxRow(Icons.Outlined.EditNote, t("Drafts"), drafts.size, null) {}
                    drafts.take(5).forEach { k ->
                        Row(
                            Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { collect(k.file.nameWithoutExtension) }
                                .padding(start = 56.dp, end = 16.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(
                                t("Saved {0}", moment(k.json.optLong("saved"))),
                                color = Ink, fontSize = 14.sp, modifier = Modifier.weight(1f),
                            )
                            Text(t("Open"), color = Accent, fontWeight = FontWeight.SemiBold)
                        }
                    }
                    HorizontalDivider(color = Line)
                    BoxRow(Icons.Outlined.Inbox, t("Outbox"), outbox.size, if (outbox.isEmpty()) null else t("Send")) { sendAll() }
                    outbox.firstOrNull { it.message.isNotEmpty() }?.let {
                        Text(it.message, color = Bad, fontSize = 13.sp, modifier = Modifier.padding(start = 56.dp, end = 16.dp, bottom = 10.dp))
                    }
                    HorizontalDivider(color = Line)
                    BoxRow(Icons.Outlined.TaskAlt, t("Sent"), sent.size, null) {}
                    sent.take(5).forEach { k ->
                        Text(
                            moment(k.json.optLong("sentAt")),
                            color = Muted, fontSize = 13.sp, modifier = Modifier.padding(start = 56.dp, bottom = 6.dp),
                        )
                    }
                }
            }
        }
    }
}

/** A moment in the reader's words, with the same digits as the date questions and the counts beside it. */
private fun moment(at: Long): String = latinDigits(
    DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT).withZone(ZoneId.systemDefault()).format(Instant.ofEpochMilli(at)),
)

@Composable
private fun BoxRow(icon: androidx.compose.ui.graphics.vector.ImageVector, label: String, count: Int, action: String?, onAction: () -> Unit) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
        Icon(icon, null, tint = Muted)
        Spacer(Modifier.width(16.dp))
        Text(label, color = Ink, fontSize = 16.sp, modifier = Modifier.weight(1f))
        Text("$count", color = Muted, fontSize = 16.sp)
        if (action != null) {
            Spacer(Modifier.width(8.dp))
            TextButton(onClick = onAction) { Text(action) }
        }
    }
}

// ------------------------------------------------------------------------------------------------- after submit

@Composable
fun DoneScreen(app: MainActivity, s: Screen.Done) {
    Surface(Modifier.fillMaxSize(), color = Color.White) {
        Column(
            Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().padding(28.dp),
            verticalArrangement = Arrangement.Center, horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Icon(
                if (s.queued) Icons.Outlined.CloudOff else Icons.Filled.CheckCircle, null,
                tint = if (s.queued) Muted else Good, modifier = Modifier.size(88.dp),
            )
            Spacer(Modifier.height(20.dp))
            Text(if (s.queued) t("Saved in the Outbox") else t("Sent"), fontSize = 28.sp, lineHeight = 36.sp, textAlign = TextAlign.Center, fontWeight = FontWeight.SemiBold, color = Ink)
            Spacer(Modifier.height(8.dp))
            Text(
                s.message ?: if (s.queued) t("It is sent when you are back online.") else t("Thank you. Your answers reached {0}.", app.account.orgName ?: t("the organization")),
                color = Muted, fontSize = 16.sp, textAlign = TextAlign.Center,
            )
            Spacer(Modifier.height(32.dp))
            Button(
                onClick = { collectAgain(app, s.item) },
                modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp),
            ) { Icon(Icons.AutoMirrored.Outlined.Send, null); Spacer(Modifier.width(8.dp)); Text(t("Fill in another"), fontSize = 16.sp) }
            Spacer(Modifier.height(10.dp))
            OutlinedButton(
                onClick = { app.pop() },
                modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp),
                colors = ButtonDefaults.outlinedButtonColors(),
            ) { Text(t("Done"), fontSize = 16.sp) }
        }
    }
}

private fun collectAgain(app: MainActivity, item: Api.Item) {
    val json = app.store.form(item.id) ?: return
    app.replace(Screen.Fill(item, FormDoc.parse(json)))
}
