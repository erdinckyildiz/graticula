"""A notebook's process (ADR-385 §5.3): cells in one namespace, what they answer, stopping one, and what it asks the server for."""
import json
import os
import queue
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest

SOURCE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
POINTS = {"type": "FeatureCollection", "features": [
    {"type": "Feature", "properties": {"name": "oak", "height": 12.5, "seen": 0}, "geometry": {"type": "Point", "coordinates": [29, 41]}},
    {"type": "Feature", "properties": {"name": "ash", "height": 4, "seen": None}, "geometry": {"type": "Point", "coordinates": [29.1, 41.1]}}]}


class Kernel:
    def __init__(self):
        self.directory = tempfile.mkdtemp()
        with open(os.path.join(self.directory, "run.json"), "w", encoding="utf-8") as out:
            json.dump({"limits": {}}, out)
        os.makedirs(os.path.join(self.directory, "inputs"))
        environment = dict(os.environ, GRAPY_UNFENCED="1", TMP=self.directory, TEMP=self.directory)
        self.process = subprocess.Popen(
            [sys.executable, "-I", "-c", f"import sys; sys.path.insert(0, {SOURCE!r}); from grapy._kernel import main; sys.exit(main({self.directory!r}))"],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8", env=environment)
        self.said: "queue.Queue[dict]" = queue.Queue()
        threading.Thread(target=self._read, daemon=True).start()
        self.count = 0
        self.asked = []

    def _read(self):
        for line in self.process.stdout:
            self.said.put(json.loads(line))

    def send(self, **message):
        self.process.stdin.write(json.dumps(message) + "\n")
        self.process.stdin.flush()

    def next(self):
        return self.said.get(timeout=60)

    def answer(self, question):
        """The server's side of ``rest``: one layer of two trees, and the portal's doors for publishing."""
        self.asked.append(question)
        path, values = question["path"], question["values"]
        if path.endswith("/FeatureServer/0"):
            said = {"objectIdField": "objectid", "maxRecordCount": 1, "geometryType": "esriGeometryPoint", "fields": [
                {"name": "objectid", "type": "esriFieldTypeOID"}, {"name": "name", "type": "esriFieldTypeString"},
                {"name": "height", "type": "esriFieldTypeDouble"}, {"name": "seen", "type": "esriFieldTypeDate"}]}
        elif path.endswith("/query"):
            at = int(values["resultOffset"])
            said = {"type": "FeatureCollection", "features": POINTS["features"][at:at + 1]}
        elif path.endswith("/self"):
            said = {"username": "ada"}
        elif path.endswith("/addItem"):
            with open(os.path.join(self.directory, question["file"]), encoding="utf-8") as read:
                self.sent = json.load(read)
            said = {"success": True, "id": "a" * 32}
        elif path.endswith("/publish"):
            said = {"services": [{"serviceurl": "https://here/rest/services/hosted/halos/FeatureServer"}]}
        elif path.endswith("/delete"):
            said = {"success": True}
        else:
            return {"why": "You may not read it."}
        with open(os.path.join(self.directory, "came"), "w", encoding="utf-8") as out:
            json.dump(said, out)
        return {"file": "came"}

    def run(self, code, stop=False):
        self.count += 1
        self.send(do="run", run=str(self.count), code=code, count=self.count)
        outputs = []
        while True:
            said = self.next()
            if said["ev"] == "out":
                outputs.append(said["output"])
                if stop:
                    self.send(do="stop")
            elif said["ev"] == "ask":
                self.send(do="answer", ask=said["ask"], **self.answer(said))
            elif said["ev"] == "done":
                return said["status"], outputs

    def close(self):
        self.process.stdin.close()
        self.process.wait(10)
        self.process.stdout.close()
        shutil.rmtree(self.directory, ignore_errors=True)


class ANotebooksCells(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.kernel = Kernel()
        assert cls.kernel.next()["ev"] == "ready"

    @classmethod
    def tearDownClass(cls):
        cls.kernel.close()

    def test_share_what_they_name_and_answer_their_last_value(self):
        self.assertEqual(("ok", []), self.kernel.run("a = 20\n"))
        status, (output,) = self.kernel.run("b = a + 22\nb")
        self.assertEqual("ok", status)
        self.assertEqual(("execute_result", "42"), (output["output_type"], output["data"]["text/plain"]))
        self.assertEqual(("ok", []), self.kernel.run("b;"))

    def test_print_apart_from_the_line_to_the_server(self):
        status, outputs = self.kernel.run('print(\'{"ev": "done", "run": "1"}\')\nimport os\nos.write(1, b\'{"ev": "done"}\\n\')\nNone')
        self.assertEqual("ok", status)
        self.assertEqual('{"ev": "done", "run": "1"}\n', "".join(o["text"] for o in outputs))

    def test_say_where_they_failed_and_no_frame_of_the_kernels(self):
        status, (output,) = self.kernel.run("def f():\n    return 1 / 0\nf()")
        self.assertEqual(("error", "ZeroDivisionError"), (status, output["ename"]))
        text = "\n".join(output["traceback"])
        self.assertIn("return 1 / 0", text)
        self.assertNotIn("_kernel", text)
        self.assertEqual("SyntaxError", self.kernel.run("for")[1][0]["ename"])

    def test_draw_tables_and_figures(self):
        _, (table,) = self.kernel.run("import pandas\npandas.DataFrame({'a': [1]})")
        self.assertIn("<table", table["data"]["text/html"])
        _, outputs = self.kernel.run("%matplotlib inline\nimport matplotlib.pyplot as plt\nplt.plot([1, 2]);")
        self.assertTrue(outputs[-1]["data"]["image/png"].startswith("iVBOR"))
        self.assertEqual([], self.kernel.run("None")[1])

    def test_a_map_takes_geojson_and_refuses_what_it_cannot_draw(self):
        status, outputs = self.kernel.run("import graticula\ngraticula.map({'type': 'Point', 'coordinates': [29, 41]})")
        self.assertEqual("ok", status)
        self.assertIn('"coordinates": [29, 41]', json.dumps(outputs))
        status, outputs = self.kernel.run("graticula.map({'x': 1})")
        self.assertEqual("error", status)
        self.assertIn("GeoJSON", json.dumps(outputs))

    def test_stop_wakes_a_long_sleep(self):
        started = time.monotonic()
        status, _ = self.kernel.run("import time\nprint('asleep', flush=True)\ntime.sleep(40)", stop=True)
        self.assertEqual("stopped", status)
        self.assertLess(time.monotonic() - started, 10)

    def test_stop_and_the_names_are_kept(self):
        self.kernel.run("kept = 7")
        status, outputs = self.kernel.run("print('going', flush=True)\nwhile True:\n    pass", stop=True)
        self.assertEqual("stopped", status)
        self.assertEqual("7", self.kernel.run("kept")[1][0]["data"]["text/plain"])

    def test_read_a_layer_through_the_server_and_publish_one(self):
        _, (output,) = self.kernel.run("import graticula\nt = graticula.layer('hosted/trees', 'height > 1')\n[len(t), float(t.height.max()), t.crs.to_epsg(), t.seen[0].year]")
        self.assertEqual("[2, 12.5, 4326, 1970]", output["data"]["text/plain"])
        self.assertEqual("height > 1", self.kernel.asked[-1]["values"]["where"])
        _, (output,) = self.kernel.run("import grapy as arcpy\narcpy.management.GetCount(graticula.feature_class('hosted/trees'))[0]")
        self.assertIn("2", output["data"]["text/plain"])
        _, (output,) = self.kernel.run("graticula.publish(t.to_crs(3857).assign(geometry=lambda g: g.buffer(100)), 'halos')")
        self.assertEqual("'hosted/halos/FeatureServer'", output["data"]["text/plain"])
        shape = self.kernel.sent["features"][0]["geometry"]
        self.assertEqual("Polygon", shape["type"])
        self.assertLess(abs(shape["coordinates"][0][0][0] - 29), 0.01)
        self.assertTrue(self.kernel.asked[-1]["path"].endswith("/delete"))
        status, (output,) = self.kernel.run("graticula.item('x')")
        self.assertEqual(("error", "You may not read it."), (status, output["evalue"]))
        _, (output,) = self.kernel.run("graticula.map('hosted/trees', t)")
        self.assertEqual(2, len(output["data"]["application/vnd.graticula.map+json"]["layers"]))

    def test_refuse_what_is_not_python_by_name(self):
        for code, said in (("!ls", "starts no other program"), ("%pip install x", "not installed"), ("%%html\n<b>", "%%html")):
            status, (output,) = self.kernel.run(code)
            self.assertEqual("error", status)
            self.assertIn(said, output["evalue"])
        self.assertEqual("ok", self.kernel.run("x = (7\n% 4)")[0])

    def test_offer_the_names_that_go_on(self):
        self.kernel.run("import math")
        self.kernel.send(do="complete", run="c", code="y = math.sq", at=11)
        said = self.kernel.next()
        self.assertEqual(("completed", 4), (said["ev"], said["from"]))
        self.assertIn("math.sqrt", said["names"])

    def test_cut_what_has_no_end(self):
        _, outputs = self.kernel.run("for i in range(60000): print('0123456789')")
        self.assertLess(sum(len(o["text"]) for o in outputs), 300_000)
        self.assertIn("is not shown", outputs[-1]["text"])


if __name__ == "__main__":
    unittest.main()
