using System.Buffers.Binary;

namespace Geopilot.Pipeline.Processes.XtfDiff;

/// <summary>
/// Reads the structure of an ISO WKB in 2D and writes GeoPackage geometries from its parts. It computes no
/// geometry: every part keeps its bytes, and with them its arcs and its byte order.
/// </summary>
internal static class GpkgGeometry
{
    // The XTF-Diff-Tool nests a few levels. A WKB nested thousands of levels deep would overflow the stack, which
    // ends the whole process instead of only leaving the GeoPackage out.
    private const int MaxDepth = 32;

    // The magic GP, version 0, the flags for little endian without envelope and SRS 2056.
    private static readonly byte[] Header = [0x47, 0x50, 0x00, 0x01, 0x08, 0x08, 0x00, 0x00];

    /// <summary>
    /// Splits the WKB into its points, curves and surfaces, in their order and byte for byte. The multi types and
    /// <c>GEOMETRYCOLLECTION</c> are split into their parts, a <c>COMPOUNDCURVE</c> or <c>CURVEPOLYGON</c> stays
    /// one part.
    /// </summary>
    /// <exception cref="InvalidDataException">The WKB has a type other than the 2D types of the XTF-Diff-Tool,
    /// an unknown byte order, nests deeper than 32 levels, ends early or has bytes after its geometry.</exception>
    public static IReadOnlyList<WkbPart> Split(byte[] wkb)
    {
        var parts = new List<WkbPart>();
        var end = Split(wkb, 0, parts, 0);
        if (end < wkb.Length)
            throw new InvalidDataException($"The WKB has {wkb.Length - end} byte(s) after its geometry.");

        return parts;
    }

    /// <summary>
    /// Writes the parts as one GeoPackage geometry with SRS 2056 of the multi type of their kind:
    /// <c>MULTIPOINT</c>, <c>MULTICURVE</c> or <c>MULTISURFACE</c>.
    /// </summary>
    public static byte[] ToMulti(GeometryKind kind, IReadOnlyList<ReadOnlyMemory<byte>> parts)
    {
        var multi = new byte[Header.Length + 9 + parts.Sum(part => part.Length)];
        Header.CopyTo(multi, 0);
        multi[Header.Length] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(multi.AsSpan(Header.Length + 1), MultiTypeOf(kind));
        BinaryPrimitives.WriteUInt32LittleEndian(multi.AsSpan(Header.Length + 5), (uint)parts.Count);

        var position = Header.Length + 9;
        foreach (var part in parts)
        {
            part.Span.CopyTo(multi.AsSpan(position));
            position += part.Length;
        }

        return multi;
    }

    // Adds the parts of the geometry at the offset and returns the offset after it.
    private static int Split(byte[] wkb, int offset, List<WkbPart> parts, int depth)
    {
        CheckDepth(depth);
        var (bigEndian, type) = ReadHead(wkb, offset);
        if (IsContainer(type))
            return SkipEach(wkb, offset + 5, bigEndian, part => Split(wkb, part, parts, depth + 1));

        var end = Skip(wkb, offset, depth);
        parts.Add(new WkbPart(KindOf(type), wkb.AsMemory(offset, end - offset)));
        return end;
    }

    // Returns the offset after the geometry at the offset.
    private static int Skip(byte[] wkb, int offset, int depth)
    {
        CheckDepth(depth);
        var (bigEndian, type) = ReadHead(wkb, offset);
        var position = offset + 5;
        return type switch
        {
            1 => SkipBytes(wkb, position, 16),
            2 or 8 => SkipPoints(wkb, position, bigEndian),
            3 => SkipEach(wkb, position, bigEndian, ring => SkipPoints(wkb, ring, bigEndian)),
            _ when type is 9 or 10 || IsContainer(type) => SkipEach(wkb, position, bigEndian, element => Skip(wkb, element, depth + 1)),
            _ => throw Unsupported(type),
        };
    }

    // Reads a count and skips as many elements, each with its own byte order where it has one.
    private static int SkipEach(byte[] wkb, int position, bool bigEndian, Func<int, int> skipElement)
    {
        var count = ReadCount(wkb, position, bigEndian);
        position += 4;
        for (var index = 0u; index < count; index++)
            position = skipElement(position);

        return position;
    }

    private static void CheckDepth(int depth)
    {
        if (depth > MaxDepth)
            throw new InvalidDataException($"The WKB nests its geometries deeper than {MaxDepth} levels.");
    }

    private static int SkipPoints(byte[] wkb, int position, bool bigEndian)
    {
        var count = ReadCount(wkb, position, bigEndian);
        position += 4;

        // Compared before multiplying, so a count from a broken WKB cannot overflow.
        if (count > (uint)(wkb.Length - position) / 16)
            throw EndsEarly();

        return position + (int)(count * 16);
    }

    private static int SkipBytes(byte[] wkb, int position, int count) =>
        wkb.Length - position < count ? throw EndsEarly() : position + count;

    private static (bool BigEndian, uint Type) ReadHead(byte[] wkb, int offset)
    {
        if (wkb.Length - offset < 5)
            throw EndsEarly();

        var bigEndian = wkb[offset] switch
        {
            0 => true,
            1 => false,
            var value => throw new InvalidDataException($"The WKB byte order {value} is unknown."),
        };
        return (bigEndian, ReadUInt32(wkb.AsSpan(offset + 1, 4), bigEndian));
    }

    private static uint ReadCount(byte[] wkb, int position, bool bigEndian) =>
        wkb.Length - position < 4 ? throw EndsEarly() : ReadUInt32(wkb.AsSpan(position, 4), bigEndian);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    // MULTIPOINT, MULTILINESTRING, MULTIPOLYGON, GEOMETRYCOLLECTION, MULTICURVE and MULTISURFACE.
    private static bool IsContainer(uint type) => type is 4 or 5 or 6 or 7 or 11 or 12;

    private static GeometryKind KindOf(uint type) => type switch
    {
        1 => GeometryKind.Point,
        2 or 8 or 9 => GeometryKind.Curve,
        3 or 10 => GeometryKind.Surface,
        _ => throw Unsupported(type),
    };

    private static uint MultiTypeOf(GeometryKind kind) => kind switch
    {
        GeometryKind.Point => 4,
        GeometryKind.Curve => 11,
        GeometryKind.Surface => 12,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static InvalidDataException Unsupported(uint type) => new($"The WKB geometry type {type} is not supported.");

    private static InvalidDataException EndsEarly() => new("The WKB ends before its geometry does.");
}

/// <summary>
/// The kind of a part of a geometry, which decides its table in the GeoPackage of the diff.
/// </summary>
internal enum GeometryKind
{
    /// <summary>
    /// A <c>POINT</c>.
    /// </summary>
    Point,

    /// <summary>
    /// A <c>LINESTRING</c>, <c>CIRCULARSTRING</c> or <c>COMPOUNDCURVE</c>.
    /// </summary>
    Curve,

    /// <summary>
    /// A <c>POLYGON</c> or <c>CURVEPOLYGON</c>.
    /// </summary>
    Surface,
}

/// <summary>
/// A point, curve or surface of a WKB with its bytes unchanged.
/// </summary>
/// <param name="Kind">The kind of the part.</param>
/// <param name="Wkb">The WKB of the part, in its own byte order.</param>
internal readonly record struct WkbPart(GeometryKind Kind, ReadOnlyMemory<byte> Wkb);
