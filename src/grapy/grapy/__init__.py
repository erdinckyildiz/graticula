"""grapy — Graticula's Python library for user tools, keeping arcpy's documented names one to one (ADR-223 §5.2).

A tool begins ``import grapy as arcpy``. What is built answers as arcpy documents it; what is not raises
NotImplementedError naming it. Graticula's own extra tools are under ``grapy.graticula``, never under an arcpy name.
"""
from __future__ import annotations

import os

from . import _gpkg
from ._geometry import (Array, ArealUnitConversionFactor, AsShape, FromCoordString, FromGeohash, FromWKB, FromWKT,
                        Geometry, LinearUnitConversionFactor, Multipoint, Point, PointGeometry, Polygon, Polyline)
from ._parameter import Field, FieldInfo, Filter, Index, Parameter, ValueTable
from ._reference import Extent, SpatialReference
from ._result import Result
from ._raster import NumPyArrayToRaster, Raster, RasterInfo, RasterToNumPyArray
from ._runtime import (AddError, AddIDMessage, AddMessage, AddReturnMessage, AddWarning, ClearEnvironment, EnvManager,
                       ExecuteError, ExecuteWarning, GetAllMessages, GetArgumentCount, GetMaxSeverity, GetMessage,
                       GetMessageCount, GetMessages, GetParameter, GetParameterAsText, GetParameterCount, GetReturnCode,
                       GetSeverity, GetSeverityLevel, GetSystemEnvironment, ListEnvironments, NotBuiltError, ResetEnvironments,
                       ResetProgressor, SetParameter, SetParameterAsText, SetProgressor, SetProgressorLabel,
                       SetProgressorPosition, SetSeverityLevel, env)
from ._runtime import _is_given  # noqa: E402 — a Raster is never compared with ==

__version__ = "0.1.0"


def _field_domains(connection, table):
    """{field name (lower case): domain name} from the GeoPackage schema extension's gpkg_data_columns."""
    try:
        rows = connection.execute("select column_name, constraint_name from gpkg_data_columns where table_name = ? "
                                  "and constraint_name is not null", (table,)).fetchall()
    except Exception:  # No schema extension: no domains.
        return {}
    return {column.lower(): name for column, name in rows}


def _field_titles(connection, table):
    """{field name (lower case): alias} from the schema extension's ``gpkg_data_columns.title``, where AlterField keeps
    an alias."""
    try:
        rows = connection.execute("select column_name, title from gpkg_data_columns where table_name = ? "
                                  "and title is not null", (table,)).fetchall()
    except Exception:  # No schema extension: no aliases.
        return {}
    return {column.lower(): title for column, title in rows}


def _joined_fields(path, connection, table, oid, geometry):
    """The fields of a joined layer as its cursors name them, ``<table>.<field>`` for its own table and each join
    table, or None for anything else."""
    from . import _layers
    layer = _layers.find(path)
    if layer is None or not layer.joins:
        return None
    joined = _layers.joined(layer, connection, table, oid, geometry)
    for schema in joined.attached:
        connection.execute(f"detach database {schema}")
    fields = [Field(f"{table}.{oid}", "OID", False)]
    for name, _, kind, _ in joined.fields:
        fields.append(Field(name, kind))
    fields.append(Field(f"{table}.{geometry}", "Geometry"))
    return fields


class _Described:
    """What Describe answers for a feature class: its fields, shape type, reference, extent and names. A joined layer's
    fields are named ``<table>.<field>``, as its cursors read them; a field's alias is its schema extension title."""

    def __init__(self, path):
        connection, table = _gpkg.table_of(path)
        try:
            columns, shape, srid, geometry = _gpkg.describe(connection, table)
            oid = _gpkg.oid_column(connection, table)
            bounds = None
            from shapely import total_bounds
            own = [r[1] for r in connection.execute(f'pragma table_info("{table}")')]
            has_shape = geometry in own
            shapes = [_gpkg.decode(r[0]) for r in connection.execute(f'select "{geometry}" from "{table}"')] \
                if has_shape else []
            shapes = [s for s in shapes if s is not None and not s.is_empty]
            if shapes:
                # The envelope of the shapes, not of their union: a union fails on an invalid shape (a bow tie),
                # and CheckGeometry exists to be given such a class (measured against ArcGIS Pro 3.7, 2026-11-08).
                bounds = tuple(float(v) for v in total_bounds(shapes))
            domains = _field_domains(connection, table)
            titles = _field_titles(connection, table)
            joined = _joined_fields(path, connection, table, oid, geometry)
            has_z, has_m = _gpkg.dimensions(connection, table)
            model = _model_properties(connection, table)
            from . import _rules
            rules = _rules.rules(connection, table)  # Describe's attributeRules (ADR-235)
            from . import _behaviours
            tracked = _behaviours.tracking(connection, table)  # the editor tracking properties (ADR-240)
            cogo = _behaviours.cogo_enabled(connection, table)
            identifier = connection.execute("select identifier from gpkg_contents where table_name = ?",
                                            (table,)).fetchone()
            # hasSpatialIndex, isCOGOEnabled and isArchived, as Pro's Describe answers them (sweep, 2026-11-08).
            spatial_index = has_shape and _gpkg.has_index(connection, table)
            cogo = _behaviours.cogo_enabled(connection, table)
            from . import _versions
            versioning = _versions.kind(connection, table)
        finally:
            connection.close()
        self.catalogPath = os.fspath(path)
        self.name = table
        self.baseName = table
        self.dataType = "FeatureClass"
        self.datasetType = "FeatureClass"
        self.shapeType = shape
        self.shapeFieldName = geometry
        self.OIDFieldName = oid
        self.hasOID = True
        self.spatialReference = SpatialReference(srid) if srid > 0 else None
        self.fields = [Field(oid, "OID", False), *[Field(c.name, c.type, c.nullable, c.length, aliasName=titles.get(c.name.lower()))
                                                    for c in columns]] + ([Field(geometry, "Geometry")] if has_shape else [])
        # In the table's own order, the shape where the table holds it: ArcGIS Pro 3.7 answers OBJECTID, Shape, then
        # the fields for a GeoPackage feature class it wrote, and fid, geom, then the fields for one written with
        # those names (measured 2026-11-08 and 2026-11-12; ADR-289 §5.1).
        order = [name.lower() for name in own]
        self.fields.sort(key=lambda f: order.index(f.name.lower()) if f.name.lower() in order else len(order))
        global_id, subtype, defaults, relationships = model
        for field in self.fields:
            field.domain = domains.get(field.name.lower(), "")
            field.defaultValue = defaults.get((field.name.lower(), None))
            if global_id and field.name.lower() == global_id.lower():
                field.type, field.editable, field.required, field.isNullable, field.length = "GlobalID", False, True, False, 38
            elif field.name.upper() == _attachments_guid_key() and table.upper().endswith("__ATTACH"):
                field.type, field.length = "Guid", 38          # an attachment table's key (D-411)
        # The geodatabase table properties of ADR-228. INFERRED: without a subtype field, subtypeFieldName is empty and
        # defaultSubtypeCode -1; relationshipClassNames names the relationship classes the table takes part in.
        self.subtypeFieldName = subtype[0] if subtype else ""
        self.defaultSubtypeCode = subtype[1] if subtype else -1
        self.globalIDFieldName = global_id or ""
        self.hasGlobalID = bool(global_id)
        self.relationshipClassNames = relationships
        self.attributeRules = rules
        self.hasSpatialIndex = bool(spatial_index)
        self.isCOGOEnabled = bool(cogo)
        self.isArchived = versioning is not None   # a branch versioned class is archived, as documented
        self.isVersioned = versioning == "branch"
        self.editorTrackingEnabled = tracked is not None
        self.isCOGOEnabled = bool(cogo)  # as Pro 3.7's Describe answers it (measured 2026-11-08)
        self.creatorFieldName, self.createdAtFieldName, self.editorFieldName, self.editedAtFieldName = (
            [name or "" for name in tracked[:4]] if tracked else ["", "", "", ""])
        self.isTimeInUTC = tracked[4] if tracked else True
        if joined is not None:
            own = f"{table}.".lower()
            for field in joined:
                bare = field.name.split(".", 1)[1].lower() if field.name.lower().startswith(own) else None
                field.domain = domains.get(bare, "") if bare else ""
                if bare and titles.get(bare):
                    field.aliasName = titles[bare]
            self.fields = joined
            self.OIDFieldName = f"{table}.{oid}"
            self.shapeFieldName = f"{table}.{geometry}"
        self.extent = Extent(*bounds, self.spatialReference) if bounds else None
        # As ArcGIS Pro 3.7 describes a GeoPackage feature class (measured 2026-11-08): no extension, a spatial index
        # where the R-tree extension holds one, not versionable (grapy's versions are ADR-227's own, registered per
        # class), no area or length field, and an alias of "main.<table>" until AlterAliasName sets one.
        alias = identifier[0] if identifier else None
        self.aliasName = alias if alias not in (None, "", table) else f"main.{table}"
        self.extension = ""
        self.hasSpatialIndex = bool(spatial_index)
        self.canVersion = False
        self.areaFieldName = ""
        self.lengthFieldName = ""
        self.featureType = "Simple"
        self.hasZ = has_z
        self.hasM = has_m
        try:
            file = _gpkg.split(path)[0]
            self.path = os.path.dirname(file) if table == os.path.splitext(os.path.basename(file))[0] else file
        except ValueError:  # A layer's name: grapy does not resolve its source's folder here.
            self.path = ""
        if shape == "Geometry" and srid == 0:
            self.dataType = self.datasetType = "Table"


