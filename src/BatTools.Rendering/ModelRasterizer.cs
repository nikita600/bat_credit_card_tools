using System.Runtime.InteropServices;
using BatTools.Formats.Models;

namespace BatTools.Rendering;

/// <summary>How a model is drawn by <see cref="ModelRasterizer"/>.</summary>
/// <param name="YawDegrees">Turn about the vertical axis.</param>
/// <param name="PitchDegrees">Tilt about the horizontal axis.</param>
/// <param name="Zoom">1 = the model fits the image.</param>
/// <param name="PanX">Shift of the model on the image, in pixels (right is positive).</param>
/// <param name="PanY">Shift of the model on the image, in pixels (down is positive).</param>
/// <param name="Solid">Fill the polygons (flat shaded).</param>
/// <param name="Edges">Draw the polygon outlines.</param>
/// <param name="CullBackfaces">Drop polygons that face away (the game's <c>NCLIP</c> test, handler flag 0x8000); off = lit from both sides.</param>
/// <param name="Textured">Use <see cref="ModelTextures"/> when given; polygons without a sprite stay flat shaded.</param>
/// <param name="ClipAbove">Hide polygons whose vertices all lie above this height in file units (y of the file grows upwards on screen); null = show all. For roofs and ceilings.</param>
/// <param name="ShowUndrawn">Also draw primitives the game never draws (handlers 0x11, 0x1A, 0x1C): a triangle when <c>v[3]</c> is 0, else a quad.</param>
public readonly record struct ModelViewSettings(
    float YawDegrees = 30, float PitchDegrees = 15, float Zoom = 1, bool Solid = true, bool Edges = false, bool CullBackfaces = false, bool ShowUndrawn = false, bool Textured = true,
    float PanX = 0, float PanY = 0, float? ClipAbove = null);

/// <summary>The pixels of one sprite record (a rectangle of a texture page decoded through its palette), <c>0xAARRGGBB</c>; alpha 0 = transparent.</summary>
public sealed record SpriteTexture(int Width, int Height, uint[] Argb);

/// <summary>
/// Textures of a model: <paramref name="Sprites"/> is the sprite table of its texture set (index = uv index of a primitive; null =
/// not available) and <paramref name="UvFlags"/> the handler flags per handler number (0x71 entries, only for handlers that read them;
/// null = all 0). <paramref name="MorePages"/> are the sprite tables of the uv pages 1, 2, ... (a map piece has up to six, a model only page 0).
/// </summary>
public sealed record ModelTextures(
    IReadOnlyList<SpriteTexture?> Sprites, IReadOnlyList<int>? UvFlags = null, IReadOnlyList<IReadOnlyList<SpriteTexture?>>? MorePages = null)
{
    /// <summary>The sprite table of a uv page, null when there is none.</summary>
    public IReadOnlyList<SpriteTexture?>? Page(int page) =>
        page == 0 ? Sprites : MorePages is { } more && page - 1 < more.Count ? more[page - 1] : null;
}

/// <summary>A bone drawn as a line between two joints, in vertex units of the posed model.</summary>
public readonly record struct SkeletonLine((int X, int Y, int Z) From, (int X, int Y, int Z) To, uint Colour);

/// <summary>A coloured point at a scene position, drawn on top of the geometry.</summary>
public readonly record struct ModelMarker(ModelVertex Position, uint Colour);

/// <summary>Geometry in scene coordinates with its own sprite tables.</summary>
public sealed record ModelPart(IReadOnlyList<ModelVertex> Vertices, IReadOnlyList<ModelPrimitive> Primitives, ModelTextures? Textures);

/// <summary>
/// Extras for a model drawn from a pose: <paramref name="Vertices"/> replace the mesh's vertices (same count; skinned),
/// <paramref name="VertexColours"/> (<c>0xAARRGGBB</c> per vertex, interpolated over the polygons, replaces textures and grey) and
/// <paramref name="Skeleton"/> lines and joint marks are drawn on top without depth test. <paramref name="Fit"/> are the points the
/// view is framed on (default: the drawn vertices); an animation passes the extent of all its poses so the frame does not move.
/// <paramref name="Markers"/> are drawn on top of the scene and the skeleton.
/// <paramref name="Parts"/> share the mesh's camera and depth buffer and keep their own textures.
/// </summary>
public sealed record ModelOverlay(
    IReadOnlyList<ModelVertex>? Vertices = null, IReadOnlyList<uint>? VertexColours = null, IReadOnlyList<SkeletonLine>? Skeleton = null,
    IReadOnlyList<ModelVertex>? Fit = null, IReadOnlyList<ModelMarker>? Markers = null, IReadOnlyList<ModelPart>? Parts = null);

