using Geopilot.Pipeline.Processes.XtfDiff;
using Microsoft.Data.Sqlite;
using System.Buffers.Binary;

namespace Geopilot.Pipeline.Test.Processes;

[TestClass]
public class DiffGpkgWriterTest
{
    private const string GeometryTypesExtension = "http://www.geopackage.org/spec/#extension_geometry_types";

    private static readonly string[] ValueColumns = ["oid TEXT", "changeType TEXT", "valueType TEXT", "interlisName TEXT", "attributePath TEXT", "oldValue TEXT", "newValue TEXT", "objectChangeType TEXT"];

    private string gpkgPath;

    public TestContext TestContext { get; set; }

    [TestInitialize]
    public void SetUp()
    {
        gpkgPath = Path.Combine(Path.GetTempPath(), $"DiffGpkgWriterTest_{Guid.NewGuid()}.gpkg");
    }

    [TestCleanup]
    public void CleanUp()
    {
        // Fails while a connection still holds the file, as the pipeline could then not delete its working directory.
        File.Delete(gpkgPath);
    }

    [TestMethod]
    public async Task WritesTheRequiredPartsOfAGeoPackage()
    {
        await WriteAsync(await ReadChangesAsync("xtfDiffToolDiff.json"));

        CollectionAssert.AreEqual(new[] { "1196444487" }, await ReadLinesAsync(query => query.CommandText = "PRAGMA application_id"));
        CollectionAssert.AreEqual(new[] { "10400" }, await ReadLinesAsync(query => query.CommandText = "PRAGMA user_version"));
        CollectionAssert.AreEqual(
            new[]
            {
                "-1|Undefined Cartesian SRS|NONE|-1",
                "0|Undefined geographic SRS|NONE|0",
                "2056|CH1903+ / LV95|EPSG|2056",
                "4326|WGS 84 geodetic|EPSG|4326",
            },
            await ReadLinesAsync(query => query.CommandText = "SELECT srs_id, srs_name, organization, organization_coordsys_id FROM gpkg_spatial_ref_sys ORDER BY srs_id"));

        var definitionsOfIli2db = await ReadLinesAsync(
            Path.Combine("TestData", "Ilitools", "data.gpkg"),
            query => query.CommandText = "SELECT srs_id, definition FROM gpkg_spatial_ref_sys WHERE srs_id IN (2056, 4326) ORDER BY srs_id");
        string[] definitions = ["-1|undefined", "0|undefined", .. definitionsOfIli2db];
        CollectionAssert.AreEqual(
            definitions,
            await ReadLinesAsync(query => query.CommandText = "SELECT srs_id, definition FROM gpkg_spatial_ref_sys ORDER BY srs_id"),
            "LV95 and WGS 84 have the WKT that ili2db writes.");

        CollectionAssert.AreEqual(
            new[]
            {
                "new_lines|features|new_lines|2056",
                "new_points|features|new_points|2056",
                "new_polygons|features|new_polygons|2056",
                "no_location|attributes|no_location|NULL",
                "old_lines|features|old_lines|2056",
                "old_points|features|old_points|2056",
                "old_polygons|features|old_polygons|2056",
            },
            await ReadLinesAsync(query => query.CommandText = "SELECT table_name, data_type, identifier, srs_id FROM gpkg_contents ORDER BY table_name"));
        CollectionAssert.AreEqual(
            new[]
            {
                "new_lines|geom|MULTICURVE|2056|0|0",
                "new_points|geom|MULTIPOINT|2056|0|0",
                "new_polygons|geom|MULTISURFACE|2056|0|0",
                "old_lines|geom|MULTICURVE|2056|0|0",
                "old_points|geom|MULTIPOINT|2056|0|0",
                "old_polygons|geom|MULTISURFACE|2056|0|0",
            },
            await ReadLinesAsync(query => query.CommandText = "SELECT table_name, column_name, geometry_type_name, srs_id, z, m FROM gpkg_geometry_columns ORDER BY table_name"));
        CollectionAssert.AreEqual(
            new[]
            {
                $"new_lines|geom|gpkg_geom_MULTICURVE|{GeometryTypesExtension}|read-write",
                $"new_polygons|geom|gpkg_geom_MULTISURFACE|{GeometryTypesExtension}|read-write",
                $"old_lines|geom|gpkg_geom_MULTICURVE|{GeometryTypesExtension}|read-write",
                $"old_polygons|geom|gpkg_geom_MULTISURFACE|{GeometryTypesExtension}|read-write",
            },
            await ReadLinesAsync(query => query.CommandText = "SELECT table_name, column_name, extension_name, definition, scope FROM gpkg_extensions ORDER BY table_name"));

        CollectionAssert.AreEqual(new[] { "ok" }, await ReadLinesAsync(query => query.CommandText = "PRAGMA integrity_check"));
        CollectionAssert.AreEqual(Array.Empty<string>(), await ReadLinesAsync(query => query.CommandText = "PRAGMA foreign_key_check"));
    }

