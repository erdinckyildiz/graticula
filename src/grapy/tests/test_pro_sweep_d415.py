"""D-415, 2026-12-10: options grapy refused by name, built to ArcGIS Pro 3.7's answers.

Measured with ``tools/pro-compare/sweep/cases/management_2.py`` (MinimumBoundingGeometry.CONVEX_HULL.MBG_FIELDS,
GeodeticDensify.LOXODROME / GREAT_ELLIPTIC / NORMAL_SECTION, Resample.BILINEAR / CUBIC / MAJORITY / NEAREST.edge /
BILINEAR.coarse — every one MATCH; MAJORITY's rule and an extent that is not a whole number of cells measured
again on 2026-12-10, below). Pro's own numbers are written here; the rasters are checked against the rule
recomputed independently (the rule is what was measured to hold to 2e-5 on every cell).
"""
import math
import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

import numpy  # noqa: E402

import grapy as arcpy  # noqa: E402 — the way a toolbox imports it


class _Folder(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.directory, True)

    def feature(self, name, kind, srid, wkts):
        path = arcpy.management.CreateFeatureclass(self.directory, f"{name}.gpkg", kind,
                                                   spatial_reference=srid).getOutput(0)
        with arcpy.da.InsertCursor(path, ["SHAPE@"]) as rows:
            for wkt in wkts:
                rows.insertRow([arcpy.FromWKT(wkt, arcpy.SpatialReference(srid))])
        return path

    def out(self, name):
        return os.path.join(self.directory, f"{name}.gpkg")


class ConvexHullFields(_Folder):
    FIELDS = ["MBG_Width", "MBG_Length", "MBG_APodX1", "MBG_APodY1", "MBG_APodX2", "MBG_APodY2", "MBG_Orientation"]

    def test_the_fields_pro_writes(self):
        x, y = 500000, 4500000
        source = self.feature("p", "POLYGON", 32635, [
            f"POLYGON (({x + 100} {y + 450}, {x + 300} {y + 550}, {x + 100} {y + 550}, {x + 100} {y + 450}))",
            f"POLYGON (({x + 420} {y + 300}, {x + 420} {y + 560}, {x + 560} {y + 560}, {x + 560} {y + 300}, "
            f"{x + 420} {y + 300}))",
            f"POLYGON (({x + 50} {y + 50}, {x + 50} {y + 250}, {x + 250} {y + 250}, {x + 250} {y + 50}, {x + 50} {y + 50}))"])
        out = arcpy.management.MinimumBoundingGeometry(source, self.out("h"), "CONVEX_HULL",
                                                       mbg_fields_option="MBG_FIELDS").getOutput(0)
        with arcpy.da.SearchCursor(out, self.FIELDS) as rows:
            got = list(rows)
        pro = [  # Pro 3.7: the triangle's least width (89.44), not its shortest side (100)
            (89.44271909999159, 223.60679774997897, x + 100, y + 450, x + 300, y + 550, 63.43494882292201),
            (140.0, 295.296461204668, x + 420, y + 300, x + 560, y + 560, 28.300755766006368),
            (200.0, 282.842712474619, x + 50, y + 50, x + 250, y + 250, 45.0)]
        for mine, theirs in zip(got, pro):
            for a, b in zip(mine, theirs):
                self.assertAlmostEqual(a, b, places=6)

    def test_collinear_input_is_a_thin_rectangle_with_no_width(self):
        x, y = 500000, 4500000
        source = self.feature("l", "POLYLINE", 32635, [f"LINESTRING ({x + 100} {y + 500}, {x + 250} {y + 420})"])
        out = arcpy.management.MinimumBoundingGeometry(source, self.out("c"), "CONVEX_HULL",
                                                       mbg_fields_option="MBG_FIELDS").getOutput(0)
        with arcpy.da.SearchCursor(out, [*self.FIELDS, "SHAPE@AREA"]) as rows:
            (*fields, area), = list(rows)
        expected = (0.0, 170.0, x + 100, y + 500, x + 250, y + 420, 118.07248693585295)   # Pro 3.7's
        for a, b in zip(fields, expected):
            self.assertAlmostEqual(a, b, places=6)
        self.assertAlmostEqual(area, 340.0, places=3)              # 170 long, 1 either side, as Pro drew it