def _attachments_guid_key():
    from ._attachments import GUID_KEY
    return GUID_KEY


def _model_properties(connection, table):
    """(GlobalID field, (subtype field, default code) or None, {(field, code): default}, [relationship class names]) of a
    table — ADR-225 and ADR-228."""
    from . import _attachments, _relationships, _subtypes
    classes = _relationships.classes(connection, origin=table) + _relationships.classes(connection, destination=table)
    return (_attachments.global_id_field(connection, table), _subtypes.field(connection, table),
            _subtypes.defaults(connection, table), sorted({rc["name"].rsplit("/", 1)[-1] for rc in classes}))


def _own_tables(contents):
    """The tables of a GeoPackage's contents that are not kept for another — attachment tables and their mappings
    (ADR-228) — so that a file of one class and its attachments still names that class."""
    from ._attachments import is_companion
    names = [c[0] for c in contents]
    return [c for c in contents if not is_companion(c[0], names)]


def _raster_fields(path):
    """A raster's attribute table as Fields: the object id, then each field, Integer, Double or String; none with no
    table."""
    from ._raster import _read_rat
    rat = _read_rat(path) if path else None
    if rat is None:
        return []
    return [Field("OID", "OID", False), *[Field(name, kind) for name, kind, _ in rat.fields]]


class _DescribedRaster:
    """What Describe answers for a raster dataset: its size, cells, extent, reference and type."""

    def __init__(self, raster):
        self.catalogPath = raster.catalogPath or ""
        self.name = self.baseName = os.path.basename(self.catalogPath)
        self.path = os.path.dirname(self.catalogPath)
        self.dataType = self.datasetType = "RasterDataset"
        self.format = "TIFF" if self.catalogPath.lower().endswith((".tif", ".tiff")) else \
            _RASTER_EXTENSIONS.get(os.path.splitext(self.catalogPath)[1].lower(), "")
        self.bandCount = raster.bandCount
        self.height, self.width = raster.height, raster.width
        self.meanCellHeight, self.meanCellWidth = raster.meanCellHeight, raster.meanCellWidth
        self.extent = raster.extent
        self.spatialReference = raster.spatialReference
        self.pixelType = raster.pixelType
        self.noDataValue = raster.noDataValue
        self.isInteger = raster.isInteger
        # As ArcGIS Pro 3.7 describes a GeoTIFF (measured 2026-11-08): the file's extension without its dot, and the
        # compression ("None" for an uncompressed file).
        self.extension = os.path.splitext(self.catalogPath)[1].lstrip(".").lower()
        self.compressionType = getattr(raster, "compressionType", "None")
        # The Table group, which the Raster Band group supports for a single-band raster: its attribute table's fields.
        # INFERRED: the table's object id is "OID" (its rows' positions, as the cursors read them), it has no indexes,
        # primaryField is the index of its Value field (-1 with no table) and tableType is GDAL's table type.
        fields = _raster_fields(self.catalogPath) if raster.bandCount == 1 else []
        self.fields = fields
        self.hasOID = bool(fields)
        self.OIDFieldName = "OID" if fields else ""
        self.indexes = []
        names = [f.name.lower() for f in fields[1:]]
        self.primaryField = names.index("value") if "value" in names else -1
        self.tableType = "Thematic" if fields else ""


class _DescribedFeatureDataset:
    """What Describe answers for a feature dataset (``<file>.gpkg/<dataset>``, see management.CreateFeatureDataset):
    its type and its spatial reference, as Pro answers them (sweep, 2026-11-08)."""

    def __init__(self, path, srid):
        self.catalogPath = path
        self.name = self.baseName = path.replace("\\", "/").rstrip("/").rsplit("/", 1)[-1]
        self.path = _gpkg.split(path)[0]
        self.dataType = self.datasetType = "FeatureDataset"
        self.spatialReference = SpatialReference(srid) if srid > 0 else None
        self.children = []


def _feature_dataset_srid(path):
    """The spatial reference code of the feature dataset a path names, or None when it names none."""
    try:
        file, table = _gpkg.split(path)
    except ValueError:
        return None
    if not table or "/" in table or not os.path.exists(file):
        return None
    connection = _gpkg.connect(file)
    try:
        if not connection.execute("select 1 from sqlite_master where name = 'grapy_feature_datasets'").fetchone():
            return None
        row = connection.execute("select srs_id from grapy_feature_datasets where name = ?", (table,)).fetchone()
        return int(row[0]) if row else None
    finally:
        connection.close()


class _DescribedWorkspace:
    """What Describe answers for a folder or a GeoPackage of several tables."""

    def __init__(self, path):
        path = os.fspath(path)
        self.catalogPath = path
        self.name = self.baseName = os.path.basename(path.rstrip("/\\"))
        self.path = os.path.dirname(path.rstrip("/\\"))
        self.dataType = "Workspace" if path.lower().endswith(".gpkg") else "Folder"
        self.workspaceType = "LocalDatabase" if path.lower().endswith(".gpkg") else "FileSystem"
        # ArcGIS Pro 3.7 opens a GeoPackage through its SQL workspace factory (measured 2026-11-08).
        self.workspaceFactoryProgID = "esriDataSourcesGDB.SqlWorkspaceFactory" if path.lower().endswith(".gpkg") else ""
        self.children = []


class _DescribedDiagramLayer:
    """A network diagram layer (nd.MakeDiagramLayer): its data type. Pro 3.7 answered DiagramLayer and no name
    (measured 2026-11-12, the nd sweep); the diagram's own properties are what ExportDiagramContent writes."""
    dataType = "DiagramLayer"


def Describe(value, datatype=None):
    """A description of a feature class or table, a raster dataset (a GeoTIFF or other raster file, or a Raster
    object), a folder, a GeoPackage of several tables (a workspace), a topology, relationship class or network
    dataset held in a GeoPackage (ADR-225, ADR-226), a utility network (ADR-231), a TIN or LAS dataset (ADR-229), or a mosaic dataset or mosaic
    layer (ADR-230)."""
    if isinstance(value, Raster):
        return _DescribedRaster(value)
    try:
        path = os.fspath(value)
    except TypeError:  # A layer object: described by its source.
        return _Described(value)
    from . import _layers
    layer = _layers.find(path)
    if layer is not None and layer.kind == "DiagramLayer":
        return _DescribedDiagramLayer()
    from . import _las, _mosaic, _terrain, _tin
    for model in (_tin, _las, _mosaic, _terrain):  # a TIN may be a folder, a .lasd is no raster (ADR-229), a mosaic
        described = model.describe(path)  # dataset's catalog is no feature class (ADR-230), nor a terrain (ADR-234)
        if described is not None:
            return described
    if os.path.isdir(path):
        return _DescribedWorkspace(path)
    if os.path.splitext(path)[1].lower() in _RASTER_EXTENSIONS:
        return _DescribedRaster(Raster(path))
    if path.lower().endswith(".gpkg") and os.path.exists(path) and len(_own_tables(_contents(path))) != 1:
        return _DescribedWorkspace(path)
    dataset_srid = _feature_dataset_srid(path)
    if dataset_srid is not None:
        return _DescribedFeatureDataset(path, dataset_srid)
    from . import _network, _relationships, _topology, _undescribe
    for model in (_undescribe, _network, _topology, _relationships):  # a utility network (the Pro sweep, 2026-11-12)
        described = model.describe(path)
        if described is not None:
            return described
    return _Described(value)


