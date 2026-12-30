"""A registered raster function's process — ADR-395."""
import json
import os
import struct
import subprocess
import sys
import tempfile
import textwrap
import unittest

import numpy as np

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

STEEP = """
import numpy as np
print("a library that prints")
class Steep():
    def __init__(self):
        self.name = "Steep"; self.description = "Difference across a cell, times a factor"
    def getParameterInfo(self):
        return [{'name': 'raster', 'dataType': 'raster', 'value': None, 'required': True},
                {'name': 'zScale', 'dataType': 'numeric', 'value': 2, 'required': False, 'displayName': 'Scale'},
                {'name': 'kind', 'dataType': 'string', 'value': 'x', 'domain': ('x', 'y')}]
    def getConfiguration(self, **scalars):
        self.z = scalars['zscale']
        return {'padding': 1, 'inheritProperties': 4 | 8, 'invalidateProperties': 2, 'inputMask': True}
    def updateRasterInfo(self, **kwargs):
        kwargs['output_info'].update(pixelType='f4', bandCount=1, statistics=({'minimum': 0, 'maximum': 9.5},))
        return kwargs
    def updatePixels(self, tlc, shape, props, **pixelBlocks):
        v = np.array(pixelBlocks['raster_pixels'], dtype='f4')[0]; m = pixelBlocks['raster_mask'][0]
        pixelBlocks['output_pixels'] = ((v[1:-1, 2:] - v[1:-1, :-2]) * self.z).astype(props['pixelType']).reshape(shape)
        pixelBlocks['output_mask'] = (m[1:-1, 2:] & m[1:-1, :-2]).astype('u1').reshape(shape)
        return pixelBlocks
"""


class Process:
    def __init__(self, source, module="Steep"):
        self.dir = tempfile.TemporaryDirectory()
        with open(os.path.join(self.dir.name, module + ".py"), "w", encoding="utf-8") as f:
            f.write(textwrap.dedent(source))
        with open(os.path.join(self.dir.name, "run.json"), "w", encoding="utf-8") as f:
            json.dump({"module": module, "limits": {}}, f)
        self.p = subprocess.Popen([sys.executable, "-I", "-c", f"import sys; sys.path.insert(0, {HERE!r}); from grapy._rasterfn import main; sys.exit(main({self.dir.name!r}))"],
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env={**os.environ, "GRAPY_UNFENCED": "1"})

    def ask(self, do, arrays=(), **rest):
        arrays = [np.ascontiguousarray(a, dtype="<f8") for a in arrays]
        head = json.dumps({"do": do, "sizes": [a.nbytes for a in arrays], **rest}).encode()
        self.p.stdin.write(struct.pack(">I", len(head)) + head + b"".join(a.tobytes() for a in arrays))
        self.p.stdin.flush()
        said = json.loads(self.p.stdout.read(struct.unpack(">I", self.p.stdout.read(4))[0]))
        return (said, np.frombuffer(self.p.stdout.read(said["size"]), dtype="<f8")) if "size" in said else said

    def close(self):
        self.p.stdin.close()
        self.p.wait(20)
        self.p.stdout.close()
        self.p.stderr.close()
        self.dir.cleanup()


def raster(name="raster", bands=1, kind="i2", nodata=0, many=False):
    return {"name": name, "bandCount": bands, "pixelType": kind, "noData": [nodata] * bands, "statistics": [None] * bands, "many": many}


def place(w, h, margins=(0, 0, 0, 0)):
    return {"extent": [0, 0, w * 10, h * 10], "cellWidth": 10, "cellHeight": 10, "srid": 3857, "width": w, "height": h, "margins": list(margins)}


