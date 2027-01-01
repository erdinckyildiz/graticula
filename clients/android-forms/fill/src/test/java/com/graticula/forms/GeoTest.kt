package com.graticula.forms

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The arithmetic behind the points a person taps, and the answer's text, which `fill.js` must read the same. */
class GeoTest {
    @Test fun numbers_are_spelled_as_javascript_spells_them() {
        assertEquals(listOf("41", "28.9784", "0", "0.000001", "1e-7", "-1.5e-7", "-41.0123457", "10000000"),
            listOf(41.0, 28.9784, -0.0, 0.000001, 0.0000001, -0.00000015, Vertices.fixed(-41.01234567, 7), 1e7).map { Vertices.js(it) })
    }

    @Test fun points_are_written_and_read_as_the_web_form_does() {
        val text = "41.5 29 0 0;41.6 29.1 12.5 4.5"
        val points = Vertices.parse(text)
        assertEquals(listOf(Vertex(41.5, 29.0), Vertex(41.6, 29.1, 12.5, 4.5)), points)
        assertEquals(text, Vertices.text(points))
        // XLSForm's own spelling, with spaces after the separators and a trailing one, reads the same.
        assertEquals(points, Vertices.parse(" 41.5 29 ; 41.6 29.1 12.5 4.5; "))
        assertEquals("", Vertices.text(emptyList()))
        assertEquals("41.0123457 28.9784 35.25 4.6", Vertices.text(listOf(Vertices.fix(41.01234567, 28.9784, 35.25, 4.55000001))))
    }

    @Test fun digits_of_other_scripts_are_read_as_numbers() {
        assertEquals("41.5", latinDigits("٤١٫٥"))
        assertEquals("-12.7", latinDigits("-१२.७"))
        assertEquals("12.5", decimalText("12,5"))
        assertEquals("41.5", decimalText("٤١٫٥"))
    }

    private val view = MapView(41.0, 29.0, 16.0, 1000, 700, 2.0)

    @Test fun a_place_on_the_screen_goes_to_a_coordinate_and_back() {
        assertEquals(500.0, view.x(29.0), 1e-6)
        assertEquals(350.0, view.y(41.0), 1e-6)
        assertEquals(123.0, view.x(view.lonAt(123.0)), 1e-6)
        assertEquals(456.0, view.y(view.latAt(456.0)), 1e-6)
        assertTrue(view.latAt(0.0) > view.latAt(700.0))
    }

    @Test fun zooming_keeps_the_place_under_the_fingers() {
        val lon = view.lonAt(200.0); val lat = view.latAt(600.0)
        val v = view.moved(0.0, 0.0, 1.5, 200.0, 600.0)
        assertEquals(17.5, v.zoom, 1e-9)
        assertEquals(200.0, v.x(lon), 1e-6); assertEquals(600.0, v.y(lat), 1e-6)
        val moved = view.moved(30.0, -20.0, 0.0, 0.0, 0.0)
        assertEquals(530.0, moved.x(29.0), 1e-6); assertEquals(330.0, moved.y(41.0), 1e-6)
    }

    @Test fun every_point_is_in_the_fitted_view() {
        val points = listOf(Vertex(41.0, 29.0), Vertex(41.02, 29.05), Vertex(40.98, 29.01))
        val v = view.fitted(points)
        assertTrue(points.all { v.shows(it) })
        assertEquals(17.0, view.fitted(points.take(1)).zoom, 0.0)
        assertEquals(41.0, view.fitted(points.take(1)).lat, 1e-9)
    }

    @Test fun the_tiles_cover_the_view() {
        val tiles = view.tiles(19)
        assertEquals(16, tiles[0].z)
        assertTrue(tiles.minOf { it.left } <= 0 && tiles.maxOf { it.left + it.size } >= 1000)
        assertTrue(tiles.minOf { it.top } <= 0 && tiles.maxOf { it.top + it.size } >= 700)
        // The tile that holds 41 N 29 E at zoom 16, by the slippy-map formula OpenStreetMap publishes.
        assertTrue(tiles.any { it.x == 38047 && it.y == 24571 })
        assertEquals(17, MapView(41.0, 29.0, 21.0, 100, 100, 1.0).tiles(17)[0].z)
        assertEquals("https://tile.openstreetmap.org/16/1/2.png", Ground.of("osm")!!.at(MapView.Tile(16, 1, 2, 0.0, 0.0, 1.0)))
    }

    @Test fun the_grid_and_the_scale_are_round_numbers() {
        val step = view.gridStep(80.0)
        assertEquals(1.0, step / MapView.niceAtLeast(step), 1e-9)
        assertTrue(view.x(29.0 + step) - view.x(29.0) >= 80.0 - 1e-6)
        val (metres, pixels) = view.scaleBar(200.0)
        assertEquals(100.0, metres, 1e-9) // 0.9 m a pixel here
        assertTrue(pixels in 80.0..200.0)
    }

    @Test fun a_form_that_names_no_ground_gets_no_tiles() {
        assertNull(Ground.of(null)); assertNull(Ground.of("none")); assertEquals("topo", Ground.of("topo")!!.name)
    }
}
