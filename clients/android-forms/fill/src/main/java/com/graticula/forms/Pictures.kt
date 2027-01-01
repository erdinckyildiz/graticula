package com.graticula.forms

import android.Manifest
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.graphics.Paint
import android.media.ExifInterface
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Draw
import androidx.compose.material.icons.outlined.Image
import androidx.compose.material.icons.outlined.PhotoCamera
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChanged
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID
import kotlin.math.max
import com.graticula.mobile.*

/** Pictures as `fill.js` keeps them: sizes, names and the JPEG an annotated photo becomes. */
object Pictures {
    /** `fill.js` `ANNOTATE_DEFAULT_EDGE`: the long side of an annotated photo when the form sets no `max-pixels`. */
    const val ANNOTATE_EDGE = 1280

    data class Size(val w: Int, val h: Int, val scaled: Boolean)

    /** `fill.js` `fittedSize`: no longer than [edge] on the long side, and never enlarged. 0 is no limit. */
    fun fitted(w: Int, h: Int, edge: Int): Size {
        val long = max(w, h)
        if (edge <= 0 || long <= edge) return Size(w, h, false)
        val scale = edge.toDouble() / long
        return Size(max(1, Math.round(w * scale).toInt()), max(1, Math.round(h * scale).toInt()), true)
    }

    /** `fill.js` `fileStem`. */
    fun stem(name: String) = name.replace(Regex("\\.[^.]+$"), "").ifEmpty { "photo" }

    fun edge(q: Question) = q.parameters["max-pixels"]?.toDoubleOrNull()?.toInt()?.takeIf { it > 0 }

    /**
     * A photo the right way up, no longer than [edge] on its long side, on white. A phone stores the turn beside the
     * pixels (EXIF), a browser applies it and [BitmapFactory] does not. Null for a file this device cannot read as a picture.
     */
    fun decode(file: File, edge: Int): Pair<Bitmap, Boolean>? = try {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.path, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) null else {
            val size = fitted(bounds.outWidth, bounds.outHeight, edge)
            var sample = 1
            while (bounds.outWidth / (sample * 2) >= size.w && bounds.outHeight / (sample * 2) >= size.h) sample *= 2
            val raw = BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = sample })
            if (raw == null) null else {
                val orientation = runCatching { ExifInterface(file.path).getAttributeInt(ExifInterface.TAG_ORIENTATION, 1) }.getOrDefault(1)
                val m = Matrix().apply { setScale(size.w.toFloat() / raw.width, size.h.toFloat() / raw.height) }
                when (orientation) {
                    2 -> m.postScale(-1f, 1f); 3 -> m.postRotate(180f); 4 -> m.postScale(1f, -1f)
                    5 -> { m.postRotate(90f); m.postScale(-1f, 1f) }; 6 -> m.postRotate(90f)
                    7 -> { m.postRotate(270f); m.postScale(-1f, 1f) }; 8 -> m.postRotate(270f)
                }
                val turned = orientation in 5..8
                val out = Bitmap.createBitmap(if (turned) size.h else size.w, if (turned) size.w else size.h, Bitmap.Config.ARGB_8888)
                val box = android.graphics.RectF(0f, 0f, raw.width.toFloat(), raw.height.toFloat()).also { m.mapRect(it) }
                m.postTranslate(-box.left, -box.top)
                android.graphics.Canvas(out).apply { drawColor(android.graphics.Color.WHITE); drawBitmap(raw, m, Paint(Paint.FILTER_BITMAP_FLAG)) }
                raw.recycle()
                out to size.scaled
            }
        }
    } catch (e: Exception) { null } catch (e: OutOfMemoryError) { null }

    fun write(bmp: Bitmap, file: File, png: Boolean) =
        file.outputStream().use { bmp.compress(if (png) Bitmap.CompressFormat.PNG else Bitmap.CompressFormat.JPEG, 90, it) }
}

/** One line drawn: its colour, its width and its points, in the picture's own pixels. */
class Stroke(val colour: Int, val width: Float, val points: List<Offset>)

