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
import com.graticula.mobile.OutlinedButton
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
import com.graticula.mobile.*
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

// ------------------------------------------------------------------------------------------------- forms

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FormsScreen(app: MainActivity) {
    var items by remember { mutableStateOf<List<FormItem>?>(null) }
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
                    if (app.account.signedIn) NewsButton(app.news, app::openBrowser)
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
                if (app.account.signedIn) AccountCard(app.account)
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
                    app.news.end(); app.account.signOut(); app.store.keepList(emptyList())
                    app.reset(Screen.Welcome)
                }) { Text(if (app.account.signedIn) t("Sign out") else t("Change")) }
            },
            dismissButton = { TextButton(onClick = { confirmOut = false }) { Text(t("Cancel")) } },
        )
    }
}

@Composable
fun FormCard(app: MainActivity, item: FormItem) {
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
                Text(whole(item.title), fontWeight = FontWeight.SemiBold, color = Ink, fontSize = 16.sp)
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
fun HomeScreen(app: MainActivity, item: FormItem) {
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
                title = { Text(whole(item.title), fontWeight = FontWeight.SemiBold, maxLines = 1) },
                navigationIcon = { IconButton(onClick = { app.pop() }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, t("Back")) } },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Accent, titleContentColor = Color.White, navigationIconContentColor = Color.White),
            )
        },
    ) { pad ->
        Column(Modifier.fillMaxSize().padding(pad).padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Card(colors = CardDefaults.cardColors(containerColor = Color.White), shape = RoundedCornerShape(12.dp)) {
                Column(Modifier.padding(18.dp)) {
                    Text(whole(item.title), fontSize = 22.sp, lineHeight = 30.sp, fontWeight = FontWeight.SemiBold, color = Ink)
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
            ) { Text(t("Done"), fontSize = 16.sp) }
        }
    }
}

private fun collectAgain(app: MainActivity, item: FormItem) {
    val json = app.store.form(item.id) ?: return
    app.replace(Screen.Fill(item, FormDoc.parse(json)))
}
