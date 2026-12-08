using Geopilot.Pipeline.Processes.XtfDiff;
using Microsoft.Data.Sqlite;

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
