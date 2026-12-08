"""ADR-326 condition 4: the ArcGIS API for Python against a point-address locator built from the organisation's own layer.

`get_geocoders(gis)` reads portals/self's helperServices.geocode; the locator locator-fixture.py made is found there by
its name, then `geocode`, `batch_geocode` and `reverse_geocode` are each run against it. Needs `pip install arcgis`
(measured with 2.4.x in D:\\temp\\arcgis-env):

    python -X utf8 python-locator.py <server> [<user> <password>] [--name "ci addresses locator"]

Prints what was found and answered; never a token.
"""
import sys
import warnings

warnings.filterwarnings("ignore")
import urllib3  # noqa: E402

urllib3.disable_warnings()

from arcgis.geocoding import Geocoder, batch_geocode, geocode, get_geocoders, reverse_geocode  # noqa: E402
from arcgis.geometry import Point  # noqa: E402
from arcgis.gis import GIS  # noqa: E402

args = [a for a in sys.argv[1:] if not a.startswith("--name=")]
name = next((a.split("=", 1)[1] for a in sys.argv[1:] if a.startswith("--name=")), "ci addresses locator")
server = args[0]
gis = GIS(server, args[1], args[2], verify_cert=False) if len(args) > 2 else GIS(server, verify_cert=False)
print("signed in as", gis.users.me.username if gis.users.me else None)

geocoders = get_geocoders(gis)
print("get_geocoders:", [(g.properties.get("serviceDescription", "")[:30], g.url) for g in geocoders])
geocoder = next((g for g in geocoders if "/rest/services/locators/" in g.url), None)
if geocoder is None:
    sys.exit("the portal names no locator built from a layer")

lp = geocoder.properties.locatorProperties
print("MaxBatchSize", lp.MaxBatchSize, "SuggestedBatchSize", lp.SuggestedBatchSize)

for text in ["Isikli Cad 5 Gulbahce Cankaya", "lale sk. no:12/a cankaya ankara", "221 Mapel St Ashford Vale",
             "10 5th Ave Riverside", "Uzumlu Cadesi 43 Kadikoy Istanbul"]:
    found = geocode(text, geocoder=geocoder, max_locations=2, out_fields="Addr_type,Match_addr")
    print("geocode:", repr(text), "->", [(c["address"], c["score"], c["attributes"]["Addr_type"]) for c in found])

found = geocode({"Address": "Değirmen Sok 27", "City": "Ankara"}, geocoder=geocoder, max_locations=1)
print("geocode (fields):", [(c["address"], c["score"]) for c in found])

addresses = [
    "Işıklı Caddesi 3, Çankaya",
    {"Address": "Old Mill Rd 18", "City": "Ashford Vale"},
    "Gokkusagi Sokak 8 Kadikoy",
    "nowhere at all qqq",
]
results = batch_geocode(addresses, geocoder=geocoder, out_sr=3857)
for result in results:
    a = result["attributes"]
    print("batch:", a["ResultID"], a["Status"], a["Score"], repr(result["address"]),
          "location" in result and round(result["location"]["x"]))

featureset = batch_geocode(addresses[:2], geocoder=geocoder, as_featureset=True)
print("batch as feature set:", len(featureset.features), featureset.spatial_reference)

reverse = reverse_geocode(Point({"x": 29.0303, "y": 40.9902, "spatialReference": {"wkid": 4326}}), geocoder=geocoder)
print("reverse_geocode:", reverse["address"].get("Match_addr"), reverse["address"].get("Addr_type"))
reverse = reverse_geocode([-1.5303, 52.4303], geocoder=geocoder, feature_types="PointAddress")
print("reverse_geocode PointAddress:", reverse["address"].get("Match_addr"))

direct = Geocoder(geocoder.url, gis)
print("Geocoder by url:", [(c["address"], c["score"]) for c in geocode("Harbour Dr 60", geocoder=direct, max_locations=1)])