def ListFields(dataset, wild_card=None, field_type=None):
    """The fields of a table, a feature class or a layer — or of a raster's attribute table (none without one)."""
    from ._raster import _is_raster_path
    from ._runtime import wildcard
    fields = _raster_fields(os.fspath(dataset)) if _is_raster_path(dataset) else _Described(dataset).fields
    return [f for f in fields
            if wildcard(f.name, wild_card)
            and (field_type in (None, "All") or f.type == field_type)]


def ListVersions(sde_workspace=None):
    """The names of a workspace's versions — DEFAULT and the branch versions made off it (ADR-227) — as a list of
    strings, as documented; ``env.workspace`` when none is given. arcpy.da.ListVersions answers them as objects.
    INFERRED: names are written as they were made, DEFAULT unqualified: a GeoPackage has no database owners."""
    from .da import ListVersions as versions
    return [v.name for v in versions(sde_workspace)]


def Exists(dataset):
    """Whether the dataset exists. A name that is not a path is looked for in ``env.workspace``, as ArcGIS Pro 3.7
    finds "dem.tif" there (measured 2026-11-08)."""
    text = os.fspath(dataset) if not isinstance(dataset, str) else dataset
    if text and not os.path.isabs(text) and not os.path.exists(text) and env.workspace:
        here = os.fspath(env.workspace)
        joined = f"{here}/{text}" if here.lower().endswith(".gpkg") else os.path.join(here, text)
        if _exists(joined):
            return True
    return _exists(dataset)


def _exists(dataset):
    try:
        file, table = _gpkg.split(dataset)
    except ValueError:
        return os.path.exists(os.fspath(dataset))
    if not os.path.exists(file):
        return False
    if table is None:
        return True
    connection = _gpkg.connect(file)
    try:
        if connection.execute("select 1 from gpkg_contents where table_name = ?", (table,)).fetchone() is not None:
            return True
        # A feature dataset made by management.CreateFeatureDataset is a row of grapy_feature_datasets.
        if connection.execute("select 1 from sqlite_master where name = 'grapy_feature_datasets'").fetchone() and \
                connection.execute("select 1 from grapy_feature_datasets where name = ?",
                                   (table.strip("/"),)).fetchone() is not None:
            return True
    finally:
        connection.close()
    # A relationship class (an attachment class among them), a topology or a network dataset held in grapy's tables,
    # as Pro answers Exists for '<class>__ATTACHREL' (measured in ArcGIS Pro 3.7, 2026-11-08).
    from . import _network, _relationships, _topology
    return any(model.describe(os.fspath(dataset)) is not None for model in (_relationships, _topology, _network))


# The extension codes CheckExtension documents. ArcGIS Pro 3.7 answers any other with "Unrecognized extension code
# <code>" (measured 2026-11-08).
_EXTENSIONS = {code.lower() for code in (
    "3D", "Datareviewer", "DataInteroperability", "Airports", "Aeronautical", "Bathymetry", "Nautical", "GeoStats",
    "LocationReferencing", "Network", "Publisher", "Spatial", "StreetMap", "Tracking", "ImageAnalyst", "Foundation",
    "Defense", "Intelligence", "Highways", "Business", "Maritime", "Production", "Topographic", "Utility",
    "PipelineReferencing", "GeoAI", "Parcel", "Indoors", "IndoorsPro", "BusinessPrem", "Schematics")}
_PRODUCTS = {"arcview": "NotLicensed", "arceditor": "NotLicensed", "arcinfo": "Available", "engine": "NotLicensed",
             "enginegeodb": "NotLicensed", "arcserver": "NotLicensed"}


def CheckProduct(product):
    """grapy builds every tool, as the Advanced level (ArcInfo) does. Measured in ArcGIS Pro 3.7 on an Advanced seat
    (2026-11-08): ArcInfo is "Available", ArcEditor and ArcView "NotLicensed", an unknown code "". INFERRED: the
    other documented codes (Engine, EngineGeoDB, ArcServer) answer as ArcEditor does."""
    return _PRODUCTS.get(str(product).strip().lower(), "")


def CheckExtension(extension):
    """Every documented extension is "Available" — grapy has no licences; an unknown code answers "Unrecognized
    extension code <code>", as ArcGIS Pro 3.7 does (measured 2026-11-08)."""
    if str(extension).strip().lower() not in _EXTENSIONS:
        return f"Unrecognized extension code {extension}"
    return "Available"


def CheckOutExtension(extension):
    return "CheckedOut"


def CheckInExtension(extension):
    return "CheckedIn"


def CreateUniqueName(base_name, workspace=None):
    """A name not yet used in the workspace: the base name, or with 0, 1, … before its extension. In a GeoPackage the
    names are its tables, as ArcGIS Pro 3.7 answers ``points0`` for a GeoPackage holding ``points`` (measured
    2026-11-08)."""
    workspace = os.fspath(workspace or env.workspace)
    stem, extension = os.path.splitext(base_name)
    name, n = base_name, 0
    inside = workspace.lower().endswith(".gpkg")
    while (Exists(f"{workspace}/{name}") if inside else os.path.exists(os.path.join(workspace, name))):
        name = f"{stem}{n}{extension}"
        n += 1
    return f"{workspace}/{name}" if inside else os.path.join(workspace, name)


# SQLite's keywords, which a GeoPackage table or field may not be named without an underscore after it: ArcGIS Pro 3.7
# makes "select" "select_" in a GeoPackage (measured 2026-11-08). INFERRED: the list is SQLite's own keyword list.
_SQL_KEYWORDS = {w.lower() for w in (
    "ABORT ACTION ADD AFTER ALL ALTER ALWAYS ANALYZE AND AS ASC ATTACH AUTOINCREMENT BEFORE BEGIN BETWEEN BY CASCADE "
    "CASE CAST CHECK COLLATE COLUMN COMMIT CONFLICT CONSTRAINT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME "
    "CURRENT_TIMESTAMP DATABASE DEFAULT DEFERRABLE DEFERRED DELETE DESC DETACH DISTINCT DO DROP EACH ELSE END ESCAPE "
    "EXCEPT EXCLUDE EXCLUSIVE EXISTS EXPLAIN FAIL FILTER FIRST FOLLOWING FOR FOREIGN FROM FULL GENERATED GLOB GROUP "
    "GROUPS HAVING IF IGNORE IMMEDIATE IN INDEX INDEXED INITIALLY INNER INSERT INSTEAD INTERSECT INTO IS ISNULL JOIN "
    "KEY LAST LEFT LIKE LIMIT MATCH MATERIALIZED NATURAL NO NOT NOTHING NOTNULL NULL NULLS OF OFFSET ON OR ORDER "
    "OTHERS OUTER OVER PARTITION PLAN PRAGMA PRECEDING PRIMARY QUERY RAISE RANGE RECURSIVE REFERENCES REGEXP REINDEX "
    "RELEASE RENAME REPLACE RESTRICT RETURNING RIGHT ROLLBACK ROW ROWS SAVEPOINT SELECT SET TABLE TEMP TEMPORARY THEN "
    "TIES TO TRANSACTION TRIGGER UNBOUNDED UNION UNIQUE UPDATE USING VACUUM VALUES VIEW VIRTUAL WHEN WHERE WINDOW "
    "WITH WITHOUT").split()}


def _workspace_kind(workspace):
    text = os.fspath(workspace or env.workspace or "")
    return "gpkg" if ".gpkg" in text.lower() else "folder"


