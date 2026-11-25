using System.Numerics;
using System.Runtime.InteropServices;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;

namespace BatTools.Rendering;

/// <summary>How a <see cref="FillVertex"/> is coloured (the value is the <c>Mode</c> field the shader reads).</summary>
public static class FillMode
{
    /// <summary>Grey by the face's light level.</summary>
    public const float Flat = 0;

    /// <summary>A texel of the atlas rectangle, lit.</summary>
    public const float Textured = 1;

    /// <summary>The interpolated vertex colour, lit (skin weights).</summary>
    public const float VertexColour = 2;
    public const float MapColour = 3;
    public const float MapTextured = 4;
}

/// <summary>One corner of a filled triangle (44 bytes, the layout the GL vertex arrays describe). Triangles are not indexed: they carry per-face data.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct FillVertex
{
    public float X, Y, Z;

    /// <summary>Position inside the sprite, 0 .. 1 over the sprite's width and height.</summary>
    public float U, V;

    /// <summary>The sprite's rectangle in the atlas, in texels (flat per triangle); width 0 = none.</summary>
    public float RectX, RectY, RectWidth, RectHeight;

    /// <summary>R, G, B, A as bytes in memory order (little-endian: <c>R | G &lt;&lt; 8 | B &lt;&lt; 16 | A &lt;&lt; 24</c>).</summary>
    public uint Colour;

    public float Mode;
}

/// <summary>One end of an outline segment: position and the (not normalised) normal of its polygon, to drop back faces in the shader.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct EdgeVertex
{
    public float X, Y, Z;
    public float NormalX, NormalY, NormalZ;
}

/// <summary>A position with a colour (bones, joints).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ColourVertex
{
    public float X, Y, Z;
    public uint Colour;
}

/// <summary>
/// What the GPU draws for one model pose: triangles (filled), outline segments, bones and joints, all in model units (the game's
/// 12 bit grid, converted to float here), plus the sprite atlas and the extents the <see cref="ModelCamera"/> frames. Everything is
/// independent of the viewpoint, so turning or zooming the model only changes uniforms; only a new pose or new settings make a new scene.
/// The instance and its arrays belong to a <see cref="ModelSceneBuilder"/> and are overwritten by its next <c>Build</c>.
/// </summary>
public sealed class ModelScene
{
    internal FillVertex[] FillData = [];
    internal EdgeVertex[] EdgeData = [];
    internal ColourVertex[] BoneData = [];
    internal ColourVertex[] JointData = [];

    internal int FillN, EdgeN, BoneN, JointN, MarkerN;

    public int FillCount => FillN;
    internal int MainFillCount { get; set; }
    public int EdgeCount => EdgeN;
    public int BoneCount => BoneN;
    public int JointCount => JointN;
    public int MarkerCount => MarkerN;

    public ReadOnlySpan<FillVertex> Fill => FillData.AsSpan(0, FillN);
    public ReadOnlySpan<EdgeVertex> Edges => EdgeData.AsSpan(0, EdgeN);
    public ReadOnlySpan<ColourVertex> Bones => BoneData.AsSpan(0, BoneN);
    public ReadOnlySpan<ColourVertex> Joints => JointData.AsSpan(0, JointN);
    internal ReadOnlySpan<ColourVertex> Points => JointData.AsSpan(0, JointN + MarkerN);

    public SpriteAtlas? Atlas { get; internal set; }

    /// <summary>Box the view is framed on (the overlay's fit points, or the drawn vertices).</summary>
    public Vector3 FitMin { get; internal set; }

    public Vector3 FitMax { get; internal set; }

    /// <summary>Largest distance of any vertex from the middle of the frame: the depth range must cover it.</summary>
    public float DepthRadius { get; internal set; }

    /// <summary>The settings the scene was built for (solid / edges / culling are drawn from these).</summary>
    public ModelViewSettings Settings { get; internal set; }

    /// <summary>Changes with every build, so that a view knows when to upload again.</summary>
    public int Version { get; internal set; }

    public bool IsEmpty => FillN == 0 && EdgeN == 0 && BoneN == 0 && MarkerN == 0;