private fun paint(canvas: android.graphics.Canvas, strokes: List<Stroke>) {
    val p = Paint(Paint.ANTI_ALIAS_FLAG).apply { strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }
    strokes.forEach { s ->
        p.color = s.colour; p.strokeWidth = s.width
        if (s.points.size == 1) {
            p.style = Paint.Style.FILL
            canvas.drawCircle(s.points[0].x, s.points[0].y, s.width / 2, p)
        } else {
            p.style = Paint.Style.STROKE
            val path = android.graphics.Path()
            s.points.forEachIndexed { i, at -> if (i == 0) path.moveTo(at.x, at.y) else path.lineTo(at.x, at.y) }
            canvas.drawPath(path, p)
        }
    }
}

/** The pad both kinds of drawing share: [base] fitted to it, the lines over it, one finger drawing. A touch is a dot. */
@Composable
private fun Pad(
    modifier: Modifier, base: Bitmap?, pixels: IntSize, strokes: List<Stroke>, colour: Int, widthDp: Float,
    enabled: Boolean, name: String, done: (Stroke) -> Unit,
) {
    val density = LocalDensity.current.density
    var shown by remember { mutableStateOf(IntSize.Zero) }
    val live = remember { mutableStateListOf<Offset>() }
    val scale = if (shown.width > 0 && pixels.width > 0) pixels.width.toFloat() / shown.width else 1f
    val scaleNow by rememberUpdatedState(scale)
    val finish by rememberUpdatedState { points: List<Offset> -> done(Stroke(colour, widthDp * density * scale, points)) }
    Canvas(
        modifier.clip(RoundedCornerShape(10.dp)).background(Color.White).border(1.dp, Outline, RoundedCornerShape(10.dp))
            .onSizeChanged { shown = it }
            .semantics { role = Role.Image; contentDescription = name }
            .pointerInput(enabled) {
                if (!enabled) return@pointerInput
                awaitEachGesture {
                    val down = awaitFirstDown()
                    down.consume()
                    live.clear(); live.add(down.position * scaleNow)
                    while (true) {
                        val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                        if (change.positionChanged()) live.add(change.position * scaleNow)
                        change.consume()
                        if (!change.pressed) break
                    }
                    finish(live.toList()); live.clear()
                }
            },
    ) {
        drawIntoCanvas { c ->
            val n = c.nativeCanvas
            n.save()
            if (scale > 0) n.scale(1 / scale, 1 / scale)
            base?.let { n.drawBitmap(it, null, android.graphics.Rect(0, 0, max(1, pixels.width), max(1, pixels.height)), Paint(Paint.FILTER_BITMAP_FLAG)) }
            paint(n, strokes)
            if (live.isNotEmpty()) paint(n, listOf(Stroke(colour, widthDp * density * scale, live.toList())))
            n.restore()
        }
    }
}

private const val INK = 0xFF101826.toInt()

/**
 * `signature`, and `draw`, which is the same pad taller: a blank sheet drawn on with a finger and kept as a PNG named
 * after the question, after every line, as `fill.js` `signatureWidget`.
 */
@Composable
fun DrawField(c: Ctx, inst: Instance, q: Question, spoken: String, readOnly: Boolean, freehand: Boolean) {
    val file = c.state.fileOf(inst, q)
    // What a draft held when the question was opened is the ground the next lines go over.
    var base by remember { mutableStateOf(file?.let { BitmapFactory.decodeFile(it.path) }) }
    val strokes = remember { mutableStateListOf<Stroke>() }
    var size by remember { mutableStateOf(IntSize.Zero) }
    var said by remember { mutableStateOf("") }

    fun save() {
        if (size.width == 0) return
        val bmp = Bitmap.createBitmap(size.width, size.height, Bitmap.Config.ARGB_8888)
        val canvas = android.graphics.Canvas(bmp).apply { drawColor(android.graphics.Color.WHITE) }
        base?.let { canvas.drawBitmap(it, null, android.graphics.Rect(0, 0, bmp.width, bmp.height), Paint(Paint.FILTER_BITMAP_FLAG)) }
        paint(canvas, strokes)
        val old = c.state.fileOf(inst, q)
        val f = File(c.media, UUID.randomUUID().toString() + ".png")
        Pictures.write(bmp, f, png = true)
        c.state.attach(inst, q, Attached(f.absolutePath, "${q.name}.png", "image/png"))
        c.changed()
        old?.let { File(it.path).delete() }
        said = if (freehand) t("Drawing captured.") else t("Signature captured.")
    }

    Column {
        if (freehand && !readOnly) {
            Text(t("Drawing needs a mouse, a pen or a finger. It cannot be done with the keyboard alone."), color = Muted, fontSize = 13.sp)
            Spacer(Modifier.height(8.dp))
        }
        Pad(
            Modifier.fillMaxWidth().height(if (freehand) 280.dp else 180.dp).onSizeChanged { size = it }, base, size, strokes, INK, 2.2f,
            enabled = !readOnly, name = spoken,
        ) { strokes.add(it); save() }
        if (!freehand && file == null && !readOnly) Text(t("Sign above with your finger."), color = Muted, fontSize = 13.sp)
        if (file != null && !readOnly) TextButton(onClick = {
            File(file.path).delete(); strokes.clear(); base = null
            c.state.attach(inst, q, null); c.changed()
            said = if (freehand) t("Drawing cleared.") else t("Signature cleared.")
        }, modifier = Modifier.heightIn(min = 48.dp)) { Text(if (freehand) t("Clear drawing") else t("Clear signature")) }
        Said(said)
    }
}