/// <summary>
/// Scratch memory of <see cref="ModelRasterizer"/> kept between frames (depth buffer, projected vertices, triangle list), so drawing a
/// frame does not allocate. One instance serves one frame at a time.
/// </summary>
public sealed class RasterBuffers
{
    private float[] _depth = [];
    private ModelRasterizer.Vec[] _projected = [];

    internal List<ModelRasterizer.Triangle> Triangles { get; } = [];

    internal float[] DepthFor(int pixels) => _depth.Length >= pixels ? _depth : _depth = new float[pixels];

    internal ModelRasterizer.Vec[] ProjectedFor(int vertices) => _projected.Length >= vertices ? _projected : _projected = new ModelRasterizer.Vec[vertices];
}

/// <summary>
/// Software renderer for the geometry of a model: orthographic, z-buffered, flat shading from one light; textured through <see cref="ModelTextures"/> when given.
/// The model is in game units (y down, as on the PS1 screen); the conversion to float happens here, as the architecture
/// notes require. Output is <c>0xAARRGGBB</c>, row-major.
/// </summary>
public static class ModelRasterizer
{
    public const uint Background = 0xFF20242A;
    private const uint EdgeColour = 0xFF00E0FF;

    public static uint[] Render(
        ModelMesh mesh, ModelViewSettings settings, int width, int height, ModelTextures? textures = null, ModelOverlay? overlay = null,
        RasterBuffers? buffers = null, uint[]? target = null) =>
        Render(mesh.Vertices, mesh.Primitives, settings, width, height, textures, overlay, buffers, target);

    /// <summary>Rows per parallel work item; below <see cref="ParallelTriangles"/> triangles the frame is drawn on the calling thread.</summary>
    private const int BandRows = 32;
    private const int ParallelTriangles = 48;