def _validated(name, workspace, lead):
    """Each character that is not a letter (any alphabet), digit or underscore made an underscore; in a GeoPackage a
    leading digit or underscore prefixed with ``lead`` and an SQL keyword followed by one. As ArcGIS Pro 3.7 answers in
    a GeoPackage (measured 2026-11-08): "1st" is "F1st" as a field and "T1st" as a table, "sélect" is kept, "" stays
    "". In a folder (shapefiles and dBASE tables), a field starting with a digit is prefixed with "a", and a table's
    name is kept but for spaces."""
    import re
    text = str(name)
    if text == "":
        return ""
    if _workspace_kind(workspace) == "folder":
        if lead == "T":
            return text.replace(" ", "_")
        cleaned = re.sub(r"[^\w]", "_", text)
        return f"a{cleaned}" if cleaned[0].isdigit() else cleaned
    cleaned = re.sub(r"[^\w]", "_", text)
    if cleaned[0].isdigit():
        cleaned = f"{lead}{cleaned}"
    if cleaned.lower() in _SQL_KEYWORDS:
        cleaned = f"{cleaned}_"
    return cleaned


def ValidateFieldName(name, workspace=None):
    return _validated(name, workspace, "F")


# ---- what a workspace holds ------------------------------------------------------------------------------------------
#
# A workspace is a folder or a GeoPackage. In a folder, a GeoPackage holding one table is named by its file
# (``parcels.gpkg``) and one holding several by file and table (``data.gpkg/roads``), as ListFeatureClasses has always
# named them; in a GeoPackage workspace a table is named by itself. A *table* is a GeoPackage attributes table, or a
# feature table whose geometry type is GEOMETRY in reference 0 — how grapy's own tools write a table. INFERRED: that
# second rule, which is grapy's convention rather than the GeoPackage's.

_RASTER_EXTENSIONS = {".tif": "TIF", ".tiff": "TIF", ".img": "IMG", ".jp2": "JP2", ".jpg": "JPG", ".jpeg": "JPG",
                      ".png": "PNG", ".bmp": "BMP", ".gif": "GIF"}


def _matches(name, wild_card):
    from ._runtime import wildcard
    return wildcard(name, wild_card)


def _contents(file):
    """[(table, kind, shape)] of a GeoPackage: kind 'features', 'table', 'raster' or 'mosaic' — a mosaic dataset's
    catalog, which is no feature class (ADR-230)."""
    from . import _mosaic
    connection = _gpkg.connect(file)
    try:
        rows = connection.execute("select c.table_name, c.data_type, c.srs_id, g.geometry_type_name from gpkg_contents c "
                                  "left join gpkg_geometry_columns g on g.table_name = c.table_name").fetchall()
        mosaics = set(_mosaic.names(connection))
    except Exception:  # Not a GeoPackage, or one without contents.
        return []
    finally:
        connection.close()
    out = []
    for table, data_type, srid, geometry in rows:
        if table in mosaics:
            out.append((table, "mosaic", None))
        elif data_type == "attributes" or (data_type == "features" and (geometry or "").upper() == "GEOMETRY" and not srid):
            out.append((table, "table", "Geometry"))
        elif data_type == "features":
            out.append((table, "features", _gpkg._SHAPES.get((geometry or "GEOMETRY").upper(), "Geometry")))
        elif data_type in ("tiles", "2d-gridded-coverage"):
            out.append((table, "raster", None))
    return out


def _entries(kind):
    """(name, shape) of every table of ``kind`` in the current workspace."""
    import glob
    workspace = os.fspath(env.workspace or os.getcwd())
    if workspace.lower().endswith(".gpkg"):
        return [(table, shape) for table, k, shape in _contents(workspace) if k == kind] if os.path.exists(workspace) else []
    found = []
    for file in sorted(glob.glob(os.path.join(workspace, "*.gpkg"))):
        contents = _contents(file)
        base = os.path.basename(file)
        stem = os.path.splitext(base)[0]
        for table, k, shape in contents:
            if k == kind:
                alone = kind != "mosaic" and (table == stem or len(_own_tables(contents)) == 1)
                found.append((base if alone else f"{base}/{table}", shape))
    return found


def ListFeatureClasses(wild_card=None, feature_type=None, feature_dataset=None):
    """The feature classes of the current workspace, filtered by a case-insensitive wildcard and by shape type (Point,
    Multipoint, Polyline, Polygon; Line is Polyline). Feature types grapy cannot hold (Annotation, Dimension …) find
    none. Measured in ArcGIS Pro 3.7, 2026-11-12, in a file geodatabase holding a feature dataset: with no
    ``feature_dataset`` (or an empty one) only the classes outside every feature dataset are listed; naming one lists
    the classes inside it by their own names, and naming one that does not exist answers an empty list. grapy listed
    a dataset's classes at the root as ``ds/name`` and answered nothing for a named dataset."""
    wanted = str(feature_type or "All").upper()
    wanted = "POLYLINE" if wanted == "LINE" else wanted
    workspace = os.fspath(env.workspace or os.getcwd())
    in_gpkg = workspace.lower().endswith(".gpkg")
    dataset = str(feature_dataset) if _is_given(feature_dataset) else None
    if dataset is not None and not in_gpkg:
        return []
    found = []
    for name, shape in _entries("features"):
        if not (wanted in ("ALL", "") or shape.upper() == wanted):
            continue
        if in_gpkg and "/" in name:
            parent, own = name.rsplit("/", 1)
            if dataset is None or parent.lower() != dataset.lower():
                continue
            name = own
        elif dataset is not None:
            continue
        if _matches(name, wild_card):
            found.append(name)
    return found


def ListTables(wild_card=None, table_type=None):
    """The stand-alone tables of the current workspace. dBASE and INFO tables are not written by grapy, so asking for
    those answers an empty list (INFERRED)."""
    if str(table_type or "ALL").upper() in ("DBASE", "INFO"):
        return []
    return [name for name, _ in _entries("table") if _matches(name, wild_card)]


def ListRasters(wild_card=None, raster_type=None):
    """The raster datasets of the current workspace: in a folder, its raster files by extension (TIF, IMG, JP2, JPG,
    PNG, BMP, GIF) and its Esri grids (folders holding hdr.adf); in a GeoPackage, its tile and coverage tables."""
    workspace = os.fspath(env.workspace or os.getcwd())
    wanted = str(raster_type or "All").upper()
    if workspace.lower().endswith(".gpkg"):
        return [name for name, _ in _entries("raster") if _matches(name, wild_card)] if wanted == "ALL" else []
    found = []
    for name in sorted(os.listdir(workspace)):
        path = os.path.join(workspace, name)
        if os.path.isfile(path):
            kind = _RASTER_EXTENSIONS.get(os.path.splitext(name)[1].lower())
        else:
            kind = "GRID" if os.path.exists(os.path.join(path, "hdr.adf")) else None
        if kind and wanted in ("ALL", kind) and _matches(name, wild_card):
            found.append(name)
    return found


def ListDatasets(wild_card=None, feature_type=None):
    """The datasets of the current workspace: raster datasets (All and Raster) and mosaic datasets (All and Mosaic,
    ADR-230). INFERRED: the feature datasets, networks, TINs and topologies grapy holds are not listed here yet, so any
    other type finds none."""
    wanted = str(feature_type or "All").upper()
    found = []
    workspace = os.fspath(env.workspace or os.getcwd())
    if wanted in ("ALL", "FEATURE") and workspace.lower().endswith(".gpkg") and os.path.exists(workspace):
        # A GeoPackage's feature datasets (management.CreateFeatureDataset), which ArcGIS Pro 3.7 lists for a
        # geodatabase holding one (measured 2026-11-08).
        connection = _gpkg.connect(workspace)
        try:
            if connection.execute("select 1 from sqlite_master where name = 'grapy_feature_datasets'").fetchone():
                found += [r[0] for r in connection.execute("select name from grapy_feature_datasets order by name")
                          if _matches(r[0], wild_card)]
        finally:
            connection.close()
    found += ListRasters(wild_card) if wanted in ("ALL", "RASTER") else []
    if wanted in ("ALL", "MOSAIC"):
        found += [name for name, _ in _entries("mosaic") if _matches(name, wild_card)]
    return found


