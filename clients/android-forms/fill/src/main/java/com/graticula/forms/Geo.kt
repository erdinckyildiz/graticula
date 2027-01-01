package com.graticula.forms

import java.math.BigDecimal
import java.math.RoundingMode
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.atan
import kotlin.math.cos
import kotlin.math.floor
import kotlin.math.ln
import kotlin.math.log2
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sinh
import kotlin.math.tan

/** One point of a geopoint, geotrace or geoshape answer: latitude, longitude, altitude, accuracy. */
data class Vertex(val lat: Double, val lon: Double, val alt: Double = 0.0, val accuracy: Double = 0.0)

/**
 * The text of a geotrace or geoshape answer — `lat lon alt acc;lat lon alt acc` — read and written as `fill.js`
 * `vertices` and `store` read and write it, down to how a number is spelled, so the same points are the same answer
 * from either client.
 */
object Vertices {
    fun parse(v: String): List<Vertex> = v.split(';').mapNotNull { part ->
        val n = part.trim().split(Regex("\\s+")).map { it.toDoubleOrNull() }
        val lat = n.getOrNull(0)
        val lon = n.getOrNull(1)
        if (lat == null || lon == null) null else Vertex(lat, lon, n.getOrNull(2) ?: 0.0, n.getOrNull(3) ?: 0.0)
    }

    fun text(points: List<Vertex>): String =
        points.joinToString(";") { js(it.lat) + " " + js(it.lon) + " " + js(it.alt) + " " + js(it.accuracy) }

    /** A device position as the web form keeps one: seven decimals of a degree, the altitude as given, the accuracy to 0.1 m. */
    fun fix(lat: Double, lon: Double, alt: Double, accuracy: Double) = Vertex(fixed(lat, 7), fixed(lon, 7), alt, fixed(accuracy, 1))

    /** `Number(n.toFixed(places))`. */
    fun fixed(n: Double, places: Int): Double = BigDecimal(n).setScale(places, RoundingMode.HALF_UP).toDouble()

    /** A number spelled as JavaScript spells it: no trailing `.0`, and an exponent only below 0.000001. */
    fun js(n: Double): String {
        if (n == 0.0 || !n.isFinite()) return "0"
        val d = BigDecimal(n.toString()).stripTrailingZeros()
        if (abs(n) >= 1e-6) return d.toPlainString()
        val digits = d.unscaledValue().abs().toString()
        val exponent = digits.length - 1 - d.scale()
        return (if (n < 0) "-" else "") + digits[0] + (if (digits.length > 1) "." + digits.substring(1) else "") + "e" + exponent
    }

    /** The points a line or an area needs before it is one. */
    fun needed(type: String) = if (type == "geotrace") 2 else 3
}

/** Numbers typed with Arabic, Persian or Devanagari digits, as those keyboards write them, in the digits a number is read in. */
fun latinDigits(s: String): String = buildString {
    s.forEach { ch ->
        when {
            ch == '\u066B' -> append('.') // the Arabic decimal separator
            ch !in '0'..'9' && Character.isDigit(ch) -> append(Character.digit(ch, 10))
            else -> append(ch)
        }
    }
}

/** A decimal as typed: a German, Spanish or Turkish keyboard has a comma where the answer has a point. */
fun decimalText(s: String): String = latinDigits(s).replace(',', '.')

/**
 * What a map on the screen shows: its centre and zoom, in the Web Mercator tiling every web map uses. Pure arithmetic,
 * with no Android in it, so it is tested on the JVM. [unit] is the size of a zoom-0 tile's 256 units on this screen,
 * the display's density.
 */
data class MapView(val lat: Double, val lon: Double, val zoom: Double, val width: Int, val height: Int, val unit: Double) {
    private val world get() = 256.0 * unit * 2.0.pow(zoom)

    fun x(lon: Double) = (mx(lon) - mx(this.lon)) * world + width / 2.0
    fun y(lat: Double) = (my(lat) - my(this.lat)) * world + height / 2.0
    fun lonAt(x: Double) = lonOf(mx(lon) + (x - width / 2.0) / world)
    fun latAt(y: Double) = latOf(my(lat) + (y - height / 2.0) / world)

    /** Zoomed by [by] levels with the place under ([fx], [fy]) kept where it is, then moved by ([dx], [dy]) pixels. */
    fun moved(dx: Double, dy: Double, by: Double, fx: Double, fy: Double): MapView {
        val z = (zoom + by).coerceIn(MIN_ZOOM, MAX_ZOOM)
        val scale = 2.0.pow(z - zoom)
        val cx = mx(lon) + (fx - width / 2.0) / world * (1 - 1 / scale) - dx / (world * scale)
        val cy = my(lat) + (fy - height / 2.0) / world * (1 - 1 / scale) - dy / (world * scale)
        return copy(lat = latOf(cy.coerceIn(0.0, 1.0)), lon = lonOf(cx), zoom = z)
    }

    fun zoomed(by: Double) = moved(0.0, 0.0, by, width / 2.0, height / 2.0)