/** The camera and the gallery, which every picture question starts from. */
@Composable
private fun PhotoButtons(c: Ctx, q: Question, others: @Composable () -> Unit = {}, said: (String) -> Unit, taken: (Chosen) -> Unit) {
    val context = LocalContext.current
    var pending by remember { mutableStateOf<File?>(null) }
    val camera = rememberLauncherForActivityResult(ActivityResultContracts.TakePicture()) { ok ->
        val f = pending; pending = null
        if (ok && f != null && f.length() > 0) taken(Chosen(f, "${q.name.trimStart('_')}.jpg", "image/jpeg")) else f?.delete()
    }
    val gallery = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri: Uri? ->
        if (uri != null) copyIn(context, uri, c.media)?.let(taken) ?: said(t("The file could not be read."))
    }
    // An app that declares the camera permission, as the barcode scanner needs, may not even ask the camera app for a
    // photo without holding it.
    val gate = rememberGate(Manifest.permission.CAMERA) { said(t("Camera permission was not given. Choose a file instead.")) }
    Buttons {
        OutlinedButton(onClick = {
            gate {
                val f = File(c.media, UUID.randomUUID().toString() + ".jpg").also { pending = it }
                runCatching { camera.launch(FileProvider.getUriForFile(context, context.packageName + ".files", f)) }
                    .onFailure { said(t("No camera was found. Choose a file instead.")) }
            }
        }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.PhotoCamera, null); Spacer(Modifier.width(6.dp)); Text(t("Camera")) }
        OutlinedButton(onClick = {
            gallery.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
        }, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.Image, null); Spacer(Modifier.width(6.dp)); Text(t("Gallery")) }
        others()
    }
}

@Composable
private fun Photo(file: Attached) {
    val bmp = remember(file.path) { Pictures.decode(File(file.path), 1024)?.first }
    if (bmp != null) Image(
        bmp.asImageBitmap(), t("The attached photo"), contentScale = ContentScale.Fit, alignment = Alignment.CenterStart,
        modifier = Modifier.fillMaxWidth().heightIn(max = 220.dp).clip(RoundedCornerShape(10.dp)),
    )
    else Text(file.name, color = Ink, fontSize = 15.sp)
}

/** A photo from the camera or the gallery, held to `max-pixels` when the form sets it, kept until its submission is sent. */
@Composable
fun ImageField(c: Ctx, inst: Instance, q: Question, readOnly: Boolean) {
    val file = c.state.fileOf(inst, q)
    var said by remember { mutableStateOf("") }

    fun keep(p: Chosen) {
        val edge = Pictures.edge(q)
        val small = if (edge == null) null else Pictures.decode(p.file, edge)?.takeIf { it.second }?.first
        val kept = if (small == null) p else {
            val f = File(c.media, UUID.randomUUID().toString() + ".jpg")
            Pictures.write(small, f, png = false)
            p.file.delete()
            Chosen(f, Pictures.stem(p.name) + ".jpg", "image/jpeg")
        }
        val old = c.state.fileOf(inst, q)
        c.state.attach(inst, q, Attached(kept.file.absolutePath, kept.name, kept.type)); c.changed()
        old?.let { File(it.path).delete() }
        said = ""
    }

    Column {
        if (file != null) { Photo(file); Spacer(Modifier.height(8.dp)) }
        if (!readOnly) PhotoButtons(c, q, others = {
            if (file != null) TextButton(onClick = { File(file.path).delete(); c.state.attach(inst, q, null); c.changed() }) { Text(t("Remove")) }
        }, said = { said = it }) { keep(it) }
        Said(said)
    }
}