def ListWorkspaces(wild_card=None, workspace_type=None):
    """The workspaces in the current workspace, as full paths: folders (Folder), file geodatabases (FileGDB), SQLite
    and GeoPackage files (SQLite), and .sde connection files (SDE)."""
    workspace = os.fspath(env.workspace or os.getcwd())
    wanted = str(workspace_type or "All").upper()
    found = []
    if not os.path.isdir(workspace):
        return found
    for name in sorted(os.listdir(workspace)):
        path = os.path.join(workspace, name)
        lower = name.lower()
        if os.path.isdir(path):
            kind = "FILEGDB" if lower.endswith(".gdb") else "FOLDER"
        elif lower.endswith((".gpkg", ".sqlite")):
            kind = "SQLITE"
        elif lower.endswith(".sde"):
            kind = "SDE"
        else:
            continue
        if wanted in ("ALL", kind) and _matches(name, wild_card):
            found.append(path)
    return found


def ListFiles(wild_card=None):
    """The files of the current folder workspace, by name. INFERRED: a GeoPackage workspace holds no files and answers
    an empty list."""
    workspace = os.fspath(env.workspace or os.getcwd())
    if not os.path.isdir(workspace):
        return []
    return [n for n in sorted(os.listdir(workspace)) if os.path.isfile(os.path.join(workspace, n)) and _matches(n, wild_card)]


def ListIndexes(dataset, wild_card=None):
    """The attribute indexes of a table, as Index objects: SQLite's indexes on it, their fields in order. INFERRED: an
    index is ascending unless every one of its columns is declared descending."""
    connection, table = _gpkg.table_of(dataset)
    try:
        found = []
        for _, name, unique, *_ in connection.execute(f'pragma index_list("{table}")').fetchall():
            columns = connection.execute(f'pragma index_xinfo("{name}")').fetchall()
            keyed = [c for c in columns if c[5] and c[2] is not None]
            descending = bool(keyed) and all(c[3] for c in keyed)
            if _matches(name, wild_card):
                found.append(Index(name, [c[2] for c in keyed], bool(unique), not descending))
        # A full-text index (management.AddFullTextIndex) is listed with the others, as Pro lists one (measured in
        # ArcGIS Pro 3.7, 2026-11-08, on a mobile geodatabase).
        from ._storage import _fts_name
        fts = _fts_name(table)
        if connection.execute("select 1 from sqlite_master where type = 'trigger' and name = ?",
                              (f"{fts}_ai",)).fetchone() and _matches(fts, wild_card):
            found.append(Index(fts, [r[1] for r in connection.execute(f'pragma table_info("{fts}")')], False, True))
        # After them the spatial index and the object ID's, as Pro lists them on a GeoPackage: rtree_<table>_<shape>,
        # then FDO_<oid> (measured in ArcGIS Pro 3.7, 2026-11-08 and 2026-11-12; ADR-289 §5.1). Both names follow the
        # table's own columns: on a GeoPackage written with fid/geom Pro lists rtree_<table>_geom and FDO_fid.
        shape = _gpkg.geometry_column(connection, table)
        if shape is not None and _gpkg.has_index(connection, table) and _matches(f"rtree_{table}_{shape}", wild_card):
            found.append(Index(f"rtree_{table}_{shape}", [shape], False, True))
        oid = _gpkg.oid_column(connection, table)
        is_table = connection.execute("select 1 from sqlite_master where name = ? and type = 'table'",
                                      (table,)).fetchone() is not None
        if is_table and oid != "rowid" and _matches(f"FDO_{oid}", wild_card):
            found.append(Index(f"FDO_{oid}", [oid], True, True))
        return found
    finally:
        connection.close()


def AddFieldDelimiters(datasource, field):
    """The field name in the delimiters of the data source's SQL. INFERRED: grapy's data are SQLite, whose SQL
    delimits a name with double quotes; a name already delimited is returned as it is."""
    text = str(field)
    return text if text.startswith('"') and text.endswith('"') else f'"{text}"'


def _qualified(name, parts):
    pieces = str(name).split(".")
    pieces = [""] * (parts - len(pieces)) + pieces[-parts:]
    return ", ".join(pieces)


def _unqualified_in_geopackage(tool, name, workspace):
    """A GeoPackage has neither database nor owner: ArcGIS Pro 3.7 answers ", , , val" for a plain name in one and
    fails with "Invalid parameter value passed to function" for a name qualified with dots (measured 2026-11-08)."""
    if "." in str(name) and _workspace_kind(workspace) == "gpkg":
        raise RuntimeError(f"arcpy.{tool}: '{name}' is qualified, and a GeoPackage's names are not: Invalid parameter "
                           "value passed to function.")


def ParseFieldName(name, workspace=None):
    """"database, owner, table, field". A GeoPackage has neither database nor owner, so those are empty, and a
    qualified name is refused there, as in ArcGIS Pro 3.7. INFERRED: elsewhere a name qualified with dots is read from
    the right."""
    _unqualified_in_geopackage("ParseFieldName", name, workspace)
    return _qualified(name, 4)


def ParseTableName(name, workspace=None):
    """"database, owner, table", as ParseFieldName's."""
    _unqualified_in_geopackage("ParseTableName", name, workspace)
    return _qualified(name, 3)


def ValidateTableName(name, workspace=None):
    """As ValidateFieldName, with a leading digit prefixed "T" in a GeoPackage, as ArcGIS Pro 3.7 answers (measured
    2026-11-08)."""
    return _validated(name, workspace, "T")


_SCRATCH_EXTENSIONS = {"FEATURECLASS": ".gpkg", "DATASET": ".gpkg", "GEODATASET": ".gpkg", "ARCINFOTABLE": ".gpkg",
                       "RASTERDATASET": ".tif", "FOLDER": "", "WORKSPACE": "", "": ".gpkg"}


def CreateScratchName(prefix="xx", suffix="", data_type="", workspace=None):
    """A path in the workspace that does not exist yet: the prefix (``xx`` by default), a number, the suffix.
    INFERRED: in a folder, a feature class, table or dataset is a GeoPackage (``.gpkg``) and a raster dataset a GeoTIFF
    (``.tif``); in a GeoPackage workspace the name is a table in it. Coverage, shapefile, network, terrain and the other
    types grapy does not write are refused."""
    workspace = os.fspath(workspace or env.workspace or os.getcwd())
    kind = str(data_type or "").replace(" ", "").upper()
    if kind not in _SCRATCH_EXTENSIONS:
        raise NotBuiltError(f"arcpy.CreateScratchName: data_type '{data_type}' is not built in grapy.")
    prefix = "xx" if prefix in (None, "") else str(prefix)
    suffix = str(suffix or "")
    for n in range(100000):
        name = f"{prefix}{n}{suffix}"
        if workspace.lower().endswith(".gpkg"):
            path = f"{workspace}/{name}"
            if not Exists(path):
                return path
        else:
            extension = _SCRATCH_EXTENSIONS[kind]
            # A suffix that already ends in the extension keeps it once: ArcGIS Pro 3.7 answers "ras0.tif" for the
            # prefix "ras" and the suffix ".tif" (measured 2026-11-08).
            path = os.path.join(workspace, name + ("" if suffix.lower().endswith(extension.lower()) else extension))
            if not os.path.exists(path):
                return path
    raise RuntimeError("arcpy.CreateScratchName: no free name was found.")


def TestSchemaLock(dataset):
    """Whether an exclusive lock can be taken on the dataset's GeoPackage now — what a schema change needs."""
    import sqlite3
    file, _ = _gpkg.split(dataset)
    try:
        connection = sqlite3.connect(file, timeout=0)
    except sqlite3.Error:
        return False
    try:
        connection.execute("begin exclusive")
        connection.execute("rollback")
        return True
    except sqlite3.OperationalError:
        return False
    finally:
        connection.close()