    /** The view that shows every point with a margin, no closer than [FIT_ZOOM]. */
    fun fitted(points: List<Vertex>): MapView {
        if (points.isEmpty() || width == 0 || height == 0) return this
        val x0 = points.minOf { mx(it.lon) }; val x1 = points.maxOf { mx(it.lon) }
        val y0 = points.minOf { my(it.lat) }; val y1 = points.maxOf { my(it.lat) }
        val margin = 40.0 * unit
        val w = (width - 2 * margin).coerceAtLeast(unit); val h = (height - 2 * margin).coerceAtLeast(unit)
        val zx = if (x1 > x0) log2(w / ((x1 - x0) * 256 * unit)) else FIT_ZOOM
        val zy = if (y1 > y0) log2(h / ((y1 - y0) * 256 * unit)) else FIT_ZOOM
        return copy(lat = latOf((y0 + y1) / 2), lon = lonOf((x0 + x1) / 2), zoom = min(FIT_ZOOM, min(zx, zy)).coerceIn(MIN_ZOOM, MAX_ZOOM))
    }

    fun shows(p: Vertex) = x(p.lon) in 0.0..width.toDouble() && y(p.lat) in 0.0..height.toDouble()

    data class Tile(val z: Int, val x: Int, val y: Int, val left: Double, val top: Double, val size: Double)

    /** The tiles that cover the view, and where each is drawn; [maxZoom] is the source's deepest level. */
    fun tiles(maxZoom: Int): List<Tile> {
        val z = Math.round(zoom).toInt().coerceIn(0, maxZoom)
        val n = 1 shl z
        val size = world / n
        val left = mx(lon) * world - width / 2.0
        val top = my(lat) * world - height / 2.0
        val out = ArrayList<Tile>()
        for (ty in floor(top / size).toInt()..floor((top + height) / size).toInt()) {
            if (ty !in 0 until n) continue
            for (tx in floor(left / size).toInt()..floor((left + width) / size).toInt()) {
                out.add(Tile(z, Math.floorMod(tx, n), ty, tx * size - left, ty * size - top, size))
            }
        }
        return out
    }

    /** The step of the grid in degrees: 1, 2 or 5 of a power of ten, its lines at least [apart] pixels from each other. */
    fun gridStep(apart: Double): Double = niceAtLeast(apart / world * 360.0).coerceAtMost(90.0)

    /** The grid's lines over [from]..[to], as multiples of [step]; empty when there would be too many to read. */
    fun lines(from: Double, to: Double, step: Double): List<Double> {
        val a = Math.ceil(from / step).toLong(); val b = floor(to / step).toLong()
        return if (b - a > 60) emptyList() else (a..b).map { it * step }
    }

    /** The scale bar: a round number of metres no longer than [longest] pixels, and its length in pixels. */
    fun scaleBar(longest: Double): Pair<Double, Double> {
        val metresPerPixel = EQUATOR * cos(Math.toRadians(lat)) / world
        val limit = longest * metresPerPixel
        val power = 10.0.pow(floor(kotlin.math.log10(limit)))
        val metres = listOf(5.0, 2.0, 1.0).map { it * power }.first { it <= limit * (1 + 1e-9) }
        return metres to metres / metresPerPixel
    }

    companion object {
        const val MIN_ZOOM = 1.0
        const val MAX_ZOOM = 21.0
        /** `fill.js` `fit(…, maxZoom: 17)`. */
        const val FIT_ZOOM = 17.0
        /** `fill.js` `PLACE_ZOOM`: a tap farther out than this zooms in instead of answering. */
        const val PLACE_ZOOM = 15.0
        private const val EQUATOR = 40_075_016.686

        private fun mx(lon: Double) = lon / 360.0 + 0.5
        private fun my(lat: Double): Double {
            val r = Math.toRadians(lat.coerceIn(-85.05112878, 85.05112878))
            return 0.5 - ln(tan(PI / 4 + r / 2)) / (2 * PI)
        }
        private fun lonOf(x: Double): Double { val v = x - floor(x); return v * 360.0 - 180.0 }
        private fun latOf(y: Double) = Math.toDegrees(atan(sinh((0.5 - y) * 2 * PI)))

        fun niceAtLeast(v: Double): Double {
            val power = 10.0.pow(floor(kotlin.math.log10(v)))
            return listOf(1.0, 2.0, 5.0, 10.0).map { it * power }.first { it >= v * (1 - 1e-9) }
        }
    }
}

/** The tiles a form names as its ground (`graticula:basemap`): the two addresses `fill.js` `groundLayers` uses, or none. */
data class Ground(val name: String, val url: String, val maxZoom: Int, val credit: String) {
    fun at(t: MapView.Tile) = url.replace("{z}", "${t.z}").replace("{x}", "${t.x}").replace("{y}", "${t.y}")

    companion object {
        fun of(kind: String?): Ground? = when (kind) {
            "osm" -> Ground("osm", "https://tile.openstreetmap.org/{z}/{x}/{y}.png", 19, "© OpenStreetMap contributors")
            "topo" -> Ground("topo", "https://tile.opentopomap.org/{z}/{x}/{y}.png", 17, "© OpenStreetMap contributors, SRTM | © OpenTopoMap (CC-BY-SA)")
            else -> null
        }
    }
}
