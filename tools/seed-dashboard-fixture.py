"""Seeds a fixture server with what Studio's dashboard runtime and designer need to be looked at (ADR-320).

Two hosted point layers (park inspections, depot deliveries), a web map of the first, and two dashboards built from
this project's own fixtures in tests/studio-js/fixtures — the current family with every widget type the runtime draws,
and a classic one — with their placeholder item ids replaced by the ones made here. Everything is shared with
everyone so that the pages can also be opened signed out.

    python tools/seed-dashboard-fixture.py --url=https://127.0.0.1:18651 --name=ci --password=...

Prints the addresses to open. Run it again and it makes a second set rather than reusing the first.
"""

import argparse
import json
import os
import random
import ssl
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURES = os.path.join(HERE, "..", "tests", "studio-js", "fixtures")


class Server:
    def __init__(self, url):
        self.url = url.rstrip("/")
        self.opener = urllib.request.build_opener(urllib.request.HTTPSHandler(context=ssl._create_unverified_context()))
        self.token = None

    def call(self, method, path, body=None, form=None, expect=(200, 201)):
        data, headers = None, {}
        if body is not None:
            data, headers["Content-Type"] = json.dumps(body).encode(), "application/json"
        elif form is not None:
            data, headers["Content-Type"] = urllib.parse.urlencode(form).encode(), "application/x-www-form-urlencoded"
        if self.token:
            headers["Authorization"] = "Bearer " + self.token
        request = urllib.request.Request(self.url + path, data=data, headers=headers, method=method)
        try:
            with self.opener.open(request, timeout=60) as response:
                raw, status = response.read().decode("utf-8", "replace"), response.status
        except urllib.error.HTTPError as failure:
            raw, status = failure.read().decode("utf-8", "replace"), failure.code
        try:
            parsed = json.loads(raw) if raw else None
        except json.JSONDecodeError:
            parsed = raw
        if expect and status not in expect:
            raise SystemExit(f"{method} {path} answered {status}:\n{raw[:600]}")
        if isinstance(parsed, dict) and parsed.get("error") and expect:
            raise SystemExit(f"{method} {path} refused:\n{raw[:600]}")
        return parsed


def layer(server, name, fields, features):
    """A hosted point layer in WGS84 with features; answers (service address, layer index, item id)."""
    server.call("POST", "/admin/hosted/define", body={"name": name, "geometryType": "Point", "fields": fields, "sharing": "public", "srid": 4326})
    address = f"hosted/{name}"
    service = server.call("GET", f"/rest/services/{address}/FeatureServer?f=json")
    index = next(l["id"] for l in service["layers"] if l["name"] == name)
    result = server.call("POST", f"/rest/services/{address}/FeatureServer/{index}/addFeatures",
                         form={"features": json.dumps(features), "f": "json"})
    failed = [r for r in result.get("addResults", []) if not r.get("success")]
    if failed or len(result.get("addResults", [])) != len(features):
        raise SystemExit(f"addFeatures on {address} failed: {json.dumps(result)[:400]}")
    server.call("POST", f"/admin/layers/{urllib.parse.quote(name)}/refresh", expect=(200, 202, 204))
    item = None
    for _ in range(30):
        found = server.call("GET", "/sharing/rest/search?" + urllib.parse.urlencode({"q": f'type:"Feature Service" {name}', "num": 50, "f": "json"}))
        item = next((r for r in found.get("results", []) if (r.get("url") or "").rstrip("/").endswith(f"{address}/FeatureServer")), None)
        if item:
            break
        time.sleep(1)
    if not item:
        raise SystemExit(f"No portal item was found for {address}.")
    return address, index, item["id"]


def add_item(server, user, kind, title, text, keywords):
    made = server.call("POST", f"/sharing/rest/content/users/{user}/addItem",
                       form={"f": "json", "type": kind, "title": title, "text": json.dumps(text), "typeKeywords": keywords})
    server.call("POST", f"/sharing/rest/content/users/{user}/items/{made['id']}/share",
                form={"f": "json", "everyone": "true", "org": "true"}, expect=(200, 201, 400, 404))
    return made["id"]


def replace(node, mapping):
    if isinstance(node, dict):
        return {k: replace(v, mapping) for k, v in node.items()}
    if isinstance(node, list):
        return [replace(v, mapping) for v in node]
    if isinstance(node, str) and node in mapping:
        return mapping[node]
    return node


