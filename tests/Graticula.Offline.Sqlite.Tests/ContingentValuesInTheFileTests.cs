using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Api.ArcGis.Offline;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Graticula.Offline.Sqlite.Tests;

/// <summary>
/// D-472: an offline copy carries its layer's contingent values where a mobile geodatabase keeps them — the field groups
/// in the dataset's definition, between <c>FilteredFieldNames</c> and <c>ReplicaTracked</c>, and the values in
/// <c>GDB_Items.ContingentValues</c> as the protobuf answer's <c>Definition</c> message with the file's own encodings
/// (research note <c>mobile-geodatabase-format.md</c> §7, read off a sample file Esri publishes and files ArcGIS Pro wrote).
/// </summary>
/// <remarks>
/// The blob is read back with the plain wire reader and each member compared with the one ArcGIS Pro wrote for the same
/// kind of entry. Whether ArcGIS reads the file is <c>arcpy.da.ListContingentValues</c>, run by hand against
/// <see cref="OracleFile"/>'s file (research note §7).
/// </remarks>
public sealed class ContingentValuesInTheFileTests
{
    private static readonly FieldDomain Kinds = FieldDomain.Coded(
        OfflineFixture.Kind.Name, [new CodedValue(DomainValue.Of(1m), "Hydrant"), new CodedValue(DomainValue.Of(2m), "Valve")]);

    private static readonly FieldDomain Sizes = FieldDomain.Range(OfflineFixture.Size.Name, DomainValue.Of(0m), DomainValue.Of(2000m));

    private const long Jan2019 = 1_546_300_800_000;
    private const long Jan2020 = 1_577_836_800_000;

    private static LayerDescription Described() =>
        new(
            [
                new FieldDescription("objectid", FieldType.Integer, false, null),
                new FieldDescription("globalid", FieldType.Guid, false, 38),
                new FieldDescription("name", FieldType.Text, true, 100),
                new FieldDescription("kind", FieldType.SmallInteger, true, null) { Domain = Kinds },
                new FieldDescription("size_mm", FieldType.Double, true, null) { Domain = Sizes },
                new FieldDescription("seen", FieldType.Date, true, null),
                new FieldDescription("count_", FieldType.Integer, true, null),
            ],
            null);

    /// <summary>Every kind of entry the file can hold, a retired value, and a group that is not restrictive.</summary>
    private static ContingentValues Definition() => new(
        [
            new FieldGroup("kind_size", true, ["kind", "size_mm"]),
            new FieldGroup("name_count_seen", false, ["name", "count_", "seen"]),
        ],
        [
            new ContingentValue(1, "kind_size", null, false, [Code("kind", 1m), new ContingentEntry("size_mm", ContingentKind.Any)]),
            new ContingentValue(2, "kind_size", null, true, [Code("kind", 2m), new ContingentEntry("size_mm", ContingentKind.Null)]),
            new ContingentValue(3, "kind_size", null, false, [Code("kind", 2m), Range("size_mm", 100m, 500m)]),
            new ContingentValue(4, "kind_size", null, false, [Code("kind", 1m), Range("size_mm", 1.5m, 4.25m)]),
            new ContingentValue(5, "kind_size", null, false, [Code("kind", 1m), Code("size_mm", 2.25m)]),
            new ContingentValue(6, "name_count_seen", null, false,
                [new ContingentEntry("name", ContingentKind.CodedValue, Code: DomainValue.Of("main")), Range("count_", -3m, 10m), Range("seen", Jan2019, Jan2020)]),
            new ContingentValue(7, "name_count_seen", null, false,
                [new ContingentEntry("name", ContingentKind.CodedValue, Code: DomainValue.Of("spur")), Code("count_", 7m), Code("seen", Jan2019)]),
        ]);

    private static ContingentEntry Code(string field, decimal code) => new(field, ContingentKind.CodedValue, Code: DomainValue.Of(code));

    private static ContingentEntry Range(string field, decimal min, decimal max) =>
        new(field, ContingentKind.Range, Min: DomainValue.Of(min), Max: DomainValue.Of(max));

    private static ContingentValuesDocument.ServedDefinition Served() =>
        ContingentValuesDocument.Serve(
            new LayerDefinition("points", "public", "points", "shape", 3857, "objectid", "objectid", isHosted: true),
            0, "points", "esriGeometryPoint", Described(), Definition());

    private static OfflineCopy Copy() =>
        new(OfflineFixture.Service, "{}",
            [OfflineFixture.PointsLayer with { ContingentValues = Served() }, OfflineFixture.InspectionsLayer with { ContingentValues = Served() }, OfflineFixture.LinesLayer],
            null);