class GeodeticCurves(_Folder):
    def densified(self, kind):
        source = self.feature("w", "POLYLINE", 4326, ["LINESTRING (0 0, 60 50)"])
        out = arcpy.management.GeodeticDensify(source, self.out(kind.lower()), kind, "500 Kilometers").getOutput(0)
        with arcpy.da.SearchCursor(out, ["SHAPE@WKT"]) as rows:
            (wkt,), = list(rows)
        import shapely
        return shapely.get_coordinates(shapely.from_wkt(wkt))

    def test_each_curve_lands_on_pros_vertices(self):
        pro = {  # Pro 3.7: 17 vertices; the 2nd and the 9th
            "LOXODROME": ((3.241347474000065, 3.1318267860000333), (26.779454903000044, 25.03944413000005)),
            "GREAT_ELLIPTIC": ((2.627868571000022, 3.6102054580000527), (22.890270100000066, 28.158601985000075)),
            "NORMAL_SECTION": ((2.627868571000022, 3.6102054580000527), (22.890270100000066, 28.158601985000075)),
        }
        for kind, (second, ninth) in pro.items():
            with self.subTest(kind):
                points = self.densified(kind)
                self.assertEqual(len(points), 17)
                self.assertLess(numpy.abs(points[1] - second).max(), 3e-5)
                self.assertLess(numpy.abs(points[8] - ninth).max(), 3e-5)

    def test_a_loxodrome_keeps_one_bearing(self):
        from pyproj import Geod
        points = self.densified("LOXODROME")
        geod = Geod(ellps="WGS84")
        bearings = geod.inv(points[:-1, 0], points[:-1, 1], points[1:, 0], points[1:, 1])[0]
        geodesic = self.densified("GEODESIC")
        turned = geod.inv(geodesic[:-1, 0], geodesic[:-1, 1], geodesic[1:, 0], geodesic[1:, 1])[0]
        # The chords of a rhumb line hold nearly one bearing; a geodesic's turn through many degrees.
        self.assertLess(numpy.ptp(bearings), 2.0)
        self.assertGreater(numpy.ptp(turned), 10 * numpy.ptp(bearings))


class BoundingCircle(_Folder):
    def test_a_circle_is_pro_s_202_chords_from_the_top(self):
        # Measured 2026-12-10 (D-415): Pro stores the circle as one true arc from its top, and its WKT is 203 vertices,
        # the second 360/202 degrees anticlockwise — for a 1 m square (radius 0.7071) the second vertex is
        # (499999.97801, 4500000.70676) round a centre at (500000, 4500000).
        square = self.feature("sq", "POLYGON", 32635, ["POLYGON((499999.5 4499999.5,499999.5 4500000.5,"
                                                       "500000.5 4500000.5,500000.5 4499999.5,499999.5 4499999.5))"])
        out = arcpy.management.MinimumBoundingGeometry(square, self.out("c"), "CIRCLE", mbg_fields_option="MBG_FIELDS"
                                                       ).getOutput(0)
        with arcpy.da.SearchCursor(out, ["SHAPE@WKT", "MBG_Diameter"]) as rows:
            wkt, diameter = next(iter(rows))
        vertices = wkt.split("(((")[1].split(")))")[0].split(", ")
        self.assertEqual(len(vertices), 203)
        first, second = ([float(v) for v in vertex.split()] for vertex in vertices[:2])
        self.assertAlmostEqual(first[0], 500000, places=6)
        self.assertAlmostEqual(first[1], 4500000.70711, places=5)
        self.assertAlmostEqual(second[0], 499999.97801, places=5)
        self.assertAlmostEqual(second[1], 4500000.70676, places=5)
        self.assertAlmostEqual(diameter, math.sqrt(2), places=9)


