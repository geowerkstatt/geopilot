using Geopilot.PipelineCore.Pipeline;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Geopilot.Pipeline.Processes.XtfDiff;

/// <summary>
/// Writes the diff of the XTF-Diff-Tool as a GeoPackage 1.4 in LV95, so the changes can be looked at in a GIS.
/// </summary>
internal static class DiffGpkgWriter
{
    // shortcut: no spatial index, QGIS shows the layers without one; add it if large diffs get slow.
    private const string Schema = """
        PRAGMA application_id = 1196444487;
        PRAGMA user_version = 10400;
        CREATE TABLE gpkg_spatial_ref_sys (srs_name TEXT NOT NULL, srs_id INTEGER NOT NULL PRIMARY KEY, organization TEXT NOT NULL, organization_coordsys_id INTEGER NOT NULL, definition TEXT NOT NULL, description TEXT);
        CREATE TABLE gpkg_contents (table_name TEXT NOT NULL PRIMARY KEY, data_type TEXT NOT NULL, identifier TEXT UNIQUE, description TEXT DEFAULT '', last_change DATETIME NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')), min_x DOUBLE, min_y DOUBLE, max_x DOUBLE, max_y DOUBLE, srs_id INTEGER, CONSTRAINT fk_gc_r_srs_id FOREIGN KEY (srs_id) REFERENCES gpkg_spatial_ref_sys(srs_id));
        CREATE TABLE gpkg_geometry_columns (table_name TEXT NOT NULL, column_name TEXT NOT NULL, geometry_type_name TEXT NOT NULL, srs_id INTEGER NOT NULL, z TINYINT NOT NULL, m TINYINT NOT NULL, CONSTRAINT pk_geom_cols PRIMARY KEY (table_name, column_name), CONSTRAINT uk_gc_table_name UNIQUE (table_name), CONSTRAINT fk_gc_tn FOREIGN KEY (table_name) REFERENCES gpkg_contents(table_name), CONSTRAINT fk_gc_srs FOREIGN KEY (srs_id) REFERENCES gpkg_spatial_ref_sys (srs_id));
        CREATE TABLE gpkg_extensions (table_name TEXT, column_name TEXT, extension_name TEXT NOT NULL, definition TEXT NOT NULL, scope TEXT NOT NULL, CONSTRAINT ge_tce UNIQUE (table_name, column_name, extension_name));

        INSERT INTO gpkg_spatial_ref_sys (srs_name, srs_id, organization, organization_coordsys_id, definition) VALUES
            ('Undefined Cartesian SRS', -1, 'NONE', -1, 'undefined'),
            ('Undefined geographic SRS', 0, 'NONE', 0, 'undefined'),
            ('WGS 84 geodetic', 4326, 'EPSG', 4326, 'GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563,AUTHORITY["EPSG","7030"]],AUTHORITY["EPSG","6326"]],PRIMEM["Greenwich",0,AUTHORITY["EPSG","8901"]],UNIT["degree",0.0174532925199433,AUTHORITY["EPSG","9122"]],AUTHORITY["EPSG","4326"]]'),
            ('CH1903+ / LV95', 2056, 'EPSG', 2056, 'PROJCS["CH1903+ / LV95",GEOGCS["CH1903+",DATUM["CH1903+",SPHEROID["Bessel 1841",6377397.155,299.1528128,AUTHORITY["EPSG","7004"]],TOWGS84[674.374,15.056,405.346,0,0,0,0],AUTHORITY["EPSG","6150"]],PRIMEM["Greenwich",0,AUTHORITY["EPSG","8901"]],UNIT["degree",0.0174532925199433,AUTHORITY["EPSG","9122"]],AUTHORITY["EPSG","4150"]],PROJECTION["Hotine_Oblique_Mercator_Azimuth_Center"],PARAMETER["latitude_of_center",46.95240555555556],PARAMETER["longitude_of_center",7.439583333333333],PARAMETER["azimuth",90],PARAMETER["rectified_grid_angle",90],PARAMETER["scale_factor",1],PARAMETER["false_easting",2600000],PARAMETER["false_northing",1200000],UNIT["metre",1,AUTHORITY["EPSG","9001"]],AXIS["Y",EAST],AXIS["X",NORTH],AUTHORITY["EPSG","2056"]]');

        CREATE TABLE old_points (fid INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, geom MULTIPOINT, oid TEXT NOT NULL, changeType TEXT NOT NULL, valueType TEXT NOT NULL, interlisName TEXT NOT NULL, attributePath TEXT, oldValue TEXT, newValue TEXT, objectChangeType TEXT NOT NULL);
        CREATE TABLE old_lines (fid INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, geom MULTICURVE, oid TEXT NOT NULL, changeType TEXT NOT NULL, valueType TEXT NOT NULL, interlisName TEXT NOT NULL, attributePath TEXT, oldValue TEXT, newValue TEXT, objectChangeType TEXT NOT NULL);
        CREATE TABLE old_polygons (fid INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, geom MULTISURFACE, oid TEXT NOT NULL, changeType TEXT NOT NULL, valueType TEXT NOT NULL, interlisName TEXT NOT NULL, attributePath TEXT, oldValue TEXT, newValue TEXT, objectChangeType TEXT NOT NULL);
        CREATE TABLE new_points (fid INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, geom MULTIPOINT, oid TEXT NOT NULL, changeType TEXT NOT NULL, valueType TEXT NOT NULL, interlisName TEXT NOT NULL, attributePath TEXT, oldValue TEXT, newValue TEXT, objectChangeType TEXT NOT NULL);
        CREATE TABLE new_lines (fid INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, geom MULTICURVE, oid TEXT NOT NULL, changeType TEXT NOT NULL, valueType TEXT NOT NULL, interlisName TEXT NOT NULL, attributePath TEXT, oldValue TEXT, newValue TEXT, objectChangeType TEXT NOT NULL);
        CREATE TABLE new_polygons (fid INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, geom MULTISURFACE, oid TEXT NOT NULL, changeType TEXT NOT NULL, valueType TEXT NOT NULL, interlisName TEXT NOT NULL, attributePath TEXT, oldValue TEXT, newValue TEXT, objectChangeType TEXT NOT NULL);
        CREATE TABLE no_location (fid INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, oid TEXT NOT NULL, changeType TEXT NOT NULL, valueType TEXT NOT NULL, interlisName TEXT NOT NULL, attributePath TEXT, oldValue TEXT, newValue TEXT, objectChangeType TEXT NOT NULL);

        INSERT INTO gpkg_contents (table_name, data_type, identifier, srs_id) VALUES
            ('old_points', 'features', 'old_points', 2056),
            ('old_lines', 'features', 'old_lines', 2056),
            ('old_polygons', 'features', 'old_polygons', 2056),
            ('new_points', 'features', 'new_points', 2056),
            ('new_lines', 'features', 'new_lines', 2056),
            ('new_polygons', 'features', 'new_polygons', 2056),
            ('no_location', 'attributes', 'no_location', NULL);
        INSERT INTO gpkg_geometry_columns (table_name, column_name, geometry_type_name, srs_id, z, m) VALUES
            ('old_points', 'geom', 'MULTIPOINT', 2056, 0, 0),
            ('old_lines', 'geom', 'MULTICURVE', 2056, 0, 0),
            ('old_polygons', 'geom', 'MULTISURFACE', 2056, 0, 0),
            ('new_points', 'geom', 'MULTIPOINT', 2056, 0, 0),
            ('new_lines', 'geom', 'MULTICURVE', 2056, 0, 0),
            ('new_polygons', 'geom', 'MULTISURFACE', 2056, 0, 0);
        INSERT INTO gpkg_extensions (table_name, column_name, extension_name, definition, scope) VALUES
            ('old_lines', 'geom', 'gpkg_geom_MULTICURVE', 'http://www.geopackage.org/spec/#extension_geometry_types', 'read-write'),
            ('old_polygons', 'geom', 'gpkg_geom_MULTISURFACE', 'http://www.geopackage.org/spec/#extension_geometry_types', 'read-write'),
            ('new_lines', 'geom', 'gpkg_geom_MULTICURVE', 'http://www.geopackage.org/spec/#extension_geometry_types', 'read-write'),
            ('new_polygons', 'geom', 'gpkg_geom_MULTISURFACE', 'http://www.geopackage.org/spec/#extension_geometry_types', 'read-write');
        """;

