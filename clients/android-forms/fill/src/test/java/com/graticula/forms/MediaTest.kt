package com.graticula.forms

import com.google.zxing.BarcodeFormat
import com.google.zxing.MultiFormatWriter
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.time.Instant

/** The barcode reader over codes ZXing's own writer draws, and the names and sizes a recording and a picture get. */
class MediaTest {
    /** A camera frame's brightness with the code in the middle, its rows padded as a camera pads them. */
    private class Frame(val luma: ByteArray, val stride: Int, val width: Int, val height: Int)

    private fun frame(text: String, format: BarcodeFormat, w: Int, h: Int): Frame {
        val m = MultiFormatWriter().encode(text, format, w, h)
        val width = m.width + 120; val height = m.height + 80; val stride = width + 32
        val luma = ByteArray(stride * height) { 0xE6.toByte() }
        for (y in 0 until m.height) for (x in 0 until m.width) if (m[x, y]) luma[(y + 40) * stride + x + 60] = 0x20
        return Frame(luma, stride, width, height)
    }

    private val codes = listOf(
        Triple("https://example.com/a?b=ü", BarcodeFormat.QR_CODE, 300 to 300),
        Triple("5901234123457", BarcodeFormat.EAN_13, 400 to 160),
        Triple("96385074", BarcodeFormat.EAN_8, 360 to 160),
        Triple("012345678905", BarcodeFormat.UPC_A, 400 to 160),
        Triple("GRAT-0042", BarcodeFormat.CODE_128, 500 to 160),
        Triple("GRAT-42", BarcodeFormat.CODE_39, 600 to 160),
        Triple("30712345000010", BarcodeFormat.ITF, 500 to 160),
        Triple("Tree 17", BarcodeFormat.DATA_MATRIX, 240 to 240),
        Triple("Tree 17", BarcodeFormat.PDF_417, 500 to 200),
        Triple("Tree 17", BarcodeFormat.AZTEC, 240 to 240),
    )

    @Test fun a_code_is_read_in_every_format_asked_for() {
        for ((text, format, size) in codes) {
            val f = frame(text, format, size.first, size.second)
            assertEquals("$format", text, Barcodes().read(f.luma, f.stride, f.width, f.height, 0))
        }
    }

    @Test fun a_code_is_read_however_the_phone_is_turned() {
        val reader = Barcodes()
        for ((text, format, size) in codes) {
            val f = frame(text, format, size.first, size.second)
            for (turn in listOf(90, 180, 270)) {
                val t = Barcodes.turned(f.luma, f.stride, f.width, f.height, 360 - turn)
                val (w, h) = if (turn == 180) f.width to f.height else f.height to f.width
                assertEquals("$format $turn", text, reader.read(t, w, w, h, turn))
            }
        }
        // A striped code held on its side, with the frame itself upright.
        val f = frame("5901234123457", BarcodeFormat.EAN_13, 400, 160)
        assertEquals("5901234123457", reader.read(Barcodes.turned(f.luma, f.stride, f.width, f.height, 90), f.height, f.height, f.width, 0))
    }

    @Test fun a_frame_with_no_code_says_nothing() {
        assertNull(Barcodes().read(ByteArray(320 * 240) { (it * 7).toByte() }, 320, 320, 240, 90))
    }

    @Test fun a_recording_is_named_as_the_web_form_names_one() {
        assertEquals("voice-20261231T101500.m4a", Recording.name("voice", Instant.parse("2026-12-31T10:15:00.987Z")))
        assertEquals(listOf("0:00", "1:05", "10:00"), listOf(0L, 65L, 600L).map { Recording.clock(it) })
    }

    @Test fun a_picture_is_held_to_its_long_edge() {
        assertEquals(Pictures.Size(1280, 960, true), Pictures.fitted(4000, 3000, 1280))
        assertEquals(Pictures.Size(800, 600, false), Pictures.fitted(800, 600, 1280))
        assertEquals(Pictures.Size(4000, 3000, false), Pictures.fitted(4000, 3000, 0))
        assertEquals("IMG_1.2", Pictures.stem("IMG_1.2.HEIC"))
    }
}
