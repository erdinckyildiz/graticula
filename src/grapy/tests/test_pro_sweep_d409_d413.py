"""D-409 and D-413, 2026-12-10: what ArcGIS Pro 3.7 answers, measured by probes beside the Pro sweep.

D-409: Pro's 75 environments and their values before they are set (arcpy.ListEnvironments and getattr(arcpy.env, n)).
D-413: the cell type a multidimensional raster answers — a netCDF variable's own, and AggregateMultidimensionalRaster's
and sa.Anomaly's from it (netCDF variables of F32, F64, S16 and S32).
"""
import os
import shutil
import sys
import tempfile
import unittest

import numpy as np

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

import grapy as arcpy  # noqa: E402 — the way a toolbox imports it


class ProEnvironments(unittest.TestCase):
    def setUp(self):
        self.addCleanup(arcpy.ResetEnvironments)

    def test_pro_s_seventy_five_environments_are_held_with_pro_s_defaults(self):
        names = arcpy.ListEnvironments()
        self.assertEqual(len(names), 75)
        self.assertEqual(names[:3], ["autoCommit", "XYResolution", "processingServerUser"])
        self.assertEqual(names[-1], "returnPathlib")
        self.assertEqual(arcpy.ListEnvironments("xy*"), ["XYResolution", "XYDomain", "XYTolerance"])
        # Reading one grapy's tools do not consult answered AttributeError; Pro answers its default.
        self.assertEqual((arcpy.env.parallelProcessingFactor, arcpy.env.XYTolerance, arcpy.env.cellAlignment,
                          arcpy.env.autoCommit, arcpy.env.pyramid, arcpy.env["tileSize"]),
                         (None, None, "DEFAULT", 1000, "PYRAMIDS -1 NEAREST DEFAULT 75 NO_SKIP NO_SIPS", "128 128"))

    def test_reset_and_clear_return_them_to_pro_s_defaults(self):
        arcpy.env.XYTolerance = "0.01 Meters"
        arcpy.env.parallelProcessingFactor = "50%"
        arcpy.ResetEnvironments()
        self.assertEqual((arcpy.env.XYTolerance, arcpy.env.parallelProcessingFactor), (None, None))
        arcpy.env.cellAlignment = "ALIGN_WITH_PROCESSING_EXTENT"
        arcpy.ClearEnvironment("cellAlignment")
        self.assertEqual(arcpy.env.cellAlignment, "DEFAULT")
        with arcpy.EnvManager(XYTolerance="1 Meters"):
            self.assertEqual(arcpy.env.XYTolerance, "1 Meters")
        self.assertIsNone(arcpy.env.XYTolerance)


class MultidimensionalCellTypes(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.directory, True)

    def netcdf(self, kind):
        from scipy.io import netcdf_file
        path = os.path.join(self.directory, f"{kind}.nc")
        f = netcdf_file(path, "w", version=2)
        f.createDimension("time", 3)
        f.createDimension("y", 4)
        f.createDimension("x", 4)
        t = f.createVariable("time", "f8", ("time",))
        t.units, t.calendar, t.axis, t.standard_name = b"days since 2000-01-01 00:00:00", b"standard", b"T", b"time"
        t[:] = [14, 45, 380]
        y = f.createVariable("y", "f8", ("y",))
        y.units, y.standard_name, y.axis = b"m", b"projection_y_coordinate", b"Y"
        y[:] = [35, 25, 15, 5]
        x = f.createVariable("x", "f8", ("x",))
        x.units, x.standard_name, x.axis = b"m", b"projection_x_coordinate", b"X"
        x[:] = [5, 15, 25, 35]
        v = f.createVariable("temp", kind, ("time", "y", "x"))
        v._FillValue = np.array(-9999, dtype=kind)
        v[:] = (np.arange(48).reshape(3, 4, 4) / 7).astype(kind)
        f.close()
        return path

    def test_a_variable_answers_its_file_s_cell_type(self):
        for kind, pixel in (("f4", "F32"), ("f8", "F64"), ("i2", "S16"), ("i4", "S32")):
            path = self.netcdf(kind)
            self.assertEqual(arcpy.Raster(path, True).pixelType, pixel)
            self.assertEqual(arcpy.Raster(path).pixelType, pixel)          # the first slice, as a plain raster

    def test_aggregate_and_anomaly_keep_a_float_type_and_float_an_integer_one(self):
        expected = {"f4": ("F32", "F32", "F32", "F64"), "f8": ("F64", "F64", "F64", "F64"),
                    "i2": ("F32", "F64", "F32", "F64")}       # MAXIMUM of integers: Pro's U8 not derived (F64)
        for kind, (mean, maximum, anomaly, generated) in expected.items():
            r = arcpy.Raster(self.netcdf(kind), True)
            got = (arcpy.ia.AggregateMultidimensionalRaster(r, "StdTime", "MEAN", None, "ALL").pixelType,
                   arcpy.ia.AggregateMultidimensionalRaster(r, "StdTime", "MAXIMUM", None, "ALL").pixelType,
                   arcpy.sa.Anomaly(r, "StdTime", "DIFFERENCE_FROM_MEAN").pixelType,
                   arcpy.ia.GenerateMultidimensionalAnomaly(r, None, "DIFFERENCE_FROM_MEAN").pixelType)
            self.assertEqual(got, (mean, maximum, anomaly, generated), kind)
        # An F32 answer holds 32-bit values: the mean of 0, 16/7 and 32/7 as a float32 holds it.
        r = arcpy.Raster(self.netcdf("f4"), True)
        cells = np.asarray(arcpy.ia.AggregateMultidimensionalRaster(r, "StdTime", "MEAN", None, "ALL").read())
        expected = np.float32(np.mean(np.float32([0, 16 / 7, 32 / 7])))
        self.assertEqual(float(cells.ravel()[0]), float(expected))


if __name__ == "__main__":
    unittest.main()