class ResampleMethods(_Folder):
    def dem(self):
        rows = numpy.arange(30)[:, None]
        cols = numpy.arange(30)[None, :]
        values = (100 + 0.5 * cols + 0.2 * rows + 3 * numpy.sin(cols / 3.0) * numpy.cos(rows / 4.0)).astype("float32")
        path = os.path.join(self.directory, "dem.tif")
        arcpy.NumPyArrayToRaster(values, arcpy.Point(0, 0), 10, 10).save(path)
        return path, values.astype(float)

    def read(self, path):
        return arcpy.RasterToNumPyArray(arcpy.Raster(path)).astype(float)

    def test_bilinear_is_the_four_centres_and_the_edge_cell_beyond_them(self):
        path, values = self.dem()
        out = arcpy.management.Resample(path, os.path.join(self.directory, "b.tif"), "15", "BILINEAR").getOutput(0)
        got = self.read(out)
        centres = (7.5 + 15 * numpy.arange(got.shape[0])) / 10 - 0.5
        p = numpy.clip(centres, 0, 29)
        i0 = numpy.clip(numpy.floor(p).astype(int), 0, 28)
        t = p - i0
        expected = ((1 - t)[:, None] * (1 - t)[None, :] * values[numpy.ix_(i0, i0)]
                    + (1 - t)[:, None] * t[None, :] * values[numpy.ix_(i0, i0 + 1)]
                    + t[:, None] * (1 - t)[None, :] * values[numpy.ix_(i0 + 1, i0)]
                    + t[:, None] * t[None, :] * values[numpy.ix_(i0 + 1, i0 + 1)])
        self.assertLess(numpy.abs(got - expected).max(), 1e-4)
        self.assertEqual(arcpy.Raster(out).pixelType, "F32")

    def test_cubic_is_keys_with_a_half(self):
        path, values = self.dem()
        got = self.read(arcpy.management.Resample(path, os.path.join(self.directory, "c.tif"), "15", "CUBIC"
                                                  ).getOutput(0))
        # The middle cell's centre (7.5 + 15·6 = 97.5 m) is 9.25 input centres in on both axes.
        t = 0.25
        w = [-0.5 * (1 + t) ** 3 + 2.5 * (1 + t) ** 2 - 4 * (1 + t) + 2, 1.5 * t ** 3 - 2.5 * t ** 2 + 1,
             1.5 * (1 - t) ** 3 - 2.5 * (1 - t) ** 2 + 1, -0.5 * (2 - t) ** 3 + 2.5 * (2 - t) ** 2 - 4 * (2 - t) + 2]
        expected = sum(w[j] * w[i] * values[8 + j, 8 + i] for j in range(4) for i in range(4))
        self.assertAlmostEqual(got[6, 6], expected, places=3)
        self.assertAlmostEqual(sum(w), 1.0, places=12)

    def test_nearest_on_an_edge_takes_the_cell_right_and_below(self):
        path, values = self.dem()
        got = self.read(arcpy.management.Resample(path, os.path.join(self.directory, "n.tif"), "20", "NEAREST"
                                                  ).getOutput(0))
        # Centres at 10, 30 … m: on the edge between cells 0 and 1, 2 and 3 …; Pro takes 1, 3 …
        self.assertTrue(numpy.array_equal(got, values[1::2, 1::2]))

    def test_majority_is_the_commonest_of_the_sixteen_nearest_cells(self):
        # Measured 2026-12-10 (D-415) on a random 0-4 raster at 7, 13, 20 and 30 m from 10 m: every cell is the
        # commonest of the sixteen input cells nearest its centre (cubic convolution's taps), those outside the raster
        # left out, the smaller on a tie. The cells whose centres fall inside the new cell are not what Pro counts.
        zones = numpy.full((8, 8), 7, "int32")
        zones[:2, :2] = 5                      # the new cell (0, 0)'s own four cells
        path = os.path.join(self.directory, "z.tif")
        arcpy.NumPyArrayToRaster(zones, arcpy.Point(0, 0), 10, 10).save(path)
        got = self.read(arcpy.management.Resample(path, os.path.join(self.directory, "m.tif"), "20", "MAJORITY"
                                                  ).getOutput(0))
        # Its centre (10 m, 10 m) has rows and columns 0-2 among its sixteen: four 5s against five 7s.
        self.assertEqual(got[0, 0], 7)
        ties = numpy.zeros((4, 4), "int32")
        ties[:, 2:] = 9                        # one new cell of 40 m over all sixteen: eight 0s and eight 9s
        tied = os.path.join(self.directory, "t.tif")
        arcpy.NumPyArrayToRaster(ties, arcpy.Point(0, 0), 10, 10).save(tied)
        got = self.read(arcpy.management.Resample(tied, os.path.join(self.directory, "t2.tif"), "40", "MAJORITY"
                                                  ).getOutput(0))
        self.assertEqual(got.tolist(), [[0]])

    def test_majority_refuses_floating_point(self):
        path, _ = self.dem()
        with self.assertRaisesRegex(arcpy.ExecuteError, "001847"):
            arcpy.management.Resample(path, os.path.join(self.directory, "f.tif"), "30", "MAJORITY")

    def test_an_extent_not_a_whole_number_of_cells_keeps_the_page_s_lower_left_corner(self):
        # Measured 2026-12-10 (D-415): 600 m at 35, 45, 7, 13, 70, 250, 80, 48 and 240 m gives the nearest whole
        # number of cells, half up, and a centre on or past the input's right edge is NoData. Pro keeps the top-left
        # corner; the page says the lower-left, and grapy follows the page (ADR-289 §5.2).
        path, values = self.dem()                                   # 30 × 30 cells of 10 m
        out = arcpy.management.Resample(path, os.path.join(self.directory, "w.tif"), "35", "NEAREST").getOutput(0)
        r = arcpy.Raster(out)
        self.assertEqual((r.width, r.height), (9, 9))               # 8.57 cells → 9
        self.assertEqual([round(v, 6) for v in (r.extent.XMin, r.extent.YMin, r.extent.XMax, r.extent.YMax)],
                         [0, 0, 315, 315])
        cells = self.read(out)
        self.assertEqual(cells[8, 0], values[28, 1])                # (17.5, 17.5) from the lower-left corner
        self.assertEqual(cells[0, 8], values[0, 29])                # (297.5, 297.5): the top row, 15 m above the input
        half = arcpy.management.Resample(path, os.path.join(self.directory, "h.tif"), "40", "BILINEAR").getOutput(0)
        grid = arcpy.RasterToNumPyArray(arcpy.Raster(half), nodata_to_value=numpy.nan)
        self.assertEqual(grid.shape, (8, 8))                        # 7.5 cells → 8
        self.assertTrue(numpy.isnan(grid[:, -1]).all())             # centres at x = 300 m, on the right edge
        self.assertFalse(numpy.isnan(grid[:, :-1]).any())           # the top row's, at y = 300 m, take the cell below

if __name__ == "__main__":
    unittest.main()