    /// <summary>Cuts the arrays to the used size (a scene that is kept for a long time, e.g. a city piece, should not carry the growth slack).</summary>
    public void Trim()
    {
        Array.Resize(ref FillData, FillN);
        Array.Resize(ref EdgeData, EdgeN);
        Array.Resize(ref BoneData, BoneN);
        Array.Resize(ref JointData, JointN + MarkerN);
    }
}

/// <summary>
/// Turns a mesh (or any list of vertices and render commands, e.g. a map piece), a pose and view settings into a
/// <see cref="ModelScene"/>. It selects polygons exactly as <see cref="ModelRasterizer"/> does: shape from the handler, bad indices
/// skipped, undrawn handlers only when asked, polygons wholly above the clip height dropped, quads as a fan of two triangles from
/// their first vertex, sprite corners from <see cref="ModelUv"/>.
/// </summary>
public sealed class ModelSceneBuilder
{
    private const uint JointColour = 0xFF40E0FF; // 0xAABBGGRR of the software renderer's 0xFFFFE040 (R, G, B = FF, E0, 40)

    private readonly ModelScene _scene = new();
    private int _version;

    /// <summary>The scene this builder fills (the same instance every time).</summary>
    public ModelScene Scene => _scene;

    /// <param name="sharedAtlas">An atlas that already holds the sprites of <paramref name="textures"/> (and of other meshes, e.g. a whole city); default: one built from the textures.</param>
    public ModelScene Build(
        IReadOnlyList<ModelVertex> meshVertices, IReadOnlyList<ModelPrimitive> primitives, ModelViewSettings settings,
        ModelTextures? textures = null, ModelOverlay? overlay = null, SpriteAtlas? sharedAtlas = null,
        MapPiece? litMap = null)
    {
        var scene = _scene;
        var vertices = overlay?.Vertices is { } posed && posed.Count == meshVertices.Count ? posed : meshVertices;
        var colours = overlay?.VertexColours is { } vc && vc.Count == vertices.Count ? vc : null;
        scene.FillN = scene.EdgeN = scene.BoneN = scene.JointN = scene.MarkerN = 0;
        scene.MainFillCount = 0;
        scene.Settings = settings;
        scene.Version = ++_version;
        scene.Atlas = null;
        if (vertices.Count == 0 && overlay?.Fit is not { Count: > 0 })
        {
            scene.FitMin = scene.FitMax = Vector3.Zero;
            scene.DepthRadius = 0;
            return scene;
        }

        // Frame: the same points the software renderer fits.
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var v in overlay?.Fit is { Count: > 0 } fit ? fit : vertices)
        {
            min = Vector3.Min(min, new Vector3(v.X, v.Y, v.Z));
            max = Vector3.Max(max, new Vector3(v.X, v.Y, v.Z));
        }
        scene.FitMin = min;
        scene.FitMax = max;
        var centre = (min + max) / 2;
        var depthRadius = 0f;
        var atlas = settings.Textured
            ? sharedAtlas ?? (overlay?.Parts is { Count: > 0 } parts
                ? SpriteAtlas.PackTextures(parts.Select(part => part.Textures).Prepend(textures))
                : colours is null && textures is not null ? SpriteAtlas.For(textures) : null)
            : null;
        scene.Atlas = atlas;

        DrawPart(vertices, primitives, textures, colours, settings.ClipAbove, litMap);
        scene.MainFillCount = scene.FillN;
        if (overlay?.Parts is { } extraParts)
            foreach (var part in extraParts)
                DrawPart(part.Vertices, part.Primitives, part.Textures, null, null, null);

