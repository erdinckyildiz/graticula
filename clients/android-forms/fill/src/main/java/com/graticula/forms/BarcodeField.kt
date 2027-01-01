package com.graticula.forms

import android.Manifest
import android.content.pm.PackageManager
import android.util.Size
import androidx.camera.compose.CameraXViewfinder
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.SurfaceRequest
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.lifecycle.awaitInstance
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.QrCodeScanner
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.error
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.LocalLifecycleOwner
import java.util.concurrent.Executors
import com.graticula.mobile.*

/** The one scan running in the form: opening a second closes the first, as `fill.js` `stopBarcodeScan` does. */
private var closeOther: (() -> Unit)? = null

/**
 * `barcode`: a box the code can be typed into and a Scan button that reads it with the camera, as `fill.js`
 * `barcodeWidget`. With `minimal` or `hidden-answer` the box is hidden and the code read is shown as text, until the camera
 * fails: then typing is the only way to answer and the box comes back.
 */
@Composable
fun BarcodeField(q: Question, value: String, spoken: String, problem: String?, readOnly: Boolean, set: (String) -> Unit) {
    val context = LocalContext.current
    val hasCamera = remember { context.packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY) }
    var scanning by remember { mutableStateOf(false) }
    var typed by remember { mutableStateOf(!hasCamera) }
    var said by remember { mutableStateOf(if (hasCamera) "" else t("No camera was found. Type the code instead.")) }
    var bad by remember { mutableStateOf(false) }
    val boxHidden = !typed && ("minimal" in q.appearance || "hidden-answer" in q.appearance)

    fun close(words: String, failed: Boolean = false) {
        scanning = false; said = words; bad = failed
        if (failed) typed = true
    }
    val gate = rememberGate(Manifest.permission.CAMERA) { close(t("Camera permission was refused. Type the code instead."), failed = true) }

    Column {
        if (!boxHidden) OutlinedTextField(
            value = value, onValueChange = { set(it) }, readOnly = readOnly, singleLine = true, isError = problem != null, textStyle = ltrStyle(),
            keyboardOptions = KeyboardOptions(KeyboardCapitalization.None, autoCorrectEnabled = false, keyboardType = KeyboardType.Ascii),
            colors = OutlinedTextFieldDefaults.colors(unfocusedBorderColor = Outline),
            modifier = Modifier.fillMaxWidth().semantics { contentDescription = spoken; if (problem != null) error(problem) },
        )
        else if (value.isNotEmpty()) Text(value, color = Ink, fontSize = 16.sp, fontWeight = FontWeight.Medium)
        if (hasCamera && !readOnly && !scanning) {
            Spacer(Modifier.height(8.dp))
            OutlinedButton(
                onClick = {
                    said = ""; bad = false
                    gate { closeOther?.invoke(); scanning = true; said = t("Point the camera at the code.") }
                },
                shape = RoundedCornerShape(10.dp), border = BorderStroke(1.dp, Outline), modifier = Modifier.heightIn(min = 48.dp),
            ) { Icon(Icons.Outlined.QrCodeScanner, null); Spacer(Modifier.width(8.dp)); Text(t("Scan")) }
        }
        if (scanning) Column(Modifier.padding(top = 8.dp).revealed()) {
            Scanner(
                read = { set(it); close(if (boxHidden) t("Code read: {0}", it) else t("Code read.")) },
                failed = { close(t("The camera could not be started. Type the code instead."), failed = true) },
                left = { close(it) },
            )
            TextButton(onClick = { close(t("Scan cancelled.")) }, modifier = Modifier.heightIn(min = 48.dp)) { Text(t("Cancel scan")) }
        }
        Said(said, bad)
    }
}

/** The camera's picture and the reader behind it. It is closed when a code is read, on Cancel, and when the app is left. */
@Composable
private fun Scanner(read: (String) -> Unit, failed: () -> Unit, left: (String) -> Unit) {
    val context = LocalContext.current
    val owner = LocalLifecycleOwner.current
    var surface by remember { mutableStateOf<SurfaceRequest?>(null) }
    val onRead by rememberUpdatedState(read)
    val onFailed by rememberUpdatedState(failed)
    val onLeft by rememberUpdatedState(left)
    val session = remember { ScanSession() }

    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { onLeft(t("Scanning stopped because you left the app.")) }
    LaunchedEffect(Unit) {
        try {
            val provider = ProcessCameraProvider.awaitInstance(context)
            val selector = if (provider.hasCamera(CameraSelector.DEFAULT_BACK_CAMERA)) CameraSelector.DEFAULT_BACK_CAMERA else CameraSelector.DEFAULT_FRONT_CAMERA
            val preview = Preview.Builder().build().apply { setSurfaceProvider { surface = it } }
            // The longest side is held to 1280, `barcode-reader.js` MAX_SIDE: enough for a product code at arm's length.
            val frames = ImageAnalysis.Builder().setResolutionSelector(
                ResolutionSelector.Builder().setResolutionStrategy(
                    ResolutionStrategy(Size(1280, 960), ResolutionStrategy.FALLBACK_RULE_CLOSEST_LOWER_THEN_HIGHER)
                ).build()
            ).setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST).build()
            val main = ContextCompat.getMainExecutor(context)
            frames.setAnalyzer(session.worker) { image ->
                val text = image.use { runCatching { session.read(it) }.getOrNull() }
                if (text != null) main.execute { if (session.open) { session.open = false; onRead(text) } }
            }
            session.release = { provider.unbind(preview, frames) }
            provider.bindToLifecycle(owner, selector, preview, frames)
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) { onFailed() }
    }
    DisposableEffect(Unit) {
        val mine = { onLeft("") }
        closeOther = mine
        onDispose { if (closeOther === mine) closeOther = null; session.close() }
    }
    val description = t("Camera preview")
    Box(Modifier.fillMaxWidth().aspectRatio(4f / 3f).clip(RoundedCornerShape(10.dp)).background(Color.Black).semantics { contentDescription = description }) {
        surface?.let { CameraXViewfinder(it, Modifier.fillMaxSize()) }
    }
}

private class ScanSession {
    val worker = Executors.newSingleThreadExecutor()
    @Volatile var open = true
    var release: () -> Unit = {}
    private val barcodes = Barcodes()

    fun read(image: ImageProxy): String? {
        if (!open) return null
        val plane = image.planes[0]
        val luma = ByteArray(plane.buffer.remaining()).also { plane.buffer.get(it) }
        return barcodes.read(luma, plane.rowStride, image.width, image.height, image.imageInfo.rotationDegrees)
    }

    fun close() { open = false; runCatching { release() }; worker.shutdown() }
}