class FeatureSet:
    """A set of features a tool takes or gives: a reference to a feature class, or — loaded from Esri JSON or GeoJSON,
    or with a where clause — a copy in the scratch workspace. A tool given a FeatureSet reads the feature class it
    refers to, as documented ("will modify the original feature class"). A hosted layer's URL is refused: a user
    tool has no network (ADR-223 §5.4)."""

    _table = False

    def __init__(self, table_path=None, where_clause=None, time_filter=None, renderer=None, is_renderer=None,
                 geojson_geometry_type=None):
        self._path = None
        if table_path not in (None, ""):
            FeatureSet.load(self, table_path, where_clause, time_filter, renderer, is_renderer, geojson_geometry_type)

    def load(self, table_path=None, where_clause=None, time_filter=None, renderer=None, is_renderer=None,
             geojson_geometry_type=None):
        import json
        if time_filter not in (None, ""):
            raise NotBuiltError(f"arcpy.{type(self).__name__}.load: time_filter is not built in grapy.")
        text = table_path if isinstance(table_path, str) else (json.dumps(table_path) if isinstance(table_path, dict) else os.fspath(table_path))
        stripped = text.strip()
        if stripped.lower().startswith(("http://", "https://")) or stripped.startswith("{") and '"url"' in stripped:
            raise NotBuiltError(f"arcpy.{type(self).__name__}: a URL is not built in grapy — a user tool has no network.")
        if stripped.startswith("{"):
            self._path = self._from_json(stripped)
        else:
            self._path = text
        if where_clause not in (None, ""):
            from .analysis import Select
            self._path = Select(self._path, CreateScratchName("fs", "", "FeatureClass", env.scratchWorkspace),
                                where_clause).getOutput(0)
        return self

    @staticmethod
    def _from_json(text):
        from .conversion import JSONToFeatures
        file = CreateScratchName("fs", "", "Folder", env.scratchWorkspace) + ".json"
        with open(file, "w", encoding="utf-8") as written:
            written.write(text)
        return JSONToFeatures(file, CreateScratchName("fs", "", "FeatureClass", env.scratchWorkspace)).getOutput(0)

    @classmethod
    def _from_esri_json(cls, document):
        import json
        made = cls()
        made._path = cls._from_json(json.dumps(document))
        return made

    def save(self, table_path):
        """The features written to a new feature class (a RecordSet: a table)."""
        from .management import CopyFeatures, CopyRows
        return (CopyRows if self._table else CopyFeatures)(self._path, table_path).getOutput(0)

    def _json(self, geojson):
        from .conversion import FeaturesToJSON
        file = CreateScratchName("fs", "", "Folder", env.scratchWorkspace) + (".geojson" if geojson else ".json")
        FeaturesToJSON(self._path, file, geoJSON="GEOJSON" if geojson else "NO_GEOJSON")
        try:
            with open(file, encoding="utf-8") as read:
                return read.read()
        finally:
            os.remove(file)  # the scratch file is the answer's only, and left nothing behind in the workspace

    @property
    def JSON(self):
        if getattr(self, "_path", None) is None:
            # An empty FeatureSet() answers JSON with no fields or features, where Pro answers a document for it too
            # (measured 2026-11-08: non-empty text). INFERRED: the document's content.
            import json
            return json.dumps({"fields": [], "features": []})
        return self._json(False)

    @property
    def GeoJSON(self):
        return self._json(True)

    def __fspath__(self):
        if self._path is None:
            raise ValueError(f"{type(self).__name__}: nothing is loaded.")
        return os.fspath(self._path)

    def __str__(self):
        return "" if self._path is None else str(self._path)


class RecordSet(FeatureSet):
    """FeatureSet's twin for a table: ``RecordSet({table_path}, {where_clause})``."""

    _table = True

    def __init__(self, table_path=None, where_clause=None):
        super().__init__(table_path, where_clause)

    def load(self, table_path=None, where_clause=None):
        return super().load(table_path, where_clause)

    def _json(self, geojson):
        """A table's JSON has no geometry type, reference or geometries, as ArcGIS Pro 3.7 writes a RecordSet's
        (measured 2026-11-08)."""
        import json
        text = super()._json(geojson)
        if geojson:
            return text
        document = json.loads(text)
        for key in ("geometryType", "spatialReference", "hasZ", "hasM"):
            document.pop(key, None)
        for feature in document.get("features", []):
            feature.pop("geometry", None)
        return json.dumps(document)


# ---- names a user tool on this server has no access to
_NO_ACCESS = "a user tool runs fenced on this server, with no network and no access to its portal, licensing or " \
             "enterprise geodatabases (ADR-223 §5.3)"
_REFUSED_NAMES = {name: _NO_ACCESS for name in (
    "AcceptConnections", "AddDataStoreItem", "ArcSDESQLExecute", "ClearCredentials", "CreateAGSServerConnection",
    "CreateGPSDDraft", "CreateGeocodeSDDraft", "CreateImageSDDraft", "CreateSTACConnectionFile", "DisconnectUser",
    "GetActivePortalURL", "GetPortalDescription", "GetPortalInfo", "GetSigninToken", "GetSTACInfo", "ImportCredentials",
    "ListDataStoreItems", "ListPortalURLs", "ListUsers", "LogUsageMetering", "RemoveDataStoreItem",
    "SignInToPortal", "ValidateDataStoreItem", "EncryptPYT", "DecryptPYT", "ListInstallations", "SetProduct",
    "FromScriptingArcObject",
    "convertArcObjectToPythonObject", "GeoProcessor", "SetupDebugger")}
_NO_APPLICATION = "it acts on ArcGIS Pro's application — its maps, printers, drawing or symbology — which a run on " \
                  "this server does not have"
_REFUSED_NAMES.update({name: _NO_APPLICATION for name in ("ListPrinterNames", "PauseDrawing", "RefreshLayer",
                                                          "SetParameterSymbology")})


from . import analysis, cartography, conversion, da, ddd, edit, ga, graticula, ia, management, na, nax, nd, sa, stats, un  # noqa: E402 — they import the names above
from . import locref, parcel, topographic  # noqa: E402 — ADR-250 to ADR-252
from .management import AlterAliasName, FieldMap, FieldMappings  # noqa: E402,F401 — arcpy's own names


# ---- round 4: names that need the modules above -------------------------------------------------------------------

SearchNeighborhoodStandard = ga.SearchNeighborhoodStandard
SearchNeighborhoodSmooth = ga.SearchNeighborhoodSmooth
SearchNeighborhoodStandardCircular = ga.SearchNeighborhoodStandardCircular
SearchNeighborhoodSmoothCircular = ga.SearchNeighborhoodSmoothCircular
SearchNeighborhoodStandard3D = ga.SearchNeighborhoodStandard3D
CrossValidationResult = ga.CrossValidationResult  # ADR-233
GeostatisticalDatasets = ga.GeostatisticalDatasets


def _parameter_index(value):
    from ._runtime import PARAMETERS
    if isinstance(value, int):
        return value
    for i, parameter in enumerate(PARAMETERS):
        if getattr(parameter, "name", None) == value:
            return i
    raise ValueError(f"No parameter is named '{value}'.")


def CopyParameter(from_param, to_param):
    """The value of one script tool parameter given to another, each by index or name."""
    from ._runtime import PARAMETERS
    if not PARAMETERS:  # outside a tool run it does nothing, as ArcGIS Pro 3.7 (measured 2026-11-08)
        return
    PARAMETERS[_parameter_index(to_param)].value = PARAMETERS[_parameter_index(from_param)].value


_OBJECTS = {"array": Array, "extent": Extent, "featureset": lambda *a: FeatureSet(*a), "field": Field,
            "fieldinfo": FieldInfo, "fieldmap": FieldMap, "fieldmappings": FieldMappings, "geometry": Geometry,
            "point": Point, "recordset": lambda *a: RecordSet(*a), "result": Result, "spatialreference": SpatialReference,
            "valuetable": ValueTable}


def CreateObject(name, *options):
    """The geoprocessing object of that name, built as its class is: CreateObject("ValueTable", 2) is ValueTable(2).
    ArcSDESQLExecute is refused: it needs an enterprise geodatabase a fenced tool cannot reach."""
    key = str(name).replace(" ", "").lower()
    if key == "arcsdesqlexecute":
        raise NotBuiltError(f"arcpy.CreateObject: '{name}' is not built in grapy: it needs an enterprise geodatabase, "
                            "which a fenced tool cannot reach.")
    if key == "netcdffileproperties":
        from ._mdmore import NetCDFFileProperties as _properties
        return _properties(*options)
    if key not in _OBJECTS:
        raise ValueError(f"arcpy.CreateObject: '{name}' is not an object it creates.")
    return _OBJECTS[key](*options)