    private static async Task<string> WriteAsync(string name)
    {
        string path = OfflineFixture.NewPath(name);
        await new SqliteMobileGeodatabaseWriter().WriteAsync(Copy(), path, CancellationToken.None);
        return path;
    }

    private static (string Definition, byte[]? Blob) Item(SqliteConnection db, string name)
    {
        // Every row read, and the name compared here: GDB_Items.Name's index uses a collation plain SQLite does not have.
        object?[] row = OfflineFixture.Query(db, "select Name, Definition, ContingentValues from GDB_Items")
            .Single(r => (r[0] as string) == name);
        return ((string)row[1]!, row[2] as byte[]);
    }

    [Fact]
    public async Task A_feature_class_and_a_table_keep_their_field_groups_in_their_definition()
    {
        string path = await WriteAsync("cv-groups.geodatabase");
        using SqliteConnection db = OfflineFixture.Open(path);

        const string groups =
            "<FilteredFieldNames xsi:type='typens:Names'></FilteredFieldNames>"
            + "<FieldGroups xsi:type='typens:ArrayOfFieldGroup'>"
            + "<FieldGroup xsi:type='typens:FieldGroup'><Name>kind_size</Name><Fields xsi:type='typens:Names'><Name>kind</Name><Name>size_mm</Name></Fields><IsEditingRestrictive>true</IsEditingRestrictive></FieldGroup>"
            + "<FieldGroup xsi:type='typens:FieldGroup'><Name>name_count_seen</Name><Fields xsi:type='typens:Names'><Name>name</Name><Name>count_</Name><Name>seen</Name></Fields><IsEditingRestrictive>false</IsEditingRestrictive></FieldGroup>"
            + "</FieldGroups><ReplicaTracked>false</ReplicaTracked>";

        Assert.Contains(groups, Item(db, "main.graticula_test_offline_points").Definition, StringComparison.Ordinal);
        Assert.Contains(groups, Item(db, "main.graticula_test_offline_inspections").Definition, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_values_blob_is_written_as_ArcGIS_Pro_writes_one()
    {
        // Each member below is the one ArcGIS Pro 3.7 wrote for the same kind of entry on the same kind of field, in a
        // mobile geodatabase it authored (research note mobile-geodatabase-format.md §7); read with the plain wire reader.
        string path = await WriteAsync("cv-blob.geodatabase");
        using SqliteConnection db = OfflineFixture.Open(path);

        byte[] blob = Item(db, "main.graticula_test_offline_points").Blob!;
        IReadOnlyList<PbfReader.Field> definition = PbfReader.Read(blob);
        string[] strings = [.. definition.All(2).Select(s => s.Text)];
        Dictionary<string, Dictionary<int, IReadOnlyList<PbfReader.Field>[]>> groups = definition.All(1).ToDictionary(
            g => g.Message.One(1).Text,
            g => g.Message.One(2).Message.All(1).ToDictionary(
                v => (int)v.Message.One(1).Varint,
                v => v.Message.All(4).Select(e => e.Message).ToArray()));

        Assert.Equal("kind_size,name_count_seen", string.Join(",", groups.Keys));
        Dictionary<int, IReadOnlyList<PbfReader.Field>[]> kindSize = groups["kind_size"];
        Dictionary<int, IReadOnlyList<PbfReader.Field>[]> nameCountSeen = groups["name_count_seen"];

        Assert.Equal(1L, kindSize[1][0].One(4).SInt);                 // a SmallInteger code: 4, zigzag
        Assert.Empty(kindSize[1][1]);                                  // Any: no member
        Assert.Empty(kindSize[2][1].One(1).Bytes);                     // Null: 1, empty
        Assert.Equal(1UL, definition.All(1)[0].Message.One(2).Message.All(1)
            .Single(v => v.Message.One(1).Varint == 2).Message.One(3).Varint); // retired: 3 = 1

        IReadOnlyList<PbfReader.Field> whole = kindSize[3][1].One(2).Message;   // a whole Double range: 2, zigzag
        Assert.Equal((100L, 500L), (whole.One(1).SInt, whole.One(2).SInt));
        IReadOnlyList<PbfReader.Field> fractional = kindSize[4][1].One(3).Message; // a fractional one: 3, doubles
        Assert.Equal((1.5, 4.25), (fractional.One(1).AsDouble, fractional.One(2).AsDouble));
        Assert.Equal(2.25, kindSize[5][1].One(7).AsDouble);            // a Double code: 7, double

        Assert.Equal("main", strings[(int)nameCountSeen[6][0].One(10).Varint]); // a text code: 10, an index
        IReadOnlyList<PbfReader.Field> count = nameCountSeen[6][1].One(2).Message;
        Assert.Equal((-3L, 10L), (count.One(1).SInt, count.One(2).SInt));
        IReadOnlyList<PbfReader.Field> days = nameCountSeen[6][2].One(2).Message;    // a date range: OLE days, not milliseconds
        Assert.Equal((43466L, 43831L), (days.One(1).SInt, days.One(2).SInt));
        Assert.Equal(7L, nameCountSeen[7][1].One(5).SInt);                         // an Integer code: 5, zigzag
        Assert.Equal(43466d, nameCountSeen[7][2].One(8).AsDouble);                // a date code: 8, OLE days

        Assert.Equal(Item(db, "main.graticula_test_offline_inspections").Blob, blob);
    }

    [Fact]
    public void The_protobuf_answer_is_not_changed_by_the_file_encoding()
    {
        // ADR-314's answer keeps what ArcGIS Online was seen to write: a date range in milliseconds (3), a whole Double
        // range in 12, and — since eecc9e09 (D-484 narrowed), merged after this test was written — a Double code as
        // observed, member 7, where it used to be Any.
        ContingentValuesPbfReader.Layer answer = ContingentValuesPbfReader.FromPbf(
            Graticula.Api.ArcGis.Pbf.ContingentValuesPbf.Write([Served()])).Single();

        Assert.Equal("Range 1546300800000..1577836800000", answer.Groups[1].Values.Single(v => v.Id == 6).Entries[2].ToString());
        Assert.Equal("Range 100..500", answer.Groups[0].Values.Single(v => v.Id == 3).Entries[1].ToString());
        Assert.Equal("Code 2.25", answer.Groups[0].Values.Single(v => v.Id == 5).Entries[1].ToString());
    }

    /// <summary>
    /// D-473: what the file holds is read back into the values it was written from — every member, a retired value, and
    /// dates back from OLE days — which is what an archive published from ArcGIS Pro goes through on import.
    /// </summary>
    [Fact]
    public void The_file_encoding_reads_back_into_the_values_it_was_written_from()
    {
        ContingentValues written = Definition();
        Dictionary<string, string> types = Served().Groups.SelectMany(g => g.Fields).DistinctBy(f => f.Name)
            .ToDictionary(f => f.Name, f => f.FieldType, StringComparer.Ordinal);

        IReadOnlyList<ContingentValue> read = Graticula.Api.ArcGis.Pbf.ContingentValuesPbf.ReadDefinition(
            Graticula.Api.ArcGis.Pbf.ContingentValuesPbf.WriteDefinition(Served()), written.Groups,
            column => types.GetValueOrDefault(column), hasSubtypes: false);

        Assert.Equal(written.Values.Count, read.Count);

        foreach (ContingentValue value in written.Values)
        {
            ContingentValue back = read.Single(v => v.Id == value.Id);
            Assert.Equal(value with { Entries = [] }, back with { Entries = [] });
            Assert.Equal(value.Entries, back.Entries);
        }
    }

    /// <summary>D-473: bytes that are not such a message are refused, never read as a wider value.</summary>
    [Theory]
    [InlineData("0A050A01", "runs past the end")]
    [InlineData("0A0B0A016712060A0422027000", "member 14")]
    [InlineData("0A0B0A017A12060A0422022000", "'z', which the table does not declare")]
    [InlineData("0A0B0A016712060A0422025005", "a string table of 0")]
    public void Bytes_that_are_not_contingent_values_are_refused(string hex, string why)
    {
        FormatException refused = Assert.Throws<FormatException>(() => Graticula.Api.ArcGis.Pbf.ContingentValuesPbf.ReadDefinition(
            Convert.FromHexString(hex), [new FieldGroup("g", true, ["kind"])], _ => "esriFieldTypeSmallInteger", hasSubtypes: false));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>D-473: on a layer with subtypes a value that names none is subtype 0, as proto3 leaves a 0 unwritten.</summary>
    [Fact]
    public void An_unwritten_subtype_is_subtype_zero_on_a_layer_with_subtypes()
    {
        byte[] blob = Convert.FromHexString("0A170A016712120A08080110042202200A0A06080222022002");

        IReadOnlyList<ContingentValue> read = Graticula.Api.ArcGis.Pbf.ContingentValuesPbf.ReadDefinition(
            blob, [new FieldGroup("g", true, ["kind"])], _ => "esriFieldTypeSmallInteger", hasSubtypes: true);

        Assert.Equal(2L, read.Single(v => v.Id == 1).Subtype);
        Assert.Equal(0L, read.Single(v => v.Id == 2).Subtype);
    }

    [Fact]
    public async Task A_layer_without_a_definition_is_written_as_before()
    {
        string path = await WriteAsync("cv-none.geodatabase");
        using SqliteConnection db = OfflineFixture.Open(path);

        (string definition, byte[]? blob) = Item(db, "main.graticula_test_offline_lines");
        Assert.Null(blob);
        Assert.DoesNotContain("FieldGroup", definition, StringComparison.Ordinal);
        Assert.Contains("<FilteredFieldNames xsi:type='typens:Names'></FilteredFieldNames><ReplicaTracked>false</ReplicaTracked>", definition, StringComparison.Ordinal);
        Assert.Equal(2L, OfflineFixture.Scalar(db, "select count(*) from GDB_Items where ContingentValues is not null"));
    }

    private static readonly OfflineRangeDomain SmallSize = new(OfflineFixture.Service + "_SmallSize", 0, 100);

    /// <summary>The points layer with subtypes on <c>count_</c> — one inheriting the field's domain, one with its own.</summary>
    private static OfflineSubtypes Subtypes() => new(
        "count_",
        2,
        [
            new OfflineSubtype(1, "One", [new OfflineSubtypeField("name", null, "first"), new OfflineSubtypeField("size_mm", OfflineFixture.Size, 150L)]),
            new OfflineSubtype(2, "Two", [new OfflineSubtypeField("size_mm", SmallSize, 7.5), new OfflineSubtypeField("seen", null, Jan2019)]),
        ]);

    /// <summary>D-600: the definition with each value naming a subtype.</summary>
    private static ContingentValuesDocument.ServedDefinition ServedWithSubtypes() =>
        ContingentValuesDocument.Serve(
            new LayerDefinition("points", "public", "points", "shape", 3857, "objectid", "objectid", isHosted: true),
            0, "points", "esriGeometryPoint", Described(),
            Definition() with { Values = [.. Definition().Values.Select(v => v with { Subtype = v.Id % 2 == 0 ? 2 : 1 })] })
        with { HasSubType = true };

    [Fact]
    public async Task A_layer_with_subtypes_carries_them_and_its_values_name_them()
    {
        // D-600: the subtypes as ArcGIS Pro 3.7 writes them in a dataset's definition (research note §7), and the values,
        // each naming one, in the blob.
        OfflineCopy copy = new(OfflineFixture.Service, "{}",
            [OfflineFixture.PointsLayer with { ContingentValues = ServedWithSubtypes(), Subtypes = Subtypes() }], null);
        string path = OfflineFixture.NewPath("cv-subtypes.geodatabase");
        await new SqliteMobileGeodatabaseWriter().WriteAsync(copy, path, CancellationToken.None);
        using SqliteConnection db = OfflineFixture.Open(path);

        (string definition, byte[]? blob) = Item(db, "main.graticula_test_offline_points");
        const string subtypes =
            "</ExtensionProperties><SubtypeFieldName>count_</SubtypeFieldName><DefaultSubtypeCode>2</DefaultSubtypeCode>"
            + "<Subtypes xsi:type='typens:ArrayOfSubtype'>"
            + "<Subtype xsi:type='typens:Subtype'><SubtypeName>One</SubtypeName><SubtypeCode>1</SubtypeCode><FieldInfos xsi:type='typens:ArrayOfSubtypeFieldInfo'>"
            + "<SubtypeFieldInfo xsi:type='typens:SubtypeFieldInfo'><FieldName>name</FieldName><DefaultValue xsi:type='xs:string'>first</DefaultValue></SubtypeFieldInfo>"
            + "<SubtypeFieldInfo xsi:type='typens:SubtypeFieldInfo'><FieldName>size_mm</FieldName><DomainName>graticula_test_offline_SizeRange</DomainName><DefaultValue xsi:type='xs:double'>150</DefaultValue></SubtypeFieldInfo>"
            + "</FieldInfos></Subtype>"
            + "<Subtype xsi:type='typens:Subtype'><SubtypeName>Two</SubtypeName><SubtypeCode>2</SubtypeCode><FieldInfos xsi:type='typens:ArrayOfSubtypeFieldInfo'>"
            + "<SubtypeFieldInfo xsi:type='typens:SubtypeFieldInfo'><FieldName>size_mm</FieldName><DomainName>graticula_test_offline_SmallSize</DomainName><DefaultValue xsi:type='xs:double'>7.5</DefaultValue></SubtypeFieldInfo>"
            + "<SubtypeFieldInfo xsi:type='typens:SubtypeFieldInfo'><FieldName>seen</FieldName><DefaultValue xsi:type='xs:dateTime'>2019-01-01T00:00:00</DefaultValue></SubtypeFieldInfo>"
            + "</FieldInfos></Subtype></Subtypes><ControllerMemberships";
        Assert.Contains(subtypes, definition, StringComparison.Ordinal);

        // Field Maps reads the values of a dataset that asks for this client, and of no older one (2026-12-31).
        Assert.Contains("<RequiredGeodatabaseClientVersion>12.3</RequiredGeodatabaseClientVersion>", definition, StringComparison.Ordinal);
        Assert.Contains("<FieldGroups xsi:type='typens:ArrayOfFieldGroup'>", definition, StringComparison.Ordinal);

        // The subtype's own domain is an item of the file, related to the dataset as the field's domains are.
        Assert.Equal(1L, OfflineFixture.Scalar(db, "select count(*) from GDB_Items where Name = 'graticula_test_offline_SmallSize'"));

        // Each value names its subtype: member 2, zigzag, as Pro wrote them (research note §7).
        Dictionary<int, long> named = PbfReader.Read(blob!).All(1)
            .SelectMany(g => g.Message.One(2).Message.All(1))
            .ToDictionary(v => (int)v.Message.One(1).Varint, v => (long)v.Message.One(2).Varint);
        Assert.Equal(7, named.Count);
        Assert.All(named, v => Assert.Equal(v.Key % 2 == 0 ? 4L : 2L, v.Value));
    }

    [Fact]
    public async Task A_layer_whose_subtypes_did_not_come_is_written_without_its_values()
    {
        // D-600: a definition that names subtypes is not written into a file that names none for them.
        OfflineCopy copy = new(OfflineFixture.Service, "{}", [OfflineFixture.PointsLayer with { ContingentValues = ServedWithSubtypes() }], null);
        string path = OfflineFixture.NewPath("cv-subtypes-absent.geodatabase");
        await new SqliteMobileGeodatabaseWriter().WriteAsync(copy, path, CancellationToken.None);
        using SqliteConnection db = OfflineFixture.Open(path);

        (string definition, byte[]? blob) = Item(db, "main.graticula_test_offline_points");
        Assert.Null(blob);
        Assert.DoesNotContain("FieldGroup", definition, StringComparison.Ordinal);
        Assert.DoesNotContain("<Subtypes", definition, StringComparison.Ordinal);
    }

    /// <summary>
    /// Writes a file with subtypes where ArcGIS Pro can read it, when <c>GRATICULA_OFFLINE_CHECK_DIR</c> names a folder — the
    /// oracle check of D-600 is <c>arcpy.da.ListSubtypes</c> and <c>arcpy.da.ListContingentValues</c>, run by hand on it.
    /// </summary>
    [Fact]
    public async Task OracleFileWithSubtypes()
    {
        string? folder = Environment.GetEnvironmentVariable("GRATICULA_OFFLINE_CHECK_DIR");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        string path = System.IO.Path.Combine(folder, "contingent-subtypes.geodatabase");
        if (System.IO.File.Exists(path))
        {
            System.IO.File.Delete(path);
        }

        OfflineCopy copy = new(OfflineFixture.Service, "{}",
            [OfflineFixture.PointsLayer with { ContingentValues = ServedWithSubtypes(), Subtypes = Subtypes() }], null);
        await new SqliteMobileGeodatabaseWriter().WriteAsync(copy, path, CancellationToken.None);
    }

    /// <summary>
    /// Writes the file where ArcGIS Pro can read it, when <c>GRATICULA_OFFLINE_CHECK_DIR</c> names a folder — the oracle
    /// check of D-472 is <c>arcpy.da.ListContingentValues</c>, run by hand on it.
    /// </summary>
    [Fact]
    public async Task OracleFile()
    {
        string? folder = Environment.GetEnvironmentVariable("GRATICULA_OFFLINE_CHECK_DIR");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        string path = System.IO.Path.Combine(folder, "contingent.geodatabase");
        if (System.IO.File.Exists(path))
        {
            System.IO.File.Delete(path);
        }

        await new SqliteMobileGeodatabaseWriter().WriteAsync(Copy(), path, CancellationToken.None);
    }
}