        void DrawPart(IReadOnlyList<ModelVertex> vertices, IReadOnlyList<ModelPrimitive> primitives,
            ModelTextures? textures, IReadOnlyList<uint>? colours, float? clipAbove, MapPiece? map)
        {
            foreach (var v in vertices)
                depthRadius = MathF.Max(depthRadius, Vector3.Distance(new Vector3(v.X, v.Y, v.Z), centre));

            bool[]? high = null;
            if (clipAbove is { } clip)
            {
                high = new bool[vertices.Count];
                for (var i = 0; i < high.Length; i++)
                    high[i] = vertices[i].Y > clip;
            }

            // Scratch for one polygon, outside the loop (stackalloc in a loop would grow the stack on every pass).
            Span<int> index = stackalloc int[4];
            Span<Vector3> point = stackalloc Vector3[4];
            Span<float> uvCorner = stackalloc float[8];
            var lights = map?.ReadInitialLightColours() ?? [];
            var colourQuads = (map?.ColourQuadIndices ?? default).Span;
            Span<uint> mapColours = stackalloc uint[4];
            foreach (var p in primitives)
            {
                if (!TryGather(p, vertices.Count, settings.ShowUndrawn, index, out var count) || IsClipped(index, count, high))
                    continue;

                for (var i = 0; i < count; i++)
                {
                    var v = vertices[index[i]];
                    point[i] = new Vector3(v.X, v.Y, v.Z);
                }

                // Sprite: only when the table, the index and the atlas all have it; otherwise the polygon is flat grey.
                AtlasRect rect = default;
                var textured = false;
                uvCorner.Clear();
                if (colours is null && atlas is not null && textures?.Page(p.UvPage) is { } table && p.UvIndex < table.Count && table[p.UvIndex] is { } sprite &&
                    atlas.TryGet(sprite, out rect))
                {
                    textured = true;
                    var flags = textures.UvFlags is { } flagTable && p.EffectiveHandler < flagTable.Count ? flagTable[p.EffectiveHandler] : 0;
                    var which = ModelUv.CornersFor(count == 4 ? PrimitiveShape.Quad : PrimitiveShape.Triangle, flags);
                    for (var i = 0; i < count; i++)
                    {
                        var corner = which[i];
                        uvCorner[i * 2] = corner is UvCorner.TopRight or UvCorner.BottomRight ? 1 : 0;
                        uvCorner[i * 2 + 1] = corner is UvCorner.BottomLeft or UvCorner.BottomRight ? 1 : 0;
                    }
                }

                if (settings.Solid)
                {
                    var useMapLight = lights.Length > 0 && p.Shape != PrimitiveShape.None;
                    if (useMapLight)
                    {
                        var colourIndex = p.ColourIndex;
                        var indexedQuad = p.EffectiveHandler is 0x18 or 0x22;
                        for (var i = 0; i < count; i++)
                        {
                            var indexInQuad = colourIndex * 4 + i;
                            var light = indexedQuad && indexInQuad < colourQuads.Length ? colourQuads[indexInQuad] : colourIndex;
                            mapColours[i] = light < lights.Length ? lights[light] : 0x00808080u;
                        }
                    }
                    for (var t = 1; t + 1 < count; t++)
                    {
                        // A triangle without area in model space has none on screen either.
                        if (Vector3.Cross(point[t] - point[0], point[t + 1] - point[0]) == Vector3.Zero)
                            continue;
                        AddFill(scene, point[0], uvCorner[0], uvCorner[1], index[0], colours, rect, textured, useMapLight ? mapColours[0] : null);
                        AddFill(scene, point[t], uvCorner[t * 2], uvCorner[t * 2 + 1], index[t], colours, rect, textured, useMapLight ? mapColours[t] : null);
                        AddFill(scene, point[t + 1], uvCorner[(t + 1) * 2], uvCorner[(t + 1) * 2 + 1], index[t + 1], colours, rect, textured, useMapLight ? mapColours[t + 1] : null);
                    }
                }

                if (settings.Edges)
                {
                    // The polygon's outline; the normal is the one the software renderer culls by (v0, v1, v2).
                    var normal = Vector3.Cross(point[1] - point[0], point[2] - point[0]);
                    for (var i = 0; i < count; i++)
                    {
                        AddEdge(scene, point[i], normal);
                        AddEdge(scene, point[(i + 1) % count], normal);
                    }
                }
            }

        }