class SeverityLevel:
    """A severity level for a ``with`` block or a decorated function: 0, 1 or 2, as SetSeverityLevel takes it, and the
    level before put back afterwards."""

    def __init__(self, severity_level=2):
        self._level = int(severity_level)
        self._before = GetSeverityLevel()
        SetSeverityLevel(self._level)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        SetSeverityLevel(self._before)  # the level before the block, back afterwards
        return False

    def __call__(self, function):
        return function


def IsBeingEdited(dataset):
    """Whether the dataset's GeoPackage is in a da.Editor session in this run."""
    try:
        file, _ = _gpkg.split(dataset)
    except ValueError:
        file = os.fspath(dataset)
    return da._file_key(file) in da._EDITING


def IsSynchronous(tool_name):
    """True: "all non-server tools are synchronous", and a user tool here runs only grapy's own tools — it cannot import
    a server's toolbox (ImportToolbox is refused)."""
    return True


class Value:
    """What GetParameterInfo and GetParameter answer for some parameters: ``value`` and ``isEmpty``."""

    def __init__(self, value=None):
        self.value = value

    @property
    def isEmpty(self):
        return self.value is None or (isinstance(self.value, str) and self.value == "")

    def __str__(self):
        return "" if self.value is None else str(self.value)


# ---- the legacy cursors (Cursor, Row, SearchCursor, UpdateCursor, InsertCursor) -----------------------------------
#
# Superseded by arcpy.da's and kept "for use in legacy scripts". They are built on the da cursors. INFERRED: a row's
# shape is read and written under the GeoPackage's geometry column name and under "Shape" (any case), the name a
# geodatabase gives it and legacy scripts use.


class Row:
    """A row of a legacy cursor: getValue, setValue, isNull, setNull, and each field as an attribute."""

    def __init__(self, names, values, geometry):
        object.__setattr__(self, "_names", list(names))
        object.__setattr__(self, "_values", dict(zip([n.lower() for n in names], values)))
        object.__setattr__(self, "_geometry", geometry)

    def _key(self, name):
        key = str(name).lower()
        if key == "shape" and self._geometry is not None:
            return self._geometry.lower()
        if key not in self._values:
            raise RuntimeError(f"Row: no field '{name}'.")
        return key

    def getValue(self, field_name):
        return self._values[self._key(field_name)]

    def setValue(self, field_name, value):
        self._values[self._key(field_name)] = value

    def isNull(self, field_name):
        return self.getValue(field_name) is None

    def setNull(self, field_name):
        self.setValue(field_name, None)

    def __getattr__(self, name):
        if name.startswith("_"):
            raise AttributeError(name)
        try:
            return self.getValue(name)
        except RuntimeError as error:
            raise AttributeError(str(error)) from None

    def __setattr__(self, name, value):
        self.setValue(name, value)

    def _ordered(self):
        return [self._values[n.lower()] for n in self._names]


def _legacy_fields(dataset, fields):
    """The OID column, the fields asked (all by default) and the geometry column."""
    connection, table = _gpkg.table_of(dataset)
    try:
        columns, _, _, geometry = _gpkg.describe(connection, table)
        oid = _gpkg.oid_column(connection, table)
    finally:
        connection.close()
    names = [c.name for c in columns]
    if fields not in (None, "", "*"):
        wanted = {f.strip().lower() for f in (fields.split(";") if isinstance(fields, str) else fields)}
        names = [n for n in names if n.lower() in wanted]
    return oid, names, geometry


def _order_by(sort_fields):
    """``"A A;B D"`` as an SQL ORDER BY: A ascending, then B descending."""
    if sort_fields in (None, ""):
        return None
    parts = []
    for item in str(sort_fields).split(";"):
        bits = item.split()
        if bits:
            parts.append(f'"{bits[0]}" {"DESC" if len(bits) > 1 and bits[1].upper().startswith("D") else "ASC"}')
    return "ORDER BY " + ", ".join(parts)


class Cursor:
    """A legacy cursor: ``next()`` answers the next Row, or None after the last; it can be iterated."""

    def __init__(self):
        self._rows = iter(())

    def next(self):
        return next(self._rows, None)

    def __iter__(self):
        return self

    def __next__(self):
        row = self.next()
        if row is None:
            raise StopIteration
        return row

    def reset(self):
        raise NotBuiltError("arcpy.Cursor.reset is not built in grapy; open a new cursor.")

    def newRow(self):
        raise RuntimeError("newRow is an insert cursor's.")

    def insertRow(self, row):
        raise RuntimeError("insertRow is an insert cursor's.")

    def updateRow(self, row):
        raise RuntimeError("updateRow is an update cursor's.")

    def deleteRow(self, row):
        raise RuntimeError("deleteRow is an update cursor's.")

    def _close(self):
        pass

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self._close()
        return False

    def __del__(self):
        try:
            self._close()
        except Exception:
            pass


def _legacy_rows(cursor, labels, geometry):
    """A legacy cursor's Row objects. A generator built here, not in the cursor's own method, so it holds no reference
    to the cursor: one that did made a cycle, and ``del cursor`` left the GeoPackage locked until the next garbage
    collection, where ArcGIS Pro releases it at once (measured in ArcGIS Pro 3.7, 2026-11-08)."""
    return (Row(labels, list(values), geometry) for values in cursor)


class _SearchCursor(Cursor):
    def __init__(self, dataset, where_clause=None, spatial_reference=None, fields=None, sort_fields=None):
        oid, names, geometry = _legacy_fields(dataset, fields)
        self._cursor = da.SearchCursor(dataset, ["OID@", *names, "SHAPE@"], where_clause or None, spatial_reference,
                                       sql_clause=(None, _order_by(sort_fields)))
        self._rows = _legacy_rows(self._cursor, [oid, *names, geometry], geometry)

    def _close(self):
        cursor = getattr(self, "_cursor", None)
        if cursor is not None:
            cursor._close()


class _UpdateCursor(Cursor):
    def __init__(self, dataset, where_clause=None, spatial_reference=None, fields=None, sort_fields=None):
        if spatial_reference not in (None, ""):
            raise NotBuiltError("arcpy.UpdateCursor: spatial_reference is not built in grapy; edit in the data's own "
                                "reference.")
        if sort_fields not in (None, ""):
            raise NotBuiltError("arcpy.UpdateCursor: sort_fields is not built in grapy.")
        oid, names, geometry = _legacy_fields(dataset, fields)
        self._labels = [oid, *names, geometry]
        self._cursor = da.UpdateCursor(dataset, ["OID@", *names, "SHAPE@"], where_clause or None)
        self._geometry = geometry
        self._rows = _legacy_rows(self._cursor, self._labels, geometry)

    def updateRow(self, row):
        self._cursor.updateRow(row._ordered())

    def deleteRow(self, row):
        self._cursor.deleteRow()

    def _close(self):
        cursor = getattr(self, "_cursor", None)
        if cursor is not None:
            cursor._close()


class _InsertCursor(Cursor):
    def __init__(self, dataset, spatial_reference=None):
        if spatial_reference not in (None, ""):
            raise NotBuiltError("arcpy.InsertCursor: spatial_reference is not built in grapy; insert in the data's own "
                                "reference.")
        _, names, geometry = _legacy_fields(dataset, None)
        self._labels = [*names, geometry]
        self._cursor = da.InsertCursor(dataset, [*names, "SHAPE@"])
        self._geometry = geometry

    def next(self):
        return None

    def newRow(self):
        return Row(self._labels, [None] * len(self._labels), self._geometry)

    def insertRow(self, row):
        return self._cursor.insertRow(row._ordered())

    def _close(self):
        cursor = getattr(self, "_cursor", None)
        if cursor is not None:
            cursor._close()


def SearchCursor(dataset, where_clause=None, spatial_reference=None, fields=None, sort_fields=None):
    """Legacy: Row objects of a table, filtered, projected, narrowed to ``fields`` ("a;b") and sorted ("a A;b D")."""
    return _SearchCursor(dataset, where_clause, spatial_reference, fields, sort_fields)