    private const string InsertIntoNoLocation = """
        INSERT INTO no_location (oid, changeType, valueType, interlisName, attributePath, oldValue, newValue, objectChangeType)
        VALUES ($oid, $changeType, $valueType, $interlisName, $attributePath, $oldValue, $newValue, $objectChangeType)
        """;

    /// <summary>
    /// Writes the changes into a new GeoPackage at the local path of <paramref name="gpkg"/>, one row per change
    /// in the order of the diff.
    /// </summary>
    /// <param name="changes">The changes as <see cref="DiffFileReader"/> reads them.</param>
    /// <param name="gpkg">The file to create, which must not exist yet.</param>
    /// <param name="cancellationToken">Cancels the writing.</param>
    public static async Task WriteAsync(IReadOnlyList<DiffChange> changes, IPipelineFile gpkg, CancellationToken cancellationToken)
    {
        var changeTypesOfObjects = FindChangeTypesOfObjects(changes);
        var path = await gpkg.GetLocalPathAsync(cancellationToken);

        await using var connection = new SqliteConnection(BuildConnectionString(path));
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var schema = connection.CreateCommand())
        {
            schema.CommandText = Schema;
            await schema.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var insertIntoNoLocation = connection.CreateCommand();
        insertIntoNoLocation.CommandText = InsertIntoNoLocation;
        foreach (var change in changes)
        {
            Bind(insertIntoNoLocation, change, changeTypesOfObjects.GetValueOrDefault(change.ObjectId, DiffChangeType.Changed));
            await insertIntoNoLocation.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Finds for each object the change type of its change with <see cref="DiffValueType.Object"/>, so that a
    /// geometry added to a changed object shows as changed and not as added.
    /// </summary>
    private static Dictionary<string, DiffChangeType> FindChangeTypesOfObjects(IReadOnlyList<DiffChange> changes)
    {
        var changeTypesOfObjects = new Dictionary<string, DiffChangeType>();
        foreach (var change in changes.Where(change => change.ValueType == DiffValueType.Object))
            changeTypesOfObjects.TryAdd(change.ObjectId, change.ChangeType);

        return changeTypesOfObjects;
    }

    private static void Bind(SqliteCommand insert, DiffChange change, DiffChangeType objectChangeType)
    {
        insert.Parameters.Clear();
        insert.Parameters.AddWithValue("$oid", change.ObjectId);
        insert.Parameters.AddWithValue("$changeType", JsonValue(change.ChangeType));
        insert.Parameters.AddWithValue("$valueType", JsonValue(change.ValueType));
        insert.Parameters.AddWithValue("$interlisName", change.InterlisName);
        insert.Parameters.AddWithValue("$attributePath", (object?)change.AttributePath ?? DBNull.Value);
        insert.Parameters.AddWithValue("$oldValue", (object?)change.OldValue ?? DBNull.Value);
        insert.Parameters.AddWithValue("$newValue", (object?)change.NewValue ?? DBNull.Value);
        insert.Parameters.AddWithValue("$objectChangeType", JsonValue(objectChangeType));
    }

    // The values as the JSON of the tool spells them, for example "added" or "geometry".
    private static string JsonValue<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static string BuildConnectionString(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,

        // Pooling off: a pooled connection keeps the file open after disposal, so the pipeline could not delete its working directory.
        Pooling = false,
    }.ToString();
}