def main():
    args = argparse.ArgumentParser()
    args.add_argument("--url", required=True)
    args.add_argument("--name", required=True)
    args.add_argument("--password", required=True)
    opts = args.parse_args()

    server = Server(opts.url)
    server.token = server.call("POST", "/rest/auth/login", body={"name": opts.name, "password": opts.password})["token"]
    suffix = time.strftime("%H%M%S")
    rnd = random.Random(2026)

    kinds, statuses, crews = ["bench", "lamp", "fountain", "playground"], ["open", "closed", "held"], ["North crew", "South crew", "Night crew"]
    now = int(time.time() * 1000)
    inspections = [{
        "geometry": {"x": 32.80 + rnd.random() * 0.12, "y": 39.88 + rnd.random() * 0.08, "spatialReference": {"wkid": 4326}},
        "attributes": {"kind": rnd.choice(kinds), "status": rnd.choice(statuses), "crew": rnd.choice(crews),
                       "cost": round(rnd.random() * 480 + 20, 2), "score": rnd.randint(1, 10), "inspected": now - rnd.randint(0, 60) * 86400000},
    } for _ in range(48)]
    insp_address, insp_index, insp_item = layer(server, f"dash_inspections_{suffix}", [
        {"name": "kind", "type": "Text"}, {"name": "status", "type": "Text"}, {"name": "crew", "type": "Text"},
        {"name": "cost", "type": "Double"}, {"name": "score", "type": "Integer"}, {"name": "inspected", "type": "Date"}], inspections)

    stock = [{
        "geometry": {"x": 28.9 + rnd.random() * 0.2, "y": 41.0 + rnd.random() * 0.1, "spatialReference": {"wkid": 4326}},
        "attributes": {"depot": rnd.choice(["North", "East", "West"]), "store": rnd.choice(["North", "East", "West", "Harbour"]),
                       "kind": rnd.choice(["frozen", "dry", "fresh"]), "pallets": rnd.randint(1, 40), "delivered": now - rnd.randint(0, 40) * 86400000},
    } for _ in range(30)]
    stock_address, stock_index, stock_item = layer(server, f"dash_stock_{suffix}", [
        {"name": "depot", "type": "Text"}, {"name": "store", "type": "Text"}, {"name": "kind", "type": "Text"},
        {"name": "pallets", "type": "Integer"}, {"name": "delivered", "type": "Date"}], stock)

    base = f"{opts.url}/rest/services"
    webmap = {
        "version": "2.31", "authoringApp": "Graticula seed", "spatialReference": {"wkid": 102100, "latestWkid": 3857},
        "baseMap": {"title": "OpenStreetMap", "baseMapLayers": [{"id": "osm", "layerType": "OpenStreetMap", "title": "OpenStreetMap", "visibility": True, "opacity": 1}]},
        "operationalLayers": [{
            "id": "insp-layer", "title": "Inspections", "layerType": "ArcGISFeatureLayer", "visibility": True, "opacity": 1,
            "url": f"{base}/{insp_address}/FeatureServer/{insp_index}", "itemId": insp_item,
            "layerDefinition": {"drawingInfo": {"renderer": {"type": "uniqueValue", "field1": "status", "uniqueValueInfos": [
                {"value": "open", "label": "Open", "symbol": {"type": "esriSMS", "style": "esriSMSCircle", "size": 9, "color": [184, 66, 46, 255], "outline": {"color": [255, 255, 255, 255], "width": 1}}},
                {"value": "closed", "label": "Closed", "symbol": {"type": "esriSMS", "style": "esriSMSCircle", "size": 9, "color": [47, 122, 85, 255], "outline": {"color": [255, 255, 255, 255], "width": 1}}},
                {"value": "held", "label": "Held", "symbol": {"type": "esriSMS", "style": "esriSMSCircle", "size": 9, "color": [146, 98, 13, 255], "outline": {"color": [255, 255, 255, 255], "width": 1}}}]}}},
        }, {
            "id": "stores", "title": "Deliveries", "layerType": "ArcGISFeatureLayer", "visibility": True, "opacity": 1,
            "url": f"{base}/{stock_address}/FeatureServer/{stock_index}", "itemId": stock_item,
        }],
    }
    webmap_item = add_item(server, opts.name, "Web Map", f"Dashboard fixture map {suffix}", webmap, "ArcGIS Online,Explorer Web Map,Map,Online Map,Web Map")

    current = json.load(open(os.path.join(FIXTURES, "dashboard-current.json"), encoding="utf-8"))
    current = replace(current, {"11111111111111111111111111111111": insp_item, "22222222222222222222222222222222": webmap_item})
    for widget in current["desktopView"]["widgets"] + current["desktopView"]["header"]["selectors"]:
        for ds in widget.get("datasets", []):
            if ds.get("dataSource", {}).get("type") == "itemDataSource":
                ds["dataSource"]["layerId"] = insp_index
    current_item = add_item(server, opts.name, "Dashboard", f"Park inspections {suffix}", current, "Dashboard,Operations Dashboard,ArcGIS Dashboards")

    classic = json.load(open(os.path.join(FIXTURES, "dashboard-classic.json"), encoding="utf-8"))
    classic = replace(classic, {"33333333333333333333333333333333": stock_item, "44444444444444444444444444444444": stock_item, "55555555555555555555555555555555": webmap_item})

    def relayer(node):
        if isinstance(node, dict):
            if node.get("type") in ("itemDataSource", "featureServiceDataSource"):
                node["layerId"] = stock_index
            for v in node.values():
                relayer(v)
        elif isinstance(node, list):
            for v in node:
                relayer(v)
    relayer(classic)
    classic_item = add_item(server, opts.name, "Dashboard", f"Depot stock (classic) {suffix}", classic, "Dashboard,Operations Dashboard")

    print(json.dumps({
        "current": f"{opts.url}/studio/dashboard.html?id={current_item}",
        "current_edit": f"{opts.url}/studio/dashboard.html?id={current_item}#mode=edit",
        "classic": f"{opts.url}/studio/dashboard.html?id={classic_item}",
        "item_page": f"{opts.url}/studio/item/{current_item}",
        "arcgis_address": f"{opts.url}/apps/dashboards/{current_item}",
        "webmap": webmap_item, "inspections_item": insp_item, "stock_item": stock_item,
    }, indent=1))


if __name__ == "__main__":
    sys.exit(main())
