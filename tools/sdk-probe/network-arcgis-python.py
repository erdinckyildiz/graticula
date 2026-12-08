"""ADR-322 condition 6: the ArcGIS API for Python's arcgis.network against an NAServer this server publishes.

Signs in with a password, finds the route, service-area and closest-facility layers the portal names in helperServices,
and solves each through RouteLayer.solve, ServiceAreaLayer.solve_service_area and ClosestFacilityLayer.solve_closest_facility.
Prints what came back, never a token.

    GRATICULA_PASSWORD=... python network-arcgis-python.py https://<server> <user> [x y step]

Run in the environment that has the `arcgis` package (D:/temp/arcgis-env on the owner's machine).
"""
import json
import os
import sys

from arcgis.gis import GIS
from arcgis.network import ClosestFacilityLayer, RouteLayer, ServiceAreaLayer

root, user = sys.argv[1], sys.argv[2]
x, y, step = (float(v) for v in (sys.argv[3:6] if len(sys.argv) >= 6 else (32.85, 39.92, 0.001)))
gis = GIS(root, user, os.environ["GRATICULA_PASSWORD"], verify_cert=False)
helpers = gis.properties.helperServices
urls = {k: helpers[k]["url"] for k in ("route", "serviceArea", "closestFacility") if k in helpers}
print("helperServices:", json.dumps(urls))


def points(*coords):
    return {"features": [{"geometry": {"x": px, "y": py, "spatialReference": {"wkid": 4326}}, "attributes": {"Name": name}}
                         for px, py, name in coords],
            "spatialReference": {"wkid": 4326}}


route = RouteLayer(urls["route"], gis=gis).solve(
    stops=points((x, y, "Depot"), (x + 2 * step, y + 2 * step, "Clinic")),
    return_directions=True, directions_language="tr", out_sr=4326)
drawn = route["routes"]["features"][0]
print("route:", drawn["attributes"]["Name"], round(drawn["attributes"]["Total_Kilometers"], 4), "km,",
      [f["attributes"]["text"] for f in route["directions"][0]["features"]])

area = ServiceAreaLayer(urls["serviceArea"], gis=gis).solve_service_area(
    facilities=points((x + step, y + step, "Station")), default_breaks=[0.2, 0.4], out_sr=4326)
print("serviceArea:", [(f["attributes"]["Name"], f["attributes"]["FromBreak"], f["attributes"]["ToBreak"])
                       for f in area["saPolygons"]["features"]], "messages:", area.get("messages"))

closest = ClosestFacilityLayer(urls["closestFacility"], gis=gis).solve_closest_facility(
    incidents=points((x + 1.5 * step, y + 2 * step, "Caller")),
    facilities=points((x, y, "Southwest"), (x + 2 * step, y + 2 * step, "Northeast")),
    return_cf_routes=True, default_target_facility_count=1, out_sr=4326)
print("closestFacility:", [(f["attributes"]["FacilityID"], f["attributes"]["FacilityRank"], round(f["attributes"]["Total_Kilometers"], 4))
                           for f in closest["routes"]["features"]])
