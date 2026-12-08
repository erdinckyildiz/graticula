"""ADR-326: an invented point-address layer and a locator built from it, for the probes and the conformance tests.

Every address here is made up: the streets, numbers and postcodes are invented and no point is anyone's home. Half of
them are Turkish (mahalle, ilce, il, with the letters that fold - I, i, s, g, u, o, c) and half English, so both
normalisations are exercised against one index.

    python -X utf8 locator-fixture.py <server> <user> <password> [--prefix ci]

Publishes hosted/<prefix>_addresses (a point layer), makes a locator from it through POST /content/locators, shares
the locator with everyone, and prints GRATICULA_TEST_LOCATOR=<id> and the locator's URL. Run twice, it reuses both.
Never prints a token.
"""
import argparse
import importlib.util
import os
import sys
import urllib.parse

here = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("seed", os.path.join(here, "..", "seed-conformance.py"))
seed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(seed)

# (house number, street, neighbourhood, district, city, postcode, unit, lon, lat)
TURKISH = [
    ("12", "Lale Sokak", "Gülbahçe Mahallesi", "Çankaya", "Ankara", "06550", None, 32.8541, 39.9101),
    ("14", "Lale Sokak", "Gülbahçe Mahallesi", "Çankaya", "Ankara", "06550", None, 32.8543, 39.9102),
    ("12/A", "Lale Sokak", "Gülbahçe Mahallesi", "Çankaya", "Ankara", "06550", None, 32.8542, 39.9100),
    ("3", "Işıklı Caddesi", "Gülbahçe Mahallesi", "Çankaya", "Ankara", "06550", None, 32.8561, 39.9123),
    ("5", "Işıklı Caddesi", "Gülbahçe Mahallesi", "Çankaya", "Ankara", "06550", "Daire 4", 32.8563, 39.9124),
    ("27", "Değirmen Sokak", "Yıldıztepe Mahallesi", "Keçiören", "Ankara", "06300", None, 32.8601, 39.9801),
    ("9", "Çınaraltı Bulvarı", "Yıldıztepe Mahallesi", "Keçiören", "Ankara", "06300", None, 32.8622, 39.9822),
    ("41", "Üzümlü Caddesi", "Söğütlü Mahallesi", "Kadıköy", "İstanbul", "34710", None, 29.0301, 40.9901),
    ("43", "Üzümlü Caddesi", "Söğütlü Mahallesi", "Kadıköy", "İstanbul", "34710", None, 29.0303, 40.9902),
    ("8", "Gökkuşağı Sokak", "Söğütlü Mahallesi", "Kadıköy", "İstanbul", "34710", None, 29.0321, 40.9921),
    ("16", "Lale Sokak", "Kuşdili Mahallesi", "Kadıköy", "İstanbul", "34714", None, 29.0341, 40.9941),
    ("2", "Ilgaz Sokak", "Kuşdili Mahallesi", "Kadıköy", "İstanbul", "34714", None, 29.0351, 40.9951),
    ("33", "Zeytinlik Caddesi", "Narlıdere Mahallesi", "Bornova", "İzmir", "35040", None, 27.2101, 38.4601),
    ("7", "Portakal Sokak", "Narlıdere Mahallesi", "Bornova", "İzmir", "35040", None, 27.2121, 38.4621),
]
ENGLISH = [
    ("221", "Maple Street", None, "Riverside", "Ashford Vale", "AV1 2BX", None, -1.5101, 52.4101),
    ("223", "Maple Street", None, "Riverside", "Ashford Vale", "AV1 2BX", None, -1.5103, 52.4102),
    ("10", "Fifth Avenue", None, "Riverside", "Ashford Vale", "AV1 3CD", None, -1.5121, 52.4121),
    ("10", "Fifth Avenue", None, "Riverside", "Ashford Vale", "AV1 3CD", "Unit 7", -1.5122, 52.4122),
    ("4", "Old Mill Road", None, "Hollowmere", "Ashford Vale", "AV2 1EF", None, -1.5301, 52.4301),
    ("18", "Old Mill Road", None, "Hollowmere", "Ashford Vale", "AV2 1EF", None, -1.5303, 52.4303),
    ("75", "Kingfisher Boulevard", None, "Hollowmere", "Ashford Vale", "AV2 4GH", None, -1.5321, 52.4321),
    ("1", "Saint Bride Lane", None, "Northgate", "Fenwick Cross", "FC9 8JK", None, -1.6101, 52.5101),
    ("3", "Saint Bride Lane", None, "Northgate", "Fenwick Cross", "FC9 8JK", None, -1.6103, 52.5102),
    ("60", "Harbour Drive", None, "Northgate", "Fenwick Cross", "FC9 7LM", None, -1.6121, 52.5121),
]

FIELDS = [
    {"name": "kapi_no", "type": "Text"},
    {"name": "sokak", "type": "Text"},
    {"name": "mahalle", "type": "Text"},
    {"name": "ilce", "type": "Text"},
    {"name": "il", "type": "Text"},
    {"name": "posta_kodu", "type": "Text"},
    {"name": "bagimsiz", "type": "Text"},
]

ROLES = {
    "houseNumber": "kapi_no", "street": "sokak", "neighborhood": "mahalle", "district": "ilce",
    "city": "il", "postal": "posta_kodu", "unit": "bagimsiz",
}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("url")
    parser.add_argument("user")
    parser.add_argument("password")
    parser.add_argument("--prefix", default="ci")
    args = parser.parse_args()

    server = seed.Server(args.url)
    server.wait()
    server.sign_in(args.user, args.password)

    name = f"{args.prefix}_addresses"
    address = f"hosted/{name}"
    seed.ensure_layer(server, server.layers(), name, "Point", FIELDS)
    features = [{
        "geometry": {"x": row[7], "y": row[8], "spatialReference": {"wkid": 4326}},
        "attributes": dict(zip(["kapi_no", "sokak", "mahalle", "ilce", "il", "posta_kodu", "bagimsiz"], row[:7])),
    } for row in TURKISH + ENGLISH]
    seed.ensure_features(server, address, name, features)
    layer = seed.index_of(server, address, name)

    title = f"{args.prefix} addresses locator"
    _, listed = server.call("GET", "/content/locators")
    locator = next((x for x in (listed or {}).get("locators", []) if x.get("title") == title), None)

    if locator is None:
        _, made = server.call("POST", "/content/locators", body={
            "title": title, "folder": "hosted", "service": name, "layer": layer, "fields": ROLES,
        })
        locator = made["locator"]
        print(f"  made locator {locator['id']}: {made.get('status')}", file=sys.stderr)

    server.call("POST", f"/sharing/rest/content/users/{urllib.parse.quote(args.user)}/items/{locator['id']}/share",
                form={"everyone": "true", "f": "json"})

    print(f"GRATICULA_TEST_LOCATOR={locator['id']}")
    print(f"GRATICULA_TEST_LOCATOR_LAYER={address}/{layer}")
    print(f"# {args.url.rstrip('/')}/rest/services/locators/{locator['id']}/GeocodeServer")


if __name__ == "__main__":
    main()