    [TestMethod]
    public async Task WritesEveryTableAndAChangeWithoutLocationIntoNoLocation()
    {
        await WriteAsync(await ReadChangesAsync("withoutLocations.json"));

        foreach (var (table, geometryType) in new[] { ("old_points", "MULTIPOINT"), ("old_lines", "MULTICURVE"), ("old_polygons", "MULTISURFACE"), ("new_points", "MULTIPOINT"), ("new_lines", "MULTICURVE"), ("new_polygons", "MULTISURFACE") })
        {
            string[] featureColumns = ["fid INTEGER", $"geom {geometryType}", .. ValueColumns];
            CollectionAssert.AreEqual(featureColumns, await ReadColumnsAsync(table), table);
        }

        string[] noLocationColumns = ["fid INTEGER", .. ValueColumns];
        CollectionAssert.AreEqual(noLocationColumns, await ReadColumnsAsync("no_location"), "no_location");

        CollectionAssert.AreEqual(
            new[] { new Row("no_location", 1, null, "parcel", "changed", "attribute", "DMAV_Grundstuecke_V1_0.Grundstuecke.Grundstueck", "Nummer", "1132", "320", "changed") },
            await ReadRowsAsync());
    }

    [TestMethod]
    public async Task WritesListsAndStructuresAsCompactJson()
    {
        await WriteAsync(await ReadChangesAsync("changes.json"));

        var rows = await ReadRowsAsync();
        Assert.AreEqual("""["old-boundary-point"]""", rows.Single(row => row.Oid == "update").OldValue);
        var structures = rows.Single(row => row.Oid == "nested");
        Assert.AreEqual("""[{"Text":"CAIMAN"},{"Text":"SNAKE"}]""", structures.OldValue);
        Assert.AreEqual("""[{"Text":"SNAKE"},{"Text":"Bär"}]""", structures.NewValue);
    }

    [TestMethod]
    public async Task NamesTheChangeTypeOfTheObject()
    {
        await WriteAsync(
            [
                Change("a", DiffChangeType.Added, DiffValueType.Object),
                Change("b", DiffChangeType.Added, DiffValueType.Geometry),
                Change("c", DiffChangeType.Deleted, DiffValueType.Attribute),
                Change("c", DiffChangeType.Deleted, DiffValueType.Object),
            ]);

        // The attribute of c comes before the change of its object, so the type of the object is taken from the whole diff.
        CollectionAssert.AreEqual(
            new[] { "a|added|object|added", "b|added|geometry|changed", "c|deleted|attribute|deleted", "c|deleted|object|deleted" },
            (await ReadRowsAsync()).Select(row => $"{row.Oid}|{row.ChangeType}|{row.ValueType}|{row.ObjectChangeType}").ToArray());
    }

    [TestMethod]
    public async Task CopiesEachPartOfTheExactLocationsIntoTheTableOfItsKind()
    {
        var changes = await ReadChangesAsync("xtfDiffToolDiff.json");

        await WriteAsync(changes);

        var rows = await ReadRowsAsync();
        CollectionAssert.AreEqual(
            new[] { "new_lines 2", "new_points 7", "new_polygons 4", "no_location 24", "old_lines 2", "old_points 7", "old_polygons 4" },
            rows.GroupBy(row => row.Table).Select(table => $"{table.Key} {table.Count()}").ToArray());

        var withoutLocation = changes.Where(change => change.OldExactLocation is null && change.NewExactLocation is null);
        var expected = ExpectedRowsOfGolden("old", changes, change => change.OldExactLocation)
            .Concat(ExpectedRowsOfGolden("new", changes, change => change.NewExactLocation))
            .Concat(withoutLocation.Select((change, index) => ExpectedRow("no_location", index + 1, null, change, changes)))
            .OrderBy(row => row.Table, StringComparer.Ordinal)
            .ThenBy(row => row.Fid)
            .ToArray();
        CollectionAssert.AreEqual(expected, rows);
    }