private val COLOURS = listOf(0xFFD7191C.toInt() to "Red", 0xFFFFD400.toInt() to "Yellow", 0xFF1F6FD1.toInt() to "Blue", INK to "Black", 0xFFFFFFFF.toInt() to "White")
private val WIDTHS = listOf(2f to "Thin", 5f to "Medium", 10f to "Thick")

/**
 * `annotate`: a photo that answers the question as soon as it is chosen, and that can be drawn on. Drawing replaces the
 * answer with one flattened JPEG after every line; with every line undone the answer is the photo again
 * (`fill.js` `annotateWidget`).
 */
@Composable
fun AnnotateField(c: Ctx, inst: Instance, q: Question, readOnly: Boolean) {
    val file = c.state.fileOf(inst, q)
    val scope = rememberCoroutineScope()
    val edge = Pictures.edge(q) ?: Pictures.ANNOTATE_EDGE
    var base by remember { mutableStateOf<Bitmap?>(null) }
    var photo by remember { mutableStateOf<Attached?>(null) }
    val strokes = remember { mutableStateListOf<Stroke>() }
    var open by remember { mutableStateOf(false) }
    var closed by remember { mutableStateOf(false) } // the pad was closed just now, so its smaller picture is brought into view
    var busy by remember { mutableStateOf(false) }
    var colour by remember { mutableIntStateOf(0) }
    var width by remember { mutableIntStateOf(1) }
    var said by remember { mutableStateOf("") }

    fun answer(a: Attached?) {
        val old = c.state.fileOf(inst, q)
        c.state.attach(inst, q, a); c.changed()
        // The photo under the lines is kept while it can still be drawn on again; a flattened copy is not.
        if (old != null && old.path != a?.path && old.path != photo?.path) File(old.path).delete()
    }
    fun save() {
        val under = base; val original = photo
        if (under == null || original == null) return
        if (strokes.isEmpty()) { answer(original); return }
        val bmp = under.copy(Bitmap.Config.ARGB_8888, true)
        paint(android.graphics.Canvas(bmp), strokes)
        val f = File(c.media, UUID.randomUUID().toString() + ".jpg")
        Pictures.write(bmp, f, png = false)
        answer(Attached(f.absolutePath, Pictures.stem(original.name) + ".jpg", "image/jpeg"))
    }
    fun take(p: Chosen) {
        busy = true; said = t("Opening the photo…")
        scope.launch {
            val fitted = withContext(Dispatchers.Default) { Pictures.decode(p.file, edge) }
            var kept = Attached(p.file.absolutePath, p.name, p.type)
            if (fitted != null && fitted.second) {
                val f = File(c.media, UUID.randomUUID().toString() + ".jpg")
                Pictures.write(fitted.first, f, png = false)
                p.file.delete()
                kept = Attached(f.absolutePath, Pictures.stem(p.name) + ".jpg", "image/jpeg")
            }
            strokes.clear(); base = fitted?.first; photo = kept
            answer(kept)
            open = fitted != null; busy = false
            said = if (fitted != null) t("Photo attached. You can draw on it, or leave it as it is.")
            else t("This photo could not be opened for drawing. It is attached as it is.")
        }
    }
    fun draw(held: Attached) {
        if (base != null) { open = true; return }
        busy = true; said = t("Opening the photo…")
        scope.launch {
            val fitted = withContext(Dispatchers.Default) { Pictures.decode(File(held.path), edge) }
            busy = false
            if (fitted == null) { said = t("This photo could not be opened for drawing. It is attached as it is."); return@launch }
            strokes.clear(); base = fitted.first; photo = held; open = true; said = ""
        }
    }
    // Leaving the question: the photo under a flattened picture is no longer needed by anyone.
    DisposableEffect(Unit) {
        onDispose { photo?.let { p -> if (c.state.fileOf(inst, q)?.path != p.path) File(p.path).delete() } }
    }

    Column {
        val under = base
        if (file == null) {
            if (!readOnly) {
                Text(t("Choose or take a photo, then draw on it if you need to. The photo can be sent as it is."), color = Muted, fontSize = 13.sp)
                Spacer(Modifier.height(8.dp))
                PhotoButtons(c, q, said = { said = it }) { take(it) }
            }
        } else if (open && under != null && !readOnly) {
            Column(Modifier.revealed()) {
                Text(t("Drawing needs a mouse, a pen or a finger. It cannot be done with the keyboard alone."), color = Muted, fontSize = 13.sp)
                Spacer(Modifier.height(8.dp))
                Pad(
                    (under.width.toFloat() / under.height).let { shape ->
                        // A tall photo is held to a height that leaves its buttons on a phone's screen, and room to scroll beside it.
                        if (shape < 0.9f) Modifier.height(360.dp).aspectRatio(shape, matchHeightConstraintsFirst = true) else Modifier.fillMaxWidth().aspectRatio(shape)
                    }, under, IntSize(under.width, under.height),
                    strokes, COLOURS[colour].first, WIDTHS[width].first, enabled = true, name = t("The photo, to draw on"),
                ) { strokes.add(it); save(); said = "" }
                Spacer(Modifier.height(8.dp))
                Text(t("Pen colour") + ": " + t(COLOURS[colour].second), color = Ink, fontSize = 14.sp)
                Row(Modifier.selectableGroup()) {
                    COLOURS.forEachIndexed { i, (rgb, word) ->
                        val name = t(word)
                        Box(
                            Modifier.size(48.dp).clip(CircleShape).selectable(i == colour, role = Role.RadioButton) { colour = i }.semantics { contentDescription = name },
                            contentAlignment = Alignment.Center,
                        ) {
                            Box(Modifier.size(if (i == colour) 40.dp else 28.dp).clip(CircleShape).border(BorderStroke(if (i == colour) 3.dp else 1.dp, if (i == colour) Accent else Outline), CircleShape), contentAlignment = Alignment.Center) {
                                Box(Modifier.size(26.dp).clip(CircleShape).background(Color(rgb)).border(1.dp, Outline, CircleShape))
                            }
                        }
                    }
                }
                Text(t("Pen width"), color = Ink, fontSize = 14.sp)
                Row(Modifier.selectableGroup(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    WIDTHS.forEachIndexed { i, (_, word) -> FilterChip(i == width, { width = i }, { Text(t(word)) }, Modifier.heightIn(min = 48.dp)) }
                }
                Buttons {
                    OutlinedButton(onClick = { strokes.removeAt(strokes.lastIndex); save(); said = t("Last line undone.") }, enabled = strokes.isNotEmpty(), shape = RoundedCornerShape(10.dp)) { Text(t("Undo")) }
                    OutlinedButton(onClick = { strokes.clear(); save(); said = t("Drawing cleared. The photo is as it was.") }, enabled = strokes.isNotEmpty(), shape = RoundedCornerShape(10.dp)) { Text(t("Clear drawing")) }
                    Button(onClick = {
                        open = false
                        said = if (strokes.isEmpty()) t("The photo is attached as it is.") else t("The photo is saved with your drawing.")
                    }, shape = RoundedCornerShape(10.dp)) { Text(t("Done drawing")) }
                }
            }
        } else Column(if (closed) Modifier.revealed() else Modifier) {
            Photo(file)
            Spacer(Modifier.height(8.dp))
            if (!readOnly) Buttons {
                OutlinedButton(onClick = { draw(file) }, enabled = !busy, shape = RoundedCornerShape(10.dp)) { Icon(Icons.Outlined.Draw, null); Spacer(Modifier.width(6.dp)); Text(t("Draw on the photo")) }
                TextButton(onClick = {
                    val p = photo
                    photo = null; answer(null); p?.let { File(it.path).delete() }
                    base = null; strokes.clear(); open = false; said = t("Photo removed.")
                }) { Text(t("Remove photo")) }
            }
        }
        if (busy) CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 2.dp)
        Said(said)
    }
}