def UpdateCursor(dataset, where_clause=None, spatial_reference=None, fields=None, sort_fields=None):
    """Legacy: Row objects to change with updateRow or remove with deleteRow. spatial_reference and sort_fields are
    refused."""
    return _UpdateCursor(dataset, where_clause, spatial_reference, fields, sort_fields)


def InsertCursor(dataset, spatial_reference=None):
    """Legacy: newRow() makes an empty Row, insertRow(row) writes it. spatial_reference is refused."""
    return _InsertCursor(dataset, spatial_reference)


# ---- the remaining names, each refused with its reason ---------------------------------------------------------------

_NO_ARCGIS = "it answers about an ArcGIS installation, license or product, and grapy is not ArcGIS"
_NO_NETWORK_STORAGE = "it reaches cloud storage, and a fenced user tool has no network (ADR-223 §5.4)"
_ESRI_CATALOGUE = "it answers from Esri's own catalogue of coordinate systems, transformations or raster products, " \
                  "which grapy does not hold"
_REFUSED_NAMES.update({name: _NO_ARCGIS for name in ("GetInstallInfo", "ProductInfo", "ListInstallations", "SetProduct",
                                                     "GetPackageInfo")})
_REFUSED_NAMES.update({name: _NO_NETWORK_STORAGE for name in ("AIO", "AIOFileOpen", "CloudPathType")})
_REFUSED_NAMES.update({name: _ESRI_CATALOGUE for name in ("ListSpatialReferences", "ListTransformations",
                                                          "ListRasterProducts")})
_REFUSED_NAMES.update({name: _NO_APPLICATION for name in (
    "Chart", "Schema", "GetLogHistory", "SetLogHistory", "LogHistory",
    "GetLogMetadata", "SetLogMetadata", "LogMetadata")})
_REFUSED_NAMES["SetMessageLevels"] = "its message categories are the internal diagnostics of Esri's own tools, which "                                      "grapy's tools do not write"
_REFUSED_NAMES.update({
    "Annotation": "an annotation feature keeps its text and its symbol in the Element BLOB field and its class's text "
                  "symbols in a symbol collection, both in Esri's binary form, which is not published (ADR-240)",
    "Dimension": "dimension features are a geodatabase data model this server does not hold (ADR-224 group 2)",
    "Multipatch": "arcpy documents no Multipatch class — neither its class list nor the Geometry page names one, so "
                  "its constructor and members are unknown; grapy holds multipatch features (ADR-238) and reads and "
                  "writes them through the cursors as geometries",
    "AttachLocator": "locators answer from Esri's geocoding data and services (ADR-224 group 3)",
    "ListLasDatasetFiles": "it is not documented: absent from ArcPy's function list on pro.arcgis.com on "
                           "2026-10-30, so its parameters and answer are unknown (ADR-229 §5.8)",
    "GetIDMessage": "its text is Esri's message catalogue, which is not published as data",
    "GetImageEXIFProperties": "its answer's keys and conversions are not documented closely enough to reproduce",
    "GetRasterKeyMetadata": "Esri's raster key metadata names are not documented as a mapping to GDAL's metadata",
    "SetRasterKeyMetadata": "Esri's raster key metadata names are not documented as a mapping to GDAL's metadata",
    "GenerateOptimalCoordinateSystem": "how it chooses a projection and its parameters is not documented",
    "Render": "it applies display symbology — band combinations, stretches and colour maps — for a notebook's view, "
              "and the stretches' rules and the rendered raster it saves are not specified closely enough to reproduce",
    **{name: "it is a class of arcpy.charts, documented at doc.esri.com's arcpy/charts/" + page + ", which configures "
             "a chart, and charts are drawn by ArcGIS Pro's application — arcpy.Chart is refused for that reason"
       for name, page in (("Guide", "guide.html"), ("TimeBinningProperties", "timebinningproperties.html"))},
    **{name: "it has no documentation: no page at doc.esri.com/en/arcgis-pro/latest/arcpy/" + path + ".html, at "
             "pro.arcgis.com (latest and 3.3), or at desktop.arcgis.com's arcpy reference, and neither arcpy's table of "
             "contents (arcpy/toc.json) nor a web search names it (checked 2026-10-31), so its parameters and answer "
             "are unknown"
       for name, path in (("GetPCSFromDataSource", "functions/getpcsfromdatasource"),
                          ("ViewContext", "mapping/viewcontext-class"))},
})


# ADR-224 §5.1: modules that answer from Esri's own data or cloud services (group 3), refused with the reason. Group 2's
# modules all have their data model now (the last three, parcel, topographic and locref, by ADR-250 to ADR-252).
_ESRI_SERVICE = "answers from Esri's own data or cloud services, which grapy cannot reproduce (ADR-224 group 3)"
_REFUSED_MODULES = {
    "ba": f"Business Analyst {_ESRI_SERVICE}: its demographics are Esri's data",
    "agolservices": f"ArcGIS Online's analysis services {_ESRI_SERVICE}",
    "geoai": f"GeoAI's pretrained models {_ESRI_SERVICE}",
    "geocoding": f"geocoding against Esri's World Geocoder {_ESRI_SERVICE}",
}


class _Refused:
    """A module grapy refuses as a whole: any tool asked of it raises NotBuiltError with the module's reason."""

    def __init__(self, module, reason):
        self._module, self._reason = module, reason

    def __getattr__(self, name):
        if name.startswith("_"):
            raise AttributeError(name)
        raise NotBuiltError(f"arcpy.{self._module}.{name}: {self._reason}.")


from . import _mdmore  # noqa: E402 — D-329's sweep: read on ADR-236's netCDF reader

NetCDFFileProperties = _mdmore.NetCDFFileProperties


def __getattr__(name):
    """A name arcpy documents and grapy has not built: said by name, not as an AttributeError."""
    if name.startswith("_"):
        raise AttributeError(name)
    if name in _REFUSED_MODULES:
        return _Refused(name, _REFUSED_MODULES[name])
    if name in _REFUSED_NAMES:
        raise NotBuiltError(f"arcpy.{name} is not built in grapy — {_REFUSED_NAMES[name]}.")
    raise NotBuiltError(f"arcpy.{name} is not built in grapy yet.")


# ---- ADR-245: GetUTMFromLocation from ArcMap's arcpy page, and arcpy.ia's Mensuration, which arcpy also answers
from ._imagefns import GetUTMFromLocation, Mensuration  # noqa: E402,F401

# ---- ADR-247: random number generators, and toolboxes in a session (Python toolboxes and grapy's own tools)
from ._randomgen import CreateRandomValueGenerator, RandomNumberGenerator  # noqa: E402,F401
from ._toolboxes import (AddToolbox, Command, GetParameterInfo, GetParameterValue, ImportToolbox,  # noqa: E402,F401
                         ListToolboxes, ListTools, RemoveToolbox, Usage)


# ---- ADR-289 §5.3: every tool runs as arcpy runs one — its own messages with the start and end lines, read back by
# GetMessages once it ends, and the severity level consulted — through one wrapper, _runtime.tool. The tools are those
# ListTools names (each toolbox module's public functions with a capitalised name) and those of arcpy.parcel,
# arcpy.topographic and arcpy.locref, which are toolboxes in Pro too.
def _tools_run_as_tools():
    import sys
    from . import _runtime as _rt
    from ._toolboxes import SYSTEM, _module, _system_tools
    wrapped = {}
    for alias in (*SYSTEM, "parcel", "topographic", "locref"):
        module = _module(alias)
        for name, function in _system_tools(alias).items():
            if function.__module__ in ("grapy._runtime", "grapy._toolboxes"):
                continue   # AddWarning, ExecuteError's kin, imported into a toolbox module: not tools
            wrapped[id(function)] = _rt.tool(function)
            setattr(module, name, wrapped[id(function)])
    # The same tool under another module's name (nax.BuildNetwork is na.BuildNetwork) stays the same object.
    for name, module in list(sys.modules.items()):
        if module is None or not (name == "grapy" or name.startswith("grapy.")):
            continue
        for attribute, value in list(vars(module).items()):
            if not attribute.startswith("_") and id(value) in wrapped and callable(value):
                setattr(module, attribute, wrapped[id(value)])


_tools_run_as_tools()