    [TestMethod]
    public async Task CopiesPartsOfEitherByteOrderUnchanged()
    {
        var arc = Line(8, bigEndian: true, 2600000, 1200000, 2600005, 1200005, 2600010, 1200000);
        var chord = Line(2, bigEndian: false, 2600010, 1200000, 2600000, 1200000);
        var oldSurface = Collection(10, bigEndian: true, Collection(9, bigEndian: false, arc, chord));
        var newLine = Line(2, bigEndian: false, 2600000, 1200000, 2600010, 1200000);
        var newArc = Line(8, bigEndian: true, 2600010, 1200000, 2600015, 1200005, 2600020, 1200000);
        var newCurves = Collection(11, bigEndian: true, newLine, newArc);

        await WriteAsync([Change("d", DiffChangeType.Changed, DiffValueType.Geometry) with { OldExactLocation = oldSurface, NewExactLocation = newCurves }]);

        CollectionAssert.AreEqual(
            new[] { $"new_lines {Convert.ToHexString(Gpkg(11, newLine, newArc))}", $"old_polygons {Convert.ToHexString(Gpkg(12, oldSurface))}" },
            Geometries(await ReadRowsAsync()));
    }

    [TestMethod]
    public async Task SplitsACollectionByKind()
    {
        var point = Point(2600000, 1200000, bigEndian: false);
        var arc = Line(8, bigEndian: false, 2600000, 1200000, 2600005, 1200005, 2600010, 1200000);
        var surface = Collection(10, bigEndian: false, Line(8, bigEndian: false, 2600000, 1200000, 2600010, 1200000, 2600000, 1200000));

        await WriteAsync([Change("e", DiffChangeType.Added, DiffValueType.Object) with { NewExactLocation = Collection(7, bigEndian: false, point, arc, surface) }]);

        CollectionAssert.AreEqual(
            new[] { $"new_lines {Convert.ToHexString(Gpkg(11, arc))}", $"new_points {Convert.ToHexString(Gpkg(4, point))}", $"new_polygons {Convert.ToHexString(Gpkg(12, surface))}" },
            Geometries(await ReadRowsAsync()));
    }

    [TestMethod]
    public async Task MergesTheSurfacesOfACollectionIntoOneMultiSurface()
    {
        var polygon = Polygon(bigEndian: false, [2600000, 1200000, 2600010, 1200000, 2600010, 1200010, 2600000, 1200000]);
        var firstCurved = Collection(10, bigEndian: false, Line(8, bigEndian: false, 2600020, 1200000, 2600030, 1200000, 2600020, 1200000));
        var secondCurved = Collection(10, bigEndian: false, Line(8, bigEndian: false, 2600040, 1200000, 2600050, 1200000, 2600040, 1200000));
        var collection = Collection(7, bigEndian: false, Collection(12, bigEndian: false, polygon, firstCurved), secondCurved);

        await WriteAsync([Change("f", DiffChangeType.Added, DiffValueType.Object) with { NewExactLocation = collection }]);

        CollectionAssert.AreEqual(
            new[] { $"new_polygons {Convert.ToHexString(Gpkg(12, polygon, firstCurved, secondCurved))}" },
            Geometries(await ReadRowsAsync()));
    }

    [TestMethod]
    public async Task PutsALocationOfOneStateOnlyIntoTheTablesOfThatState()
    {
        var point = Point(2600000, 1200000, bigEndian: false);

        await WriteAsync([Change("g", DiffChangeType.Added, DiffValueType.Geometry) with { NewExactLocation = point }]);

        CollectionAssert.AreEqual(new[] { $"new_points {Convert.ToHexString(Gpkg(4, point))}" }, Geometries(await ReadRowsAsync()));
    }

    [TestMethod]
    public async Task PutsAChangeWithAnEmptyLocationIntoNoLocation()
    {
        await WriteAsync([Change("h", DiffChangeType.Added, DiffValueType.Geometry) with { NewExactLocation = Collection(7, bigEndian: false) }]);

        CollectionAssert.AreEqual(new[] { "no_location NULL" }, Geometries(await ReadRowsAsync()));
    }

    [TestMethod]
    [DataRow("01E90300000000000020D6434100000000804F32410000000000007940", "1001", DisplayName = "POINT Z")]
    [DataRow("01010000000000000020D643", "ends", DisplayName = "Cut off")]
    [DataRow("010200000000000010", "ends", DisplayName = "Count beyond the bytes")]
    [DataRow("02010000000000000020D6434100000000804F3241", "byte order", DisplayName = "Unknown byte order")]
    [DataRow("01010000000000000020D6434100000000804F324100", "after", DisplayName = "Byte after the geometry")]
    public async Task RejectsAnUnreadableLocationWithoutWritingAFile(string hex, string cause)
    {
        var change = Change("i", DiffChangeType.Changed, DiffValueType.Geometry) with { NewExactLocation = Convert.FromHexString(hex) };

        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WriteAsync([change]));