    /// <summary>
    /// The same for any list of vertices and render commands, e.g. the geometry of a map piece. <paramref name="buffers"/> keeps the
    /// scratch memory (depth, projected vertices, triangle list) between frames, and <paramref name="target"/> (at least
    /// <c>width * height</c> pixels) receives the picture instead of a new array; both make a frame free of allocations.
    /// </summary>
    public static uint[] Render(
        IReadOnlyList<ModelVertex> meshVertices, IReadOnlyList<ModelPrimitive> primitives, ModelViewSettings settings, int width, int height,
        ModelTextures? textures = null, ModelOverlay? overlay = null, RasterBuffers? buffers = null, uint[]? target = null)
    {
        var vertices = overlay?.Vertices is { } posed && posed.Count == meshVertices.Count ? posed : meshVertices;
        var colours = overlay?.VertexColours is { } vc && vc.Count == vertices.Count ? vc : null;
        var pixels = target is { } given && given.Length >= width * height ? given : new uint[Math.Max(0, width * height)];
        buffers ??= new RasterBuffers();
        if ((vertices.Count == 0 && overlay?.Fit is not { Count: > 0 }) || width < 2 || height < 2)
        {
            if (width > 0 && height > 0)
                Array.Fill(pixels, Background, 0, width * height);
            return pixels;
        }

        // Centre and radius of the frame points, so every model fills the image.
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        foreach (var v in overlay?.Fit is { Count: > 0 } fit ? fit : vertices)
        {
            minX = Math.Min(minX, v.X); maxX = Math.Max(maxX, v.X);
            minY = Math.Min(minY, v.Y); maxY = Math.Max(maxY, v.Y);
            minZ = Math.Min(minZ, v.Z); maxZ = Math.Max(maxZ, v.Z);
        }
        float cx = (minX + maxX) / 2, cy = (minY + maxY) / 2, cz = (minZ + maxZ) / 2;
        var radius = MathF.Max(1, MathF.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY) + (maxZ - minZ) * (maxZ - minZ)) / 2);
        var scale = settings.Zoom * Math.Min(width, height) / 2f / radius * 0.95f;

        var yaw = settings.YawDegrees * MathF.PI / 180;
        var pitch = settings.PitchDegrees * MathF.PI / 180;
        float cosY = MathF.Cos(yaw), sinY = MathF.Sin(yaw), cosP = MathF.Cos(pitch), sinP = MathF.Sin(pitch);

        Vec Project(float px, float py, float pz)
        {
            // The files are y down (PS1 screen) and the game stands models up with the actor matrix; for the viewer the model is
            // turned 180 degrees about X (y and z negated, no mirroring) so that it stands upright.
            float x = px - cx, y = -(py - cy), z = -(pz - cz);
            // Yaw about Y, then pitch about X.
            var x1 = x * cosY + z * sinY;
            var z1 = -x * sinY + z * cosY;
            var y2 = y * cosP - z1 * sinP;
            var z2 = y * sinP + z1 * cosP;
            return new Vec(width / 2f + settings.PanX + x1 * scale, height / 2f + settings.PanY + y2 * scale, z2 * scale);
        }

        var depth = buffers.DepthFor(width * height);
        var triangles = buffers.Triangles;
        triangles.Clear();
        if (settings.Solid)
            DrawParts(edges: false);

        var bands = (height + BandRows - 1) / BandRows;
        void DrawBand(int band)
        {
            int yLo = band * BandRows, yHi = Math.Min(height, yLo + BandRows);
            pixels.AsSpan(yLo * width, (yHi - yLo) * width).Fill(Background);
            depth.AsSpan(yLo * width, (yHi - yLo) * width).Fill(float.PositiveInfinity);
            foreach (ref readonly var triangle in CollectionsMarshal.AsSpan(triangles))
                if (triangle.MaxY >= yLo && triangle.MinY < yHi)
                    triangle.Fill(pixels, depth, width, yLo, yHi);
        }
        if (triangles.Count >= ParallelTriangles && bands > 1 && Environment.ProcessorCount > 1)
            Parallel.For(0, bands, DrawBand);
        else
            for (var band = 0; band < bands; band++)
                DrawBand(band);

        if (settings.Edges)
            DrawParts(edges: true);

        void DrawParts(bool edges)
        {
            DrawPart(vertices, primitives, textures, colours, settings.ClipAbove, edges);
            if (overlay?.Parts is { } parts)
                foreach (var part in parts)
                    DrawPart(part.Vertices, part.Primitives, part.Textures, null, null, edges);
        }

        void DrawPart(IReadOnlyList<ModelVertex> vertices, IReadOnlyList<ModelPrimitive> primitives,
            ModelTextures? textures, IReadOnlyList<uint>? colours, float? clipAbove, bool edges)
        {
            var vertexCount = vertices.Count;
            var projected = buffers.ProjectedFor(vertexCount);
            for (var i = 0; i < vertexCount; i++)
            {
                var v = vertices[i];
                projected[i] = Project(v.X, v.Y, v.Z);
                if (colours is not null)
                {
                    var argb = colours[i];
                    projected[i] = projected[i] with { R = (argb >> 16) & 0xFF, G = (argb >> 8) & 0xFF, B = argb & 0xFF };
                }
            }

            Span<Vec> poly = stackalloc Vec[4];

            bool[]? high = null;
            if (clipAbove is { } clip)
            {
                high = new bool[vertexCount];
                for (var i = 0; i < high.Length; i++)
                    high[i] = vertices[i].Y > clip;
            }

            // In solid mode the lines are depth tested (with a small bias); in pure wireframe nothing is hidden.
            var bias = settings.Solid ? 0.01f * radius * scale : float.PositiveInfinity;
            foreach (var primitive in primitives)
            {
                if (!TryGather(primitive, projected, vertexCount, settings.ShowUndrawn, poly, out var count) || IsClipped(primitive, count, high))
                    continue;
                if (edges)
                {
                    if (settings.CullBackfaces && Facing(poly[0], poly[1], poly[2]) > 0)
                        continue;
                    for (var i = 0; i < count; i++)
                        DrawLine(pixels, depth, width, height, poly[i], poly[(i + 1) % count], bias);
                    continue;
                }
                var sprite = settings.Textured && colours is null ? AssignUv(primitive, count, textures, poly) : null;
                for (var t = 1; t + 1 < count; t++)
                {
                    var a = poly[0];
                    var b = poly[t];
                    var c = poly[t + 1];
                    var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                    if (area == 0)
                        continue;
                    var facing = Facing(a, b, c);
                    if (settings.CullBackfaces && facing > 0)
                        continue;
                    if (Triangle.TrySetup(a, b, c, Shade(a, b, c, facing), sprite, colours is not null, width, height, out var triangle))
                        triangles.Add(triangle);
                }
            }
        }

        if (overlay?.Skeleton is { } lines)
        {
            // Bones and joints always on top.
            foreach (var line in lines)
            {
                var from = Project(line.From.X, line.From.Y, line.From.Z);
                var to = Project(line.To.X, line.To.Y, line.To.Z);
                DrawLine(pixels, depth, width, height, from, to, float.PositiveInfinity, line.Colour);
                DrawPoint(pixels, width, height, from, 2, 0xFFFFE040);
                DrawPoint(pixels, width, height, to, 2, 0xFFFFE040);
            }
        }
        if (overlay?.Markers is { } markers)
            foreach (var marker in markers)
            {
                var p = marker.Position;
                DrawPoint(pixels, width, height, Project(p.X, p.Y, p.Z), 4, marker.Colour);
            }
        return pixels;
    }

    /// <summary>True when every vertex of the primitive is above the clip height (<paramref name="high"/> marks those vertices).</summary>
    private static bool IsClipped(ModelPrimitive p, int count, bool[]? high)
    {
        if (high is null)
            return false;
        Span<int> index = [p.V0, p.V1, p.V2, p.Vertex3];
        for (var i = 0; i < count; i++)
            if (!high[index[i]])
                return false;
        return true;
    }

    private static void DrawPoint(uint[] pixels, int width, int height, Vec at, int radius, uint colour)
    {
        for (var dy = -radius; dy <= radius; dy++)
        for (var dx = -radius; dx <= radius; dx++)
        {
            int x = (int)at.X + dx, y = (int)at.Y + dy;
            if ((uint)x < (uint)width && (uint)y < (uint)height)
                pixels[y * width + x] = colour;
        }
    }

    internal readonly record struct Vec(float X, float Y, float Z, float U = 0, float V = 0, float R = 0, float G = 0, float B = 0);

    /// <summary>Collects the screen vertices of a primitive in outline order (<c>v0, v1, v2[, v3]</c>); false for anything not drawn.</summary>
    private static bool TryGather(ModelPrimitive p, Vec[] projected, int vertexCount, bool showUndrawn, Span<Vec> poly, out int count)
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
        Span<int> index = [p.V0, p.V1, p.V2, p.Vertex3];
        for (var i = 0; i < count; i++)
        {
            if ((uint)index[i] >= (uint)vertexCount)
                return false; // Bad index: skip the primitive instead of failing the whole view.
            poly[i] = projected[index[i]];
        }
        return true;
    }

    /// <summary>
    /// Gives the polygon vertices their sprite coordinates (0..1) and returns the sprite, or null when the primitive has none
    /// (no table, uv index past the table, a page without a table, a sprite that could not be decoded).
    /// </summary>
    private static SpriteTexture? AssignUv(ModelPrimitive p, int count, ModelTextures? textures, Span<Vec> poly)
    {
        if (textures?.Page(p.UvPage) is not { } sprites || p.UvIndex >= sprites.Count || sprites[p.UvIndex] is not { } sprite)
            return null;
        var flags = textures.UvFlags is { } table && p.EffectiveHandler < table.Count ? table[p.EffectiveHandler] : 0;
        var corners = ModelUv.CornersFor(count == 4 ? PrimitiveShape.Quad : PrimitiveShape.Triangle, flags);
        for (var i = 0; i < count; i++)
        {
            var corner = corners[i];
            poly[i] = poly[i] with
            {
                U = corner is UvCorner.TopRight or UvCorner.BottomRight ? 1 : 0,
                V = corner is UvCorner.BottomLeft or UvCorner.BottomRight ? 1 : 0,
            };
        }
        return sprite;
    }

    /// <summary>
    /// Orientation of the outline <c>v0, v1, v2</c> on the y-down screen. The game draws a quad as GPU vertices <c>v3, v2, v0, v1</c>
    /// and drops it when <c>NCLIP &lt; 0</c>, which for the outline <c>v0, v1, v2</c> means: front faces have a <b>negative</b> value
    /// here, back faces a positive one.
    /// </summary>
    private static float Facing(Vec a, Vec b, Vec c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    /// <summary>Light level 0.3 .. 1 of a triangle.</summary>
    private static float Shade(Vec a, Vec b, Vec c, float facing)
    {
        // Normal from the projected triangle (z is depth towards the viewer's far side); light comes from upper left, in front.
        float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
        float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        var length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        if (length == 0)
            return 0.6f;
        if (facing < 0)
        {
            nx = -nx; ny = -ny; nz = -nz;
        }
        // After the flip above the normal points away from the viewer (+z is depth into the screen), so the light, which sits
        // on the viewer's side, upper left, has a positive z here.
        const float lx = -0.4f, ly = -0.5f, lz = 0.75f;
        var lightLength = MathF.Sqrt(lx * lx + ly * ly + lz * lz);
        var dot = (nx * lx + ny * ly + nz * lz) / (length * lightLength);
        return 0.3f + 0.7f * Math.Clamp(dot, 0, 1);
    }

    /// <summary>
    /// A screen triangle prepared for filling: the three edge functions (relative to vertex a) are linear in x and y, so a row is walked
    /// with additions only, and the span of a row is found by solving the edges for x instead of testing every pixel of the bounding box.
    /// </summary>
    internal struct Triangle
    {
        public Vec A, B, C;
        public int MinX, MaxX, MinY, MaxY;
        public float OriginX, OriginY, Area, InverseArea;
        public float A0, B0, A1, B1, A2, B2;
        public float Light;
        public uint Flat;
        public SpriteTexture? Sprite;
        public bool VertexColours;

        public static bool TrySetup(Vec a, Vec b, Vec c, float level, SpriteTexture? sprite, bool vertexColours, int width, int height, out Triangle t)
        {
            t = default;
            t.MinX = Math.Max(0, (int)MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
            t.MaxX = Math.Min(width - 1, (int)MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
            t.MinY = Math.Max(0, (int)MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            t.MaxY = Math.Min(height - 1, (int)MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            if (t.MinX > t.MaxX || t.MinY > t.MaxY)
                return false;

            float bx = b.X - a.X, by = b.Y - a.Y, cx = c.X - a.X, cy = c.Y - a.Y;
            var area = bx * cy - by * cx;
            // Normalised so that "inside" is "all three edge values >= 0" for either winding.
            var sign = area < 0 ? -1f : 1f;
            t.A = a; t.B = b; t.C = c;
            t.OriginX = a.X; t.OriginY = a.Y;
            t.Area = area * sign;
            t.InverseArea = 1 / t.Area;
            t.A0 = (by - cy) * sign; t.B0 = (cx - bx) * sign;
            t.A1 = cy * sign; t.B1 = -cx * sign;
            t.A2 = -by * sign; t.B2 = bx * sign;
            t.Light = level;
            t.Sprite = sprite;
            t.VertexColours = vertexColours;
            t.Flat = 0xFF000000u | (uint)Math.Clamp((int)(level * 230), 0, 255) * 0x010101u;
            return true;
        }

        /// <summary>Narrows <c>[lo, hi]</c> to the x for which <c>a * (x + 0.5 - originX) + k &gt;= 0</c> (at most one pixel too wide; the exact test follows).</summary>
        private static void Narrow(float a, float k, float originX, ref int lo, ref int hi)
        {
            if (a > 0)
            {
                var bound = -k / a + originX - 0.5f;
                lo = Math.Max(lo, (int)Math.Clamp(MathF.Floor(bound), -1e6f, 1e6f));
            }
            else if (a < 0)
            {
                var bound = -k / a + originX - 0.5f;
                hi = Math.Min(hi, (int)Math.Clamp(MathF.Ceiling(bound), -1e6f, 1e6f));
            }
            else if (k < 0)
            {
                hi = lo - 1;
            }
        }

        /// <summary>Draws the rows <c>[yLo, yHi)</c> of the triangle; bands of different rows can be drawn at the same time.</summary>
        public readonly void Fill(uint[] pixels, float[] depth, int width, int yLo, int yHi)
        {
            var rowFrom = Math.Max(MinY, yLo);
            var rowTo = Math.Min(MaxY, yHi - 1);
            for (var y = rowFrom; y <= rowTo; y++)
            {
                float py = y + 0.5f - OriginY;
                float k0 = B0 * py + Area, k1 = B1 * py, k2 = B2 * py;
                int lo = MinX, hi = MaxX;
                Narrow(A0, k0, OriginX, ref lo, ref hi);
                Narrow(A1, k1, OriginX, ref lo, ref hi);
                Narrow(A2, k2, OriginX, ref lo, ref hi);
                lo = Math.Max(lo, MinX);
                hi = Math.Min(hi, MaxX);
                if (lo > hi)
                    continue;

                var px = lo + 0.5f - OriginX;
                float n0 = A0 * px + k0, n1 = A1 * px + k1, n2 = A2 * px + k2;
                var row = y * width;
                for (var x = lo; x <= hi; x++, n0 += A0, n1 += A1, n2 += A2)
                {
                    if (n0 < 0 || n1 < 0 || n2 < 0)
                        continue;
                    float w0 = n0 * InverseArea, w1 = n1 * InverseArea, w2 = 1 - w0 - w1;
                    var z = w0 * A.Z + w1 * B.Z + w2 * C.Z;
                    var i = row + x;
                    if (z >= depth[i])
                        continue;
                    uint colour;
                    if (VertexColours)
                    {
                        var factor = 0.45f + 0.55f * Light;
                        colour = 0xFF000000u
                                 | (uint)Math.Clamp((int)((w0 * A.R + w1 * B.R + w2 * C.R) * factor), 0, 255) << 16
                                 | (uint)Math.Clamp((int)((w0 * A.G + w1 * B.G + w2 * C.G) * factor), 0, 255) << 8
                                 | (uint)Math.Clamp((int)((w0 * A.B + w1 * B.B + w2 * C.B) * factor), 0, 255);
                    }
                    else if (Sprite is null)
                    {
                        colour = Flat;
                    }
                    else
                    {
                        var u = w0 * A.U + w1 * B.U + w2 * C.U;
                        var v = w0 * A.V + w1 * B.V + w2 * C.V;
                        var texel = Sprite.Argb[Math.Clamp((int)(v * Sprite.Height), 0, Sprite.Height - 1) * Sprite.Width +
                                                Math.Clamp((int)(u * Sprite.Width), 0, Sprite.Width - 1)];
                        if (texel >> 24 == 0)
                            continue; // transparent: no pixel, no depth
                        colour = Modulate(texel, 0.6f + 0.4f * Light);
                    }
                    depth[i] = z;
                    pixels[i] = colour;
                }
            }
        }
    }

    internal static uint Modulate(uint argb, float factor)
    {
        uint r = (uint)Math.Min(255, (int)(((argb >> 16) & 0xFF) * factor));
        uint g = (uint)Math.Min(255, (int)(((argb >> 8) & 0xFF) * factor));
        uint b = (uint)Math.Min(255, (int)((argb & 0xFF) * factor));
        return 0xFF000000u | r << 16 | g << 8 | b;
    }

    private static void DrawLine(uint[] pixels, float[] depth, int width, int height, Vec from, Vec to, float bias, uint colour = EdgeColour)
    {
        var steps = (int)MathF.Ceiling(Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)));
        for (var s = 0; s <= steps; s++)
        {
            var t = steps == 0 ? 0 : (float)s / steps;
            var x = (int)(from.X + (to.X - from.X) * t);
            var y = (int)(from.Y + (to.Y - from.Y) * t);
            if ((uint)x >= (uint)width || (uint)y >= (uint)height)
                continue;
            var z = from.Z + (to.Z - from.Z) * t;
            var i = y * width + x;
            if (z <= depth[i] + bias)
                pixels[i] = colour;
        }
    }
}
