"""One task of each module of the hosted tasks, through to its answer (ADR-376 condition 3).

A module imports what it needs inside its tasks, so importing the modules does not show a package that is not there. The
release rehearsal runs this file inside the image it has just built; on a developer's machine it is a test like the others."""
import glob
import json
import os
import shutil
import unittest

import numpy as np

import test_hosted as hosted
from grapy import _hosted

MODULES = {"features", "terrain", "rasters", "cubes", "forest", "grid", "spectral", "learning", "travel"}


class OneOfEachModule(hosted.Hosted):
    def bands(self, values, name):
        import rasterio
        from rasterio.transform import from_origin
        values = np.asarray(values)
        path = os.path.join(self.directory, name)
        with rasterio.open(path, "w", driver="GTiff", height=values.shape[1], width=values.shape[2], count=len(values),
                           dtype=values.dtype.name, crs="EPSG:32635", transform=from_origin(500000, 4540000, 30, 30)) as out:
            out.write(values)
        return path

    def test_this_file_knows_every_module(self):
        here = os.path.dirname(_hosted.__file__)
        self.assertEqual(MODULES, {os.path.basename(p)[len("_hosted_"):-3] for p in glob.glob(os.path.join(here, "_hosted_*.py"))})

    def test_features_a_high_corner_is_hot(self):
        points = [(29 + i * .01, 41 + j * .01) for i in range(8) for j in range(8)]
        rows = [{"v": 50 if i > 5 and j > 5 else 5} for i in range(8) for j in range(8)]
        result = self.run_task("feature", "FindHotSpots", {"analysisField": "v"}, {"analysisLayer": hosted.places(points, rows)})
        self.assertEqual(64, len(self.rows(result, "hotSpotsResultLayer")))

    def test_terrain_a_sink_is_filled(self):
        surface = np.full((9, 9), 10.0)
        surface[4, 4] = 1.0
        result = self.run_task("raster", "Fill", {}, {"inputSurfaceRaster": self.image(surface)})
        self.assertAlmostEqual(10.0, float(self.read(result, "outputRaster")[4, 4]), 4)

    def test_rasters_and_grid_points_become_cells(self):
        result = self.run_task("raster", "InterpolatePoints", {"interpolateField": "v", "optimizeFor": "SPEED"}, {
            "inputPointFeatures": hosted.places([(27 + i * .01, 41 + j * .01) for i in range(6) for j in range(6)],
                                                [{"v": i + j} for i in range(6) for j in range(6)])})
        self.assertTrue(result["rasters"])

    def test_cubes_the_middle_of_three_moments_is_no_anomaly(self):
        slices = []
        for n, value in enumerate((1.0, 2.0, 3.0)):
            file = self.bands(np.full((1, 6, 6), value, "float32"), f"slice{n}.tif")
            slices.append({"file": os.path.basename(file), "variable": "heat", "dimensions": {"StdTime": f"2026-0{n + 1}-01T00:00:00"}})
        listed = os.path.join(self.directory, "cube.json")
        with open(listed, "w", encoding="utf-8") as out:
            json.dump({"slices": slices}, out)
        os.replace(listed, os.path.join(self.directory, "inputs", "cube.slices.json"))
        result = _hosted.run(self.directory, "raster", "GenerateMultidimensionalAnomaly", {}, {"inputMultidimensionalRaster": "inputs/cube.slices.json"}, (), {})
        import rasterio
        made = result["rasters"]["outputMultidimensionalRaster"]["slices"]
        self.assertEqual([-1.0, 0.0, 1.0], [float(rasterio.open(os.path.join(self.directory, s["tiff"])).read(1)[0, 0]) for s in made])

    def test_forest_a_value_is_learned_from_an_image_and_its_plot_drawn(self):
        across = np.tile(np.arange(40, dtype="float32"), (40, 1))
        result = self.run_task("raster", "TrainRandomTreesRegressionModel", {"maxNumTrees": "20"}, {
            "inputRasters[0]": self.image(across, name="x.tif"), "inputTargetData": self.image(across * 2 + 1, name="y.tif")}, ("outputScatterPlotsName",))
        self.assertIn("outputRegressionDefinitionFile", result["outputs"])
        self.assertIn("outputScatterPlots", result["files"])

    def test_spectral_the_odd_cell_is_the_anomaly(self):
        random = np.random.default_rng(1)
        cube = random.normal(100, 1, (4, 20, 20)).astype("float32")
        cube[:, 3, 4] = (10, 300, 10, 300)
        result = self.run_task("raster", "DetectImageAnomalies", {}, {"inputRaster": self.bands(cube, "spectra.tif")})
        found = self.read(result, "outputRaster")
        self.assertEqual((3, 4), np.unravel_index(int(np.argmax(found.filled(0))), found.shape))

    def test_learning_chips_are_cut_and_a_model_trained_on_them(self):
        random = np.random.default_rng(1)
        classes = np.zeros((1, 128, 128), "uint8")
        classes[0, 32:96, 32:96] = 1
        image = np.repeat(classes * 150, 3, 0) + random.integers(0, 40, (3, 128, 128)).astype("uint8")
        sizes = json.dumps({"x": 64, "y": 64})
        cut = self.run_task("raster", "ExportTrainingDataforDeepLearning", {
            "tileSize": sizes, "strideSize": sizes, "metadataFormat": "Classified_Tiles"}, {
            "inputRaster": self.bands(image, "photo.tif"), "inputClassData": self.bands(classes, "classes.tif")})
        kept = os.path.join(self.directory, "kept.zip")
        os.replace(os.path.join(self.directory, cut["files"]["outLocation"]["file"]), kept)
        shutil.rmtree(os.path.join(self.directory, "training"))
        result = self.run_task("raster", "TrainDeepLearningModel", {"model_type": "UNET", "max_epochs": "1", "batch_size": "2"}, {"in_folder": kept})
        self.assertIn("out_item", result["files"])

    def test_travel_two_places_are_joined_by_a_line(self):
        result = self.run_task("feature", "ConnectOriginsToDestinations", {"measurementType": "StraightLine"}, {
            "originsLayer": hosted.places([(29, 41)], [{"a": 1}]), "destinationsLayer": hosted.places([(29.1, 41)], [{"b": 1}])})
        self.assertEqual(1, len(self.rows(result, "routesLayer")))


if __name__ == "__main__":
    unittest.main()