        StringAssert.Contains(exception.Message, cause);
        Assert.IsFalse(File.Exists(gpkgPath), "An unreadable location leaves no file behind.");
    }

    [TestMethod]
    public async Task RejectsALocationNestedTooDeeplyWithoutWritingAFile()
    {
        // 40 levels still fit on the stack. Thousands would overflow it and end the whole process.
        var nested = Enumerable.Range(0, 40).Aggregate(Point(2600000, 1200000, bigEndian: false), (inner, _) => Collection(7, bigEndian: false, inner));
        var change = Change("j", DiffChangeType.Changed, DiffValueType.Geometry) with { NewExactLocation = nested };

        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WriteAsync([change]));

        StringAssert.Contains(exception.Message, "deeper");
        Assert.IsFalse(File.Exists(gpkgPath), "A location nested too deeply leaves no file behind.");
    }

    // The golden diff has only little endian and no GEOMETRYCOLLECTION, so the type at the top decides the table.
    private static IEnumerable<Row> ExpectedRowsOfGolden(string state, IReadOnlyList<DiffChange> changes, Func<DiffChange, byte[]?> exactLocationOf) =>
        changes
            .SelectMany(change => exactLocationOf(change) is { } wkb ? new[] { (Change: change, Wkb: wkb) } : [])
            .GroupBy(located => $"{state}_{KindOfGolden(located.Wkb).Table}")
            .SelectMany(table => table.Select((located, index) => ExpectedRow(table.Key, index + 1, Convert.ToHexString(ExpectedGeometryOfGolden(located.Wkb)), located.Change, changes)));

    // A single type becomes a multi type with one part, a multi type keeps its count and its parts.
    private static byte[] ExpectedGeometryOfGolden(byte[] wkb)
    {
        var (_, multiType, isMulti) = KindOfGolden(wkb);
        return isMulti ? GpkgWithCount(multiType, BinaryPrimitives.ReadUInt32LittleEndian(wkb.AsSpan(5, 4)), wkb[9..]) : Gpkg(multiType, wkb);
    }

    private static (string Table, uint MultiType, bool IsMulti) KindOfGolden(byte[] wkb) =>
        BinaryPrimitives.ReadUInt32LittleEndian(wkb.AsSpan(1, 4)) switch
        {
            1 => ("points", 4, false),
            4 => ("points", 4, true),
            2 or 8 or 9 => ("lines", 11, false),
            5 or 11 => ("lines", 11, true),
            3 or 10 => ("polygons", 12, false),
            6 or 12 => ("polygons", 12, true),
            var type => throw new InvalidOperationException($"The golden diff has the unexpected WKB type {type}."),
        };

    private static Row ExpectedRow(string table, long fid, string? geom, DiffChange change, IReadOnlyList<DiffChange> changes)
    {
        var objectChange = changes.FirstOrDefault(other => other.ObjectId == change.ObjectId && other.ValueType == DiffValueType.Object);
        return new Row(
            table,
            fid,
            geom,
            change.ObjectId,
            change.ChangeType.ToString().ToLowerInvariant(),
            change.ValueType.ToString().ToLowerInvariant(),
            change.InterlisName,
            change.AttributePath,
            change.OldValue,
            change.NewValue,
            (objectChange?.ChangeType ?? DiffChangeType.Changed).ToString().ToLowerInvariant());
    }

    private static string[] Geometries(IEnumerable<Row> rows) => rows.Select(row => $"{row.Table} {row.Geom ?? "NULL"}").ToArray();

    private static byte[] Point(double x, double y, bool bigEndian) => [.. Head(1, bigEndian), .. DoubleBytes(x, bigEndian), .. DoubleBytes(y, bigEndian)];

    private static byte[] Line(uint type, bool bigEndian, params double[] xy) => [.. Head(type, bigEndian), .. Points(bigEndian, xy)];

    private static byte[] Polygon(bool bigEndian, params double[][] rings) =>
        [.. Head(3, bigEndian), .. UIntBytes((uint)rings.Length, bigEndian), .. rings.SelectMany(ring => Points(bigEndian, ring))];

    private static byte[] Collection(uint type, bool bigEndian, params byte[][] parts) =>
        [.. Head(type, bigEndian), .. UIntBytes((uint)parts.Length, bigEndian), .. parts.SelectMany(part => part)];

    private static byte[] Gpkg(uint multiType, params byte[][] parts) => GpkgWithCount(multiType, (uint)parts.Length, [.. parts.SelectMany(part => part)]);

    // The GeoPackage header has the magic GP, version 0, the flags for little endian without envelope and SRS 2056.
    private static byte[] GpkgWithCount(uint multiType, uint count, byte[] parts) =>
        [0x47, 0x50, 0x00, 0x01, 0x08, 0x08, 0x00, 0x00, .. Head(multiType, bigEndian: false), .. UIntBytes(count, bigEndian: false), .. parts];

    private static byte[] Points(bool bigEndian, double[] xy) =>
        [.. UIntBytes((uint)(xy.Length / 2), bigEndian), .. xy.SelectMany(coordinate => DoubleBytes(coordinate, bigEndian))];

    private static byte[] Head(uint type, bool bigEndian) => [bigEndian ? (byte)0 : (byte)1, .. UIntBytes(type, bigEndian)];

    private static byte[] UIntBytes(uint value, bool bigEndian)
    {
        var bytes = new byte[4];
        if (bigEndian)
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);

        return bytes;
    }

    private static byte[] DoubleBytes(double value, bool bigEndian)
    {
        var bytes = new byte[8];
        if (bigEndian)
            BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
        else
            BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);

        return bytes;
    }

    private static DiffChange Change(string oid, DiffChangeType changeType, DiffValueType valueType) => new()
    {
        Id = oid,
        ObjectId = oid,
        ChangeType = changeType,
        ValueType = valueType,
        InterlisName = "DiffToolTest.TypesTopic.NestedTypes",
    };

    private static string? Text(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private Task WriteAsync(IReadOnlyList<DiffChange> changes) =>
        DiffGpkgWriter.WriteAsync(changes, new PipelineFile(gpkgPath, "diff.gpkg"), TestContext.CancellationToken);

    private Task<IReadOnlyList<DiffChange>> ReadChangesAsync(string fixture) =>
        DiffFileReader.ReadAsync(new PipelineFile(Path.Combine("TestData", "XtfDiffVisualization", fixture), fixture), TestContext.CancellationToken);

    private Task<Row[]> ReadRowsAsync() => QueryAsync(
        gpkgPath,
        query => query.CommandText = """
            SELECT 'old_points', fid, geom, oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType FROM old_points
            UNION ALL SELECT 'old_lines', fid, geom, oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType FROM old_lines
            UNION ALL SELECT 'old_polygons', fid, geom, oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType FROM old_polygons
            UNION ALL SELECT 'new_points', fid, geom, oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType FROM new_points
            UNION ALL SELECT 'new_lines', fid, geom, oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType FROM new_lines
            UNION ALL SELECT 'new_polygons', fid, geom, oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType FROM new_polygons
            UNION ALL SELECT 'no_location', fid, NULL, oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType FROM no_location
            ORDER BY 1, 2
            """,
        reader => new Row(
            reader.GetString(0),
            reader.GetInt64(1),
            reader.IsDBNull(2) ? null : Convert.ToHexString(reader.GetFieldValue<byte[]>(2)),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            Text(reader, 7),
            Text(reader, 8),
            Text(reader, 9),
            reader.GetString(10)));

    private Task<string[]> ReadColumnsAsync(string table) => QueryAsync(
        gpkgPath,
        query =>
        {
            query.CommandText = "SELECT name || ' ' || type FROM pragma_table_info($table) ORDER BY cid";
            query.Parameters.AddWithValue("$table", table);
        },
        reader => reader.GetString(0));

    private Task<string[]> ReadLinesAsync(Action<SqliteCommand> setQuery) => ReadLinesAsync(gpkgPath, setQuery);

    private Task<string[]> ReadLinesAsync(string path, Action<SqliteCommand> setQuery) => QueryAsync(
        path,
        setQuery,
        reader => string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(ordinal => Text(reader, ordinal) ?? "NULL")));

    private async Task<T[]> QueryAsync<T>(string path, Action<SqliteCommand> setQuery, Func<SqliteDataReader, T> readRow)
    {
        // Pooling off, so that TestCleanup can delete the file.
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.CancellationToken);
        await using var query = connection.CreateCommand();
        setQuery(query);
        await using var reader = await query.ExecuteReaderAsync(TestContext.CancellationToken);

        var rows = new List<T>();
        while (await reader.ReadAsync(TestContext.CancellationToken))
            rows.Add(readRow(reader));

        return [.. rows];
    }

    /// <summary>
    /// One row of a table of the GeoPackage, with the geometry as hex.
    /// </summary>
    private sealed record Row(string Table, long Fid, string? Geom, string Oid, string ChangeType, string ValueType, string InterlisName, string? AttributePath, string? OldValue, string? NewValue, string ObjectChangeType);
}
