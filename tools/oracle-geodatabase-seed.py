"""An SDE schema in an Oracle test database, for the tests that read an enterprise geodatabase's classes (ADR-389).

An imitation, made of the names Esri's public documentation gives and nothing else: a table registry, the spatial
reference register, the item tables, and an ST_GEOMETRY type with the documented SQL functions, here a wrapper over Oracle's
own SDO_GEOMETRY. What the tests hold is the statements this server writes and what it makes of the answers, not Esri's
library.

Usage, with the locator of the schema the tests use and the password of SYSTEM in the same database:
    GRATICULA_TEST_ORACLE='oracle:{...}' GRATICULA_TEST_ORACLE_SYSTEM=... python tools/oracle-geodatabase-seed.py
Needs python-oracledb. Makes the SDE user where there is none, and stops where there is one it did not make: a real
geodatabase is never written to.
"""
import json
import os
import sys

import oracledb

locator = os.environ.get("GRATICULA_TEST_ORACLE", "")
password = os.environ.get("GRATICULA_TEST_ORACLE_SYSTEM", "")
if not locator.startswith("oracle:") or not password:
    sys.exit("GRATICULA_TEST_ORACLE must be an oracle: locator and GRATICULA_TEST_ORACLE_SYSTEM the password of SYSTEM")

source = json.loads(locator[len("oracle:"):])
connection = oracledb.connect(
    user="system", password=password, dsn=f"{source['host']}:{source.get('port', 1521)}/{source['service']}")
cursor = connection.cursor()

cursor.execute("select count(*) from all_users where username = 'SDE'")
if cursor.fetchone()[0]:
    cursor.execute("select count(*) from all_tables where owner = 'SDE' and table_name = 'GRATICULA_IMITATION'")
    if not cursor.fetchone()[0]:
        sys.exit("this database has an SDE user this script did not make; nothing was changed")
    cursor.execute("drop user sde cascade")

point = "sdo_util.getvertices(s.g)"
for statement in (
    "create user sde no authentication default tablespace users quota unlimited on users",
    "create table sde.graticula_imitation (n number)",
    "create type sde.st_geometry as object (g mdsys.sdo_geometry, srid number)",
    "create function sde.st_asbinary(s sde.st_geometry) return blob deterministic is begin return sdo_util.to_wkbgeometry(s.g); end;",
    "create function sde.st_srid(s sde.st_geometry) return number deterministic is begin return s.srid; end;",
    "create function sde.st_geometrytype(s sde.st_geometry) return varchar2 deterministic is begin return 'ST_POINT'; end;",
    *(f"""create function sde.st_{side}(s sde.st_geometry) return number deterministic is n number;
          begin if s is null then return null; end if; select {how}(v.{axis}) into n from table(sdo_util.getvertices(s.g)) v; return n; end;"""
      for side, how, axis in (("minx", "min", "x"), ("miny", "min", "y"), ("maxx", "max", "x"), ("maxy", "max", "y"))),
    """create function sde.st_envintersects(s sde.st_geometry, x0 number, y0 number, x1 number, y1 number) return number deterministic is
       begin if s is null then return 0; end if;
         return case when sde.st_maxx(s) >= x0 and sde.st_minx(s) <= x1 and sde.st_maxy(s) >= y0 and sde.st_miny(s) <= y1 then 1 else 0 end; end;""",
    """create table sde.table_registry (registration_id number, owner varchar2(128), table_name varchar2(128),
         rowid_column varchar2(128), imv_view_name varchar2(128))""",
    "create table sde.st_spatial_references (srid number, auth_name varchar2(255), auth_srid number)",
    "create table sde.gdb_itemtypes (uuid varchar2(38), name varchar2(226))",
    "create table sde.gdb_items_vw (uuid varchar2(38), type varchar2(38), name varchar2(226), definition clob)",
    "grant execute on sde.st_geometry to public",
    *(f"grant execute on sde.st_{f} to public"
      for f in ("asbinary", "srid", "geometrytype", "minx", "miny", "maxx", "maxy", "envintersects")),
    *(f"grant select, insert, delete on sde.{t} to public"
      for t in ("table_registry", "st_spatial_references", "gdb_itemtypes", "gdb_items_vw")),
):
    cursor.execute(statement)

cursor.execute("select object_name, status from all_objects where owner = 'SDE' and status <> 'VALID'")
broken = cursor.fetchall()
print("SDE imitation made" if not broken else f"invalid: {broken}")
sys.exit(1 if broken else 0)
