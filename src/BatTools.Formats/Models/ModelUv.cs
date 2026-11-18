using BatTools.Formats.Textures;

namespace BatTools.Formats.Models;

/// <summary>One sprite record of a texture set: the <c>B</c> record and the page it points into.</summary>
public sealed record SpriteRef(TexturePage Page, TextureBound Bound);

/// <summary>A texture form offered for a set: its name and the sprite records of the set inside it.</summary>
public sealed record TableCandidate(string Name, IReadOnlyList<SpriteRef> Table);

/// <summary>Uv corner numbers of a sprite record: the four corner words <c>uv0..uv3</c> of the 16-byte record.</summary>
public static class UvCorner
{
    public const int TopLeft = 0, TopRight = 1, BottomLeft = 2, BottomRight = 3;
}

/// <summary>
/// How a model primitive finds its pixels (see "Primitive records" in <c>models.md</c>, and <c>Core_Render</c>,
/// <c>RenderPolys</c>, <c>func_80020934</c>, <c>func_800207D0</c> in the research repo).
/// </summary>
public static class ModelUv
{
    /// <summary>
    /// The sprite records of one texture set, as <c>Texture_Bounds_Handler</c> appends them: every <c>B</c> chunk of the set in
    /// chunk order, record after record. The uv index of a primitive is the position in this list (checked on the district
    /// archives: the count equals the largest uv index + 1). The set letter of a model is lower case, the page's upper case.
    /// </summary>
    public static IReadOnlyList<SpriteRef> BuildSpriteTable(IEnumerable<TexturePage> pages, char set)
    {
        var table = new List<SpriteRef>();
        foreach (var page in pages)
        {
            if (char.ToLowerInvariant(page.Set) != char.ToLowerInvariant(set) || page.Bounds is null)
                continue;
            table.AddRange(page.Bounds.Select(b => new SpriteRef(page, b)));
        }
        return table;
    }

    /// <summary>
    /// Picks the sprite table for a set. Candidates whose table is empty are ignored; <paramref name="preferredName"/> goes first.
    /// With <paramref name="preferExact"/> a table with exactly <paramref name="needed"/> records (the largest uv index + 1) wins over a
    /// longer one. A table that is too short is returned only when <paramref name="allowTooShort"/> is set (the first candidate then).
    /// </summary>
    public static TableCandidate? ChooseTable(
        IEnumerable<TableCandidate> candidates, int needed, string? preferredName = null, bool preferExact = false, bool allowTooShort = true)
    {
        var list = candidates.Where(c => c.Table.Count > 0).OrderByDescending(c => c.Name == preferredName).ToList();
        if (preferExact && list.FirstOrDefault(c => c.Table.Count == needed) is { } exact)
            return exact;
        if (list.FirstOrDefault(c => c.Table.Count >= needed) is { } enough)
            return enough;
        return allowTooShort ? list.FirstOrDefault() : null;
    }

    /// <summary>The largest uv index over the drawn primitives of the meshes with this set letter, -1 when there is none.</summary>
    public static int MaxUvIndex(IEnumerable<ModelMesh> meshes, char set) =>
        meshes.Where(m => char.ToLowerInvariant(m.TextureSet) == char.ToLowerInvariant(set))
            .SelectMany(m => m.Primitives)
            .Where(p => p.Shape != PrimitiveShape.None)
            .Select(p => p.UvIndex)
            .DefaultIfEmpty(-1)
            .Max();

    /// <summary>
    /// For each vertex of the primitive in outline order (<c>v0, v1, v2[, v3]</c>) the corner of the sprite it is textured with.
    /// Quads: GPU vertices <c>v3, v2, v0, v1</c> take <c>uv0..uv3</c>; flag <c>0x4000</c> swaps 0/1 and 2/3.
    /// Triangles: GPU vertices <c>v2, v1, v0</c> take three of the four corners chosen by <c>flags &amp; 7</c>, bit 7 and bit 14
    /// (<c>func_800207D0</c>).
    /// </summary>
    /// <param name="flags">Handler flags of the command table entry, or 0 when the table is not known.</param>
    public static int[] CornersFor(PrimitiveShape shape, int flags)
    {
        if (shape == PrimitiveShape.Quad)
        {
            // GPU vertex order v3, v2, v0, v1 -> uv0, uv1, uv2, uv3.
            return (flags & 0x4000) != 0
                ? [UvCorner.BottomRight, UvCorner.BottomLeft, UvCorner.TopLeft, UvCorner.TopRight] // v0, v1, v2, v3
                : [UvCorner.BottomLeft, UvCorner.BottomRight, UvCorner.TopRight, UvCorner.TopLeft];
        }

        // c[0..3]: which source corner t0..t3 each c takes, as in func_800207D0 (c = destination, t = source).
        var rotation = flags & 7;
        var mirrored = (flags & 0x80) != 0;
        var c = new int[4];
        // For t0..t3 the destination c index (the assignments of func_800207D0); inverted below to "c[k] = source corner".
        int[] dest = mirrored
            ? rotation switch { 0 => [3, 2, 1, 0], 1 => [0, 1, 3, 2], 2 => [2, 3, 1, 0], _ => [1, 2, 0, 3] }
            : rotation switch { 0 => [2, 0, 1, 3], 1 => [3, 1, 2, 0], 2 => [0, 2, 1, 3], _ => [1, 0, 3, 2] };
        for (var t = 0; t < 4; t++)
            c[dest[t]] = t;

        int s0, s1, s2; // corners given to GPU vertices 0, 1, 2 = v2, v1, v0
        if ((flags & 0x4000) != 0)
            (s0, s1, s2) = mirrored ? (c[3], c[2], c[1]) : (c[1], c[0], c[3]);
        else
            (s0, s1, s2) = (c[0], c[1], c[2]);
        return [s2, s1, s0]; // vertex v0, v1, v2
    }
}