class TheProcess(unittest.TestCase):
    def run_one(self, source, module="Steep"):
        p = Process(source, module)
        self.addCleanup(p.close)
        return p

    def test_it_describes_configures_and_computes_with_margins_and_absent_cells(self):
        p = self.run_one(STEEP)
        d = p.ask("describe")["ok"]
        self.assertEqual([x["name"] for x in d["parameters"]], ["raster", "zScale", "kind"])
        self.assertEqual((d["parameters"][1]["value"], d["parameters"][2]["domain"]), (2, ["x", "y"]))
        args = {"zScale": 3}
        self.assertEqual(p.ask("configure", args=args), {"ok": {"padding": 1}})
        info = p.ask("info", args=args, inputs=[raster()], place=place(1, 1))["ok"]
        self.assertEqual((info["bands"], info["pixelType"], info["statistics"]), (1, "f4", [[0.0, 9.5]]))

        # A window of 3 by 2 with a margin on the right only: the left column has nothing beside it.
        window = np.arange(1, 9, dtype="f8").reshape(2, 4, 1)
        window[1, 1, 0] = np.nan
        said, got = p.ask("pixels", [window], args=args, inputs=[raster()], place=place(3, 2, (0, 0, 1, 0)))
        got = got.reshape(2, 3)
        self.assertTrue(np.isnan(got[:, 0]).all())
        self.assertEqual(got[0, 1:].tolist(), [6, 6])
        self.assertTrue(np.isnan(got[1, 2]))

    def test_several_rasters_and_a_composite_reach_a_function_and_no_mask_keeps_gaps(self):
        p = self.run_one("""
            import numpy as np
            class Total:
                def getParameterInfo(self):
                    return [{'name': 'rasters', 'dataType': 'rasters', 'value': None, 'required': True}]
                def getConfiguration(self, **s):
                    return {'compositeRasters': True, 'inheritProperties': 4 | 8}
                def updateRasterInfo(self, **k):
                    assert isinstance(k['rasters_info'], tuple) and k['composite_info']['bandCount'] == 3
                    k['output_info']['pixelType'] = 'f4'; k['output_info']['bandCount'] = 1
                    return k
                def updatePixels(self, tlc, shape, props, **b):
                    assert not any(k.endswith('_mask') for k in b)
                    assert [a.shape[0] for a in b['rasters_pixels']] == [2, 1]
                    b['output_pixels'] = b['composite_pixels'].astype('f4').sum(axis=0)
                    return b
        """, "Total")
        inputs = [raster("rasters", 2, "u1", None, True), raster("rasters", 1, "u1", 9, True)]
        a, b = np.ones((2, 2, 2)), np.array([[1.0, 9.0], [2.0, 3.0]]).reshape(2, 2, 1)
        _, got = p.ask("pixels", [a, b], args={}, inputs=inputs, place=place(2, 2))
        self.assertEqual(np.nan_to_num(got, nan=-1).tolist(), [3, -1, 4, 5])

    def test_what_is_wrong_is_said_with_the_line_of_the_functions_own_file(self):
        p = self.run_one(STEEP.replace("[1:-1, 2:] - v[1:-1, :-2]) * self.z", "[:, :] - v[:, :]) * self.z").replace(".reshape(shape)", ""))
        said = p.ask("pixels", [np.ones((2, 2, 1))], args={"zScale": 1}, inputs=[raster()], place=place(2, 2))
        self.assertIn("output_pixels of shape (4, 4), and was asked for (1, 2, 2). The padding of 1 is cut", said["why"])
        said = p.ask("configure", args={})
        self.assertRegex(said["why"], r"KeyError: 'zscale' \(line \d+ of Steep.py, in getConfiguration\)")
        self.assertEqual(p.ask("configure", args={"zScale": 1}), {"ok": {"padding": 1}})

        self.assertIn("no class named Steep", self.run_one("x = 1").ask("describe")["why"])
        self.assertRegex(self.run_one("def (").ask("describe")["why"], r"SyntaxError: .*line 1 of Steep.py")
        self.assertIn("raster or rasters", self.run_one(STEEP.replace("'dataType': 'raster'", "'dataType': 'numeric'")).ask("describe")["why"])


if __name__ == "__main__":
    unittest.main()