        if (overlay?.Skeleton is { } lines)
        {
            foreach (var line in lines)
            {
                var colour = ToBytes(line.Colour);
                AddColour(ref scene.BoneData, ref scene.BoneN, line.From, colour);
                AddColour(ref scene.BoneData, ref scene.BoneN, line.To, colour);
                AddColour(ref scene.JointData, ref scene.JointN, line.From, JointColour);
                AddColour(ref scene.JointData, ref scene.JointN, line.To, JointColour);
                depthRadius = MathF.Max(depthRadius, Vector3.Distance(new Vector3(line.From.X, line.From.Y, line.From.Z), centre));
                depthRadius = MathF.Max(depthRadius, Vector3.Distance(new Vector3(line.To.X, line.To.Y, line.To.Z), centre));
            }
        }
        if (overlay?.Markers is { } markers)
        {
            var pointCount = scene.JointN;
            foreach (var marker in markers)
            {
                var p = marker.Position;
                AddColour(ref scene.JointData, ref pointCount, (p.X, p.Y, p.Z), ToBytes(marker.Colour));
                depthRadius = MathF.Max(depthRadius, Vector3.Distance(new Vector3(p.X, p.Y, p.Z), centre));
            }
            scene.MarkerN = markers.Count;
        }
        scene.DepthRadius = depthRadius;
        return scene;
    }

    /// <summary>Outline order <c>v0, v1, v2[, v3]</c>; false for anything the game does not draw (as <c>ModelRasterizer</c>).</summary>
    private static bool TryGather(ModelPrimitive p, int vertexCount, bool showUndrawn, Span<int> index, out int count)
    {
        count = 0;
        var shape = p.Shape;
        if (shape == PrimitiveShape.None)
        {
            if (!showUndrawn)
                return false;
            shape = p.Vertex3 != 0 ? PrimitiveShape.Quad : PrimitiveShape.Triangle; // a guess: the game never reads these
        }
        count = shape == PrimitiveShape.Quad ? 4 : 3;
        index[0] = p.V0;
        index[1] = p.V1;
        index[2] = p.V2;
        index[3] = p.Vertex3;
        for (var i = 0; i < count; i++)
            if ((uint)index[i] >= (uint)vertexCount)
                return false; // bad index: skip the primitive instead of failing the whole view
        return true;
    }

    private static bool IsClipped(ReadOnlySpan<int> index, int count, bool[]? high)
    {
        if (high is null)
            return false;
        for (var i = 0; i < count; i++)
            if (!high[index[i]])
                return false;
        return true;
    }

    private static void AddFill(ModelScene scene, Vector3 position, float u, float v, int vertexIndex, IReadOnlyList<uint>? colours, AtlasRect rect, bool textured, uint? mapColour)
    {
        if (scene.FillN == scene.FillData.Length)
            Array.Resize(ref scene.FillData, Math.Max(256, scene.FillData.Length * 2));
        scene.FillData[scene.FillN++] = new FillVertex
        {
            X = position.X, Y = position.Y, Z = position.Z,
            U = u, V = v,
            RectX = rect.X, RectY = rect.Y, RectWidth = textured ? rect.Width : 0, RectHeight = textured ? rect.Height : 0,
            Colour = mapColour ?? (colours is null ? 0xFFFFFFFF : ToBytes(colours[vertexIndex])),
            Mode = mapColour.HasValue ? (textured ? FillMode.MapTextured : FillMode.MapColour)
                : colours is not null ? FillMode.VertexColour : textured ? FillMode.Textured : FillMode.Flat,
        };
    }

    private static void AddEdge(ModelScene scene, Vector3 position, Vector3 normal)
    {
        if (scene.EdgeN == scene.EdgeData.Length)
            Array.Resize(ref scene.EdgeData, Math.Max(256, scene.EdgeData.Length * 2));
        scene.EdgeData[scene.EdgeN++] = new EdgeVertex
        {
            X = position.X, Y = position.Y, Z = position.Z,
            NormalX = normal.X, NormalY = normal.Y, NormalZ = normal.Z,
        };
    }

    private static void AddColour(ref ColourVertex[] data, ref int count, (int X, int Y, int Z) at, uint colour)
    {
        if (count == data.Length)
            Array.Resize(ref data, Math.Max(64, data.Length * 2));
        data[count++] = new ColourVertex { X = at.X, Y = at.Y, Z = at.Z, Colour = colour };
    }

    /// <summary><c>0xAARRGGBB</c> to the bytes R, G, B, A in memory order.</summary>
    internal static uint ToBytes(uint argb) =>
        (argb >> 16 & 0xFF) | (argb >> 8 & 0xFF) << 8 | (argb & 0xFF) << 16 | (argb >> 24 & 0xFF) << 24;
}
