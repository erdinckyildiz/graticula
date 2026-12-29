"""The server's hosted analysis tasks (ADR-376), run as the server runs them: a directory, the parameters as they are sent,
the inputs as files. The numbers are ones the data was made to have."""
import json
import os
import shutil
import sys
import tempfile
import unittest

import numpy as np

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from grapy import _hosted  # noqa: E402

try:
    import rasterio
    from rasterio.transform import from_origin
except ImportError:
    rasterio = None

try:
    import h3
except ImportError:
    h3 = None


def places(points, rows):
    return {"type": "FeatureCollection", "features": [
        {"type": "Feature", "id": i + 1, "properties": row, "geometry": {"type": "Point", "coordinates": list(point)}}
        for i, (point, row) in enumerate(zip(points, rows))]}


class Hosted(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.directory, True)
        os.makedirs(os.path.join(self.directory, "inputs"))

    def run_task(self, service, name, parameters, inputs, wanted=()):
        sent = {}
        for key, value in inputs.items():
            file = "inputs/" + key.replace("[", "_").replace("]", "") + (os.path.splitext(value)[1] if isinstance(value, str) else ".geojson")
            if isinstance(value, str):
                shutil.copy(value, os.path.join(self.directory, file))
            else:
                with open(os.path.join(self.directory, file), "w", encoding="utf-8") as out:
                    json.dump(value, out)
            sent[key] = file
        return _hosted.run(self.directory, service, name, parameters, sent, wanted, {})

    def rows(self, result, name):
        with open(os.path.join(self.directory, result["layers"][name]["geojson"]), encoding="utf-8") as read:
            return [f["properties"] for f in json.load(read)["features"]]

    def image(self, values, cell=30.0, name="in.tif"):
        values = np.asarray(values, "float32")
        path = os.path.join(self.directory, name)
        with rasterio.open(path, "w", driver="GTiff", height=values.shape[0], width=values.shape[1], count=1, dtype="float32",
                           crs="EPSG:32635", transform=from_origin(500000, 4540000, cell, cell)) as out:
            out.write(values, 1)
        return path

    def read(self, result, name):
        with rasterio.open(os.path.join(self.directory, result["rasters"][name]["tiff"])) as made:
            return made.read(1, masked=True)


class Features(Hosted):
    def test_a_high_corner_is_a_hot_spot_and_a_low_one_a_cold_spot(self):
        points = [(29 + i * .002, 41 + j * .002) for i in range(12) for j in range(12)]
        rows = [{"v": 100.0 if i < 4 and j < 4 else 1.0 if i > 7 and j > 7 else 50.0 + (i * 7 + j * 3) % 5} for i in range(12) for j in range(12)]
        result = self.run_task("feature", "FindHotSpots", {"analysisField": "v"}, {"analysisLayer": places(points, rows)})
        found = self.rows(result, "hotSpotsResultLayer")
        bins = [next(v for k, v in row.items() if k.lower() == "gi_bin") for row in found]
        self.assertEqual(144, len(bins))
        self.assertEqual(3, bins[0])
        self.assertEqual(-3, bins[-1])

    def test_the_nearest_is_the_nearest(self):
        result = self.run_task("feature", "FindNearest", {"measurementType": "StraightLine", "maxCount": "1"}, {
            "analysisLayer": places([(29, 41)], [{"a": 1}]), "nearLayer": places([(29.1, 41), (29.01, 41)], [{"b": "far"}, {"b": "near"}])})
        [row] = self.rows(result, "nearestLayer")
        self.assertEqual("near", row["b"])

    @unittest.skipIf(h3 is None, "h3 is not installed")
    def test_h3_hexagons_are_h3s_own(self):
        area = {"type": "FeatureCollection", "features": [{"type": "Feature", "id": 1, "properties": {}, "geometry": {
            "type": "Polygon", "coordinates": [[[29, 41], [29.1, 41], [29.1, 41.1], [29, 41.1], [29, 41]]]}}]}
        result = self.run_task("feature", "GenerateTessellations", {"binType": "H3", "h3Resolution": "6"}, {"extentLayer": area})
        names = [str(v) for row in self.rows(result, "tessellationLayer") for v in row.values() if isinstance(v, str)]
        self.assertTrue(names)
        self.assertTrue(all(h3.is_valid_cell(n) and h3.get_resolution(n) == 6 for n in names))

    def test_a_missing_layer_is_refused_in_a_sentence(self):
        with self.assertRaises(_hosted.Refused) as said:
            self.run_task("feature", "FindHotSpots", {}, {})
        self.assertIn("analysisLayer", str(said.exception))


@unittest.skipIf(rasterio is None, "rasterio is not installed")
class Rasters(Hosted):
    def test_a_sink_is_filled_to_its_rim(self):
        surface = np.full((9, 9), 10.0)
        surface[4, 4] = 1.0
        result = self.run_task("raster", "Fill", {}, {"inputSurfaceRaster": self.image(surface)})
        self.assertAlmostEqual(10.0, float(self.read(result, "outputRaster")[4, 4]), 4)

    def test_a_field_is_written_from_the_images_own_record(self):
        rows = os.path.join(self.directory, "rows.json")
        with open(rows, "w", encoding="utf-8") as out:
            json.dump([{"Name": "a", "ZOrder": 2}, {"Name": "b", "ZOrder": 5}], out)
        number = self.run_task("raster", "CalculateImageServiceField", {"field": "ZOrder", "expression": "$feature.ZOrder * 10"}, {"rows": rows})
        self.assertEqual([20, 50], number["outputs"]["values"])

    def test_a_date_goes_back_as_its_moment(self):
        rows = os.path.join(self.directory, "rows.json")
        with open(rows, "w", encoding="utf-8") as out:
            json.dump([{"Name": "a"}], out)
        dated = self.run_task("raster", "CalculateImageServiceField", {"field": "AcquisitionDate", "expression": "Date(2024, 0, 1)"}, {"rows": rows})
        self.assertEqual([1704067200000.0], dated["outputs"]["values"])


if __name__ == "__main__":
    unittest.main()
