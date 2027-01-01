package com.graticula.forms

import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.MultiFormatReader
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.ReaderException
import com.google.zxing.common.HybridBinarizer

/**
 * The app's barcode reader: one camera frame's brightness in, the code's text out. ZXing's Java core does the reading, and
 * no type of its leaves this file (build-vs-adopt-policy.md, Tier 2), as `barcode-reader.js` keeps the JavaScript port
 * inside itself. It reads the same thirteen formats the web form asks ZXing for.
 */
class Barcodes {
    private val reader = MultiFormatReader().apply {
        setHints(mapOf(DecodeHintType.POSSIBLE_FORMATS to listOf(
            BarcodeFormat.AZTEC, BarcodeFormat.CODABAR, BarcodeFormat.CODE_39, BarcodeFormat.CODE_93, BarcodeFormat.CODE_128,
            BarcodeFormat.DATA_MATRIX, BarcodeFormat.EAN_8, BarcodeFormat.EAN_13, BarcodeFormat.ITF, BarcodeFormat.PDF_417,
            BarcodeFormat.QR_CODE, BarcodeFormat.UPC_A, BarcodeFormat.UPC_E,
        )))
    }

    /**
     * The text of the code in a frame, or null when there is none. [luma] is one byte a pixel, [stride] bytes a row, and
     * [rotation] is the clockwise turn, in degrees, that puts the frame upright. A striped code is read along its rows only,
     * so a frame with nothing in it upright is tried once more on its side: the code or the phone may be turned.
     */
    fun read(luma: ByteArray, stride: Int, width: Int, height: Int, rotation: Int): String? {
        val upright = turned(luma, stride, width, height, rotation)
        val (w, h) = if (rotation % 180 == 0) width to height else height to width
        return decode(upright, w, h) ?: decode(turned(upright, w, w, h, 90), h, w)
    }

    private fun decode(luma: ByteArray, width: Int, height: Int): String? = try {
        reader.decodeWithState(BinaryBitmap(HybridBinarizer(PlanarYUVLuminanceSource(luma, width, height, 0, 0, width, height, false)))).text
            ?.ifEmpty { null }
    } catch (e: ReaderException) {
        null // no code in this frame, or one whose checksum does not hold
    } finally { reader.reset() }

    companion object {
        /** The frame turned clockwise by a right angle, its rows packed without padding. */
        fun turned(luma: ByteArray, stride: Int, width: Int, height: Int, degrees: Int): ByteArray {
            val out = ByteArray(width * height)
            for (y in 0 until height) for (x in 0 until width) {
                val at = when (Math.floorMod(degrees, 360)) {
                    90 -> x * height + (height - 1 - y)
                    180 -> (height - 1 - y) * width + (width - 1 - x)
                    270 -> (width - 1 - x) * height + y
                    else -> y * width + x
                }
                out[at] = luma[y * stride + x]
            }
            return out
        }
    }
}
