package com.graticula.forms

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.location.Location
import android.location.LocationManager
import android.net.Uri
import android.provider.OpenableColumns
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.material3.LocalTextStyle
import androidx.compose.material3.Text
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.core.location.LocationManagerCompat
import kotlinx.coroutines.delay
import java.io.File
import java.util.UUID
import com.graticula.mobile.*

fun Context.allowed(permission: String) = ContextCompat.checkSelfPermission(this, permission) == PackageManager.PERMISSION_GRANTED

/** A row of buttons that wraps: a German or Hindi word is often twice the English one, and none may be cut off. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun Buttons(content: @Composable () -> Unit) = FlowRow(
    Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp), itemVerticalAlignment = Alignment.CenterVertically,
) { content() }

/** What a control says after something happened: shown under it, and spoken without moving TalkBack's place. */
@Composable
fun Said(words: String, bad: Boolean = false) {
    if (words.isNotEmpty()) Text(
        words, color = if (bad) Bad else Muted, fontSize = 14.sp,
        modifier = Modifier.padding(top = 6.dp).semantics { liveRegion = LiveRegionMode.Polite },
    )
}

/** A modifier for what just opened below the finger: the screen moves until all of it can be seen. */
@Composable
fun Modifier.revealed(): Modifier {
    val requester = remember { BringIntoViewRequester() }
    // A moment later, once it has been laid out at its full size.
    LaunchedEffect(Unit) { delay(150); requester.bringIntoView() }
    return bringIntoViewRequester(requester)
}

/** Asks for one permission when it is first needed and runs the action, or says it was refused. */
@Composable
fun rememberGate(permission: String, refused: () -> Unit): (() -> Unit) -> Unit {
    val context = LocalContext.current
    var waiting by remember { mutableStateOf<(() -> Unit)?>(null) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { ok ->
        val go = waiting; waiting = null
        if (ok) go?.invoke() else refused()
    }
    return { action -> if (context.allowed(permission)) action() else { waiting = action; ask.launch(permission) } }
}

class Locator(val busy: Boolean, val start: () -> Unit)

/** The device's position, once, asking for the permission when it is first used. */
@Composable
fun rememberLocator(failed: (String) -> Unit, found: (Location) -> Unit): Locator {
    val context = LocalContext.current
    var busy by remember { mutableStateOf(false) }
    // The fix may come half a minute later: it goes to the control as it is then, not as it was when the button was pressed.
    val onFound by rememberUpdatedState(found)
    val onFailed by rememberUpdatedState(failed)

    fun locate() {
        val lm = context.getSystemService(Context.LOCATION_SERVICE) as LocationManager
        val provider = listOf(LocationManager.GPS_PROVIDER, LocationManager.NETWORK_PROVIDER, LocationManager.FUSED_PROVIDER)
            .firstOrNull { runCatching { lm.isProviderEnabled(it) }.getOrDefault(false) }
        if (provider == null) { onFailed(t("Location is off on this device.")); return }
        busy = true
        try {
            LocationManagerCompat.getCurrentLocation(lm, provider, null as android.os.CancellationSignal?, ContextCompat.getMainExecutor(context)) { loc: Location? ->
                busy = false
                if (loc == null) onFailed(t("The device did not find its position. Try again in the open.")) else onFound(loc)
            }
        } catch (e: SecurityException) { busy = false; onFailed(t("Location permission was not given.")) }
    }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { granted ->
        if (granted.values.any { it }) locate() else onFailed(t("Location permission was not given."))
    }
    return Locator(busy) {
        if (context.allowed(Manifest.permission.ACCESS_FINE_LOCATION) || context.allowed(Manifest.permission.ACCESS_COARSE_LOCATION)) locate()
        else ask.launch(arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION))
    }
}

/** Where the device last was, if it already may be read: it only opens the map there, so it is never a reason to ask. */
fun lastPlace(context: Context): Location? {
    if (!context.allowed(Manifest.permission.ACCESS_FINE_LOCATION) && !context.allowed(Manifest.permission.ACCESS_COARSE_LOCATION)) return null
    val lm = context.getSystemService(Context.LOCATION_SERVICE) as LocationManager
    return try {
        lm.getProviders(true).mapNotNull { lm.getLastKnownLocation(it) }.maxByOrNull { it.time }
    } catch (e: SecurityException) { null }
}

/** A file the person chose, copied into the app's storage: the copy, its own name and its type. */
data class Chosen(val file: File, val name: String, val type: String)

fun copyIn(context: Context, uri: Uri, media: File): Chosen? {
    val resolver = context.contentResolver
    var name = uri.lastPathSegment ?: "file"
    runCatching {
        resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { cur ->
            if (cur.moveToFirst()) cur.getString(0)?.let { name = it }
        }
    }
    val safe = name.replace(Regex("[^A-Za-z0-9._-]"), "_").takeLast(80)
    val f = File(media, UUID.randomUUID().toString().take(8) + "-" + safe)
    return try {
        val input = resolver.openInputStream(uri) ?: return null
        input.use { from -> f.outputStream().use { from.copyTo(it) } }
        Chosen(f, safe, resolver.getType(uri) ?: "application/octet-stream")
    } catch (e: Exception) { f.delete(); null }
}

/**
 * A number or a code in a box: read left to right in every language, so that a minus stays before its number in Arabic,
 * and standing on the side the language starts from, as the box's label does.
 */
@Composable
fun ltrStyle(): TextStyle = LocalTextStyle.current.copy(
    textDirection = TextDirection.Ltr,
    textAlign = if (LocalLayoutDirection.current == LayoutDirection.Rtl) TextAlign.Right else TextAlign.Left,
)
