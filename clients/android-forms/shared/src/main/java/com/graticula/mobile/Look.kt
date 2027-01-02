package com.graticula.mobile

import android.net.Uri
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
            surfaceVariant = Page, onSurfaceVariant = Muted, outline = Outline, outlineVariant = Line, inversePrimary = Color(0xFF9CC3FF),
            // Sheets, dialogs and menus are white, as the cards are.
            surfaceContainerLow = Color.White, surfaceContainer = Color.White, surfaceContainerHigh = Color.White, error = Bad,
        ),
        content = content,
    )
}

/** A button that is not the main one: its edge is seen in sunlight and its words are not the grey of an explanation (ux review 92, #6). */
@Composable
fun OutlinedButton(
    onClick: () -> Unit, modifier: Modifier = Modifier, enabled: Boolean = true, shape: androidx.compose.ui.graphics.Shape = androidx.compose.material3.ButtonDefaults.outlinedShape,
    border: androidx.compose.foundation.BorderStroke? = androidx.compose.foundation.BorderStroke(1.dp, if (enabled) Outline else Line),
    contentPadding: androidx.compose.foundation.layout.PaddingValues = androidx.compose.material3.ButtonDefaults.ContentPadding,
    content: @Composable androidx.compose.foundation.layout.RowScope.() -> Unit,
) = androidx.compose.material3.OutlinedButton(onClick, modifier, enabled, shape, androidx.compose.material3.ButtonDefaults.outlinedButtonColors(contentColor = Ink), border = border, contentPadding = contentPadding, content = content)

/** Words somebody wrote, kept whole: in a screen that runs the other way their question mark or number sign would otherwise change sides. */
fun whole(words: String): String = words.split('\n').joinToString("\n") { if (it.isBlank() || it.startsWith('\u2068')) it else "\u2068$it\u2069" }

/** The first letter as a capital, past the marks that keep words whole. */
fun capital(words: String): String { val i = words.indexOfFirst { it.isLetter() }; return if (i < 0) words else words.substring(0, i) + words.substring(i, i + 1).uppercase(java.util.Locale.getDefault()) + words.substring(i + 1) }

/** How many, on the corner of an icon: it grows with the letters only as far as the icon leaves room. */
@Composable
fun Count(n: Int) { val k = minOf(1f, 1.3f / androidx.compose.ui.platform.LocalDensity.current.fontScale); Text(if (n > 99) "99+" else "$n", fontSize = (11f * k).sp, lineHeight = (14f * k).sp) }

/** Short facts on one line, each kept whole: beside a name in the other writing direction a date would otherwise fall apart. */
fun joined(vararg parts: String?): String = parts.filterNotNull().joinToString(" · ") { "\u2068$it\u2069" }

/** What a button says, with a turning circle beside it while it works: a screen reader still has words to read. */
@Composable
fun Label(words: String, busy: Boolean) {
    if (busy) { CircularProgressIndicator(Modifier.size(18.dp), color = Color.White, strokeWidth = 2.dp); Spacer(Modifier.width(10.dp)) }
    Text(words, fontSize = 16.sp)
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

/**
 * The first screen of each app: the organisation's address and the sign-in, which is the browser's.
 *
 * [withoutSigningIn] goes on with nobody signed in, for an app that has something to show then, and [without] says what.
 */
@Composable
fun WelcomeScreen(
    account: Account, portal: Portal, name: String, lede: String, signingIn: Boolean, signInError: String?,
    clearError: () -> Unit, launch: (suspend () -> Unit) -> Unit, openBrowser: (Uri) -> Unit,
    without: String? = null, withoutSigningIn: () -> Unit = {},
) {
    var url by remember { mutableStateOf(account.portal?.removePrefix("https://") ?: "") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    val shownError = error ?: signInError

    fun go(signIn: Boolean) {
        if (url.isBlank()) { error = t("Enter your organization's address."); return }
        busy = true; error = null; clearError()
        account.portal = Portal.normalize(url)
        launch {
            try {
                portal.loadOrg()
                if (signIn) openBrowser(portal.authorizeUrl())
                else withoutSigningIn()
            } catch (e: Offline) {
                error = t("Could not reach {0}. Check the address and your connection.", account.portal)
            } catch (e: Exception) {
                error = t("{0} does not answer as a Graticula organization. ({1})", account.portal, e.message)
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
            Text(name, color = Ink, fontSize = 40.sp, fontWeight = FontWeight.SemiBold)
            Spacer(Modifier.height(8.dp))
            Text(lede, color = Muted, fontSize = 16.sp)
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
                onClick = { go(true) }, enabled = !busy && !signingIn,
                modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp),
            ) {
                Label(t("Sign in"), busy || signingIn)
            }
            if (without != null) {
                Spacer(Modifier.height(10.dp))
                OutlinedButton(
                    onClick = { go(false) }, enabled = !busy && !signingIn,
                    modifier = Modifier.fillMaxWidth().height(52.dp), shape = RoundedCornerShape(10.dp),
                ) { Text(t("Continue without signing in"), fontSize = 16.sp) }
                Spacer(Modifier.height(14.dp))
                Text(
                    without,
                    color = Muted, fontSize = 13.sp, modifier = Modifier.fillMaxWidth(),
                )
            }
        }
    }
}

@Composable
fun AccountCard(a: Account) {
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
