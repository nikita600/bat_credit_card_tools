using System.Runtime.CompilerServices;

namespace BatTools.Rendering;

/// <summary>Where a sprite sits in a <see cref="SpriteAtlas"/>, in texels.</summary>
public readonly record struct AtlasRect(int X, int Y, int Width, int Height);

/// <summary>
/// All sprites of a <see cref="ModelTextures"/> packed into one RGBA texture, so that a mesh needs one texture and one draw call.
/// The shader fetches texels by integer coordinates inside the sprite's rectangle (nearest, no neighbours bleed in), which is what
/// the software renderer does. A sprite that does not fit the size limit is left out; its polygons are drawn flat.
/// </summary>
public sealed class SpriteAtlas
{
    /// <summary>The usual guaranteed texture size of OpenGL 3.3 / ES 3.0 hardware is far larger; 4096 is safe everywhere.</summary>
    public const int MaxSize = 4096;

    private static readonly ConditionalWeakTable<ModelTextures, SpriteAtlas> Cache = [];

    private readonly Dictionary<SpriteTexture, AtlasRect> _rects = new(ReferenceEqualityComparer.Instance);

    private SpriteAtlas(int width, int height, byte[] rgba)
    {
        Width = width;
        Height = height;
        Rgba = rgba;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary><c>Width * Height * 4</c> bytes, R, G, B, A per texel, row 0 first.</summary>
    public byte[] Rgba { get; }

    /// <summary>Number of sprites in the atlas.</summary>
    public int Count => _rects.Count;

    public bool TryGet(SpriteTexture sprite, out AtlasRect rect) => _rects.TryGetValue(sprite, out rect);

    /// <summary>The atlas of a texture set, built once per <see cref="ModelTextures"/> instance.</summary>
    public static SpriteAtlas For(ModelTextures textures) => Cache.GetValue(textures, Build);

    private static SpriteAtlas Build(ModelTextures textures) => PackTextures([textures]);

    public static SpriteAtlas PackTextures(IEnumerable<ModelTextures?> sets)
    {
        var sprites = new List<SpriteTexture>();
        void Add(IReadOnlyList<SpriteTexture?>? table)
        {
            if (table is null)
                return;
            foreach (var sprite in table)
                if (sprite is { Width: > 0, Height: > 0 })
                    sprites.Add(sprite);
        }
        foreach (var textures in sets)
        {
            if (textures is null)
                continue;
            Add(textures.Sprites);
            if (textures.MorePages is { } more)
                foreach (var page in more)
                    Add(page);
        }
        return Pack(sprites, MaxSize);
    }

    /// <summary>Shelf packing, tallest first. The same sprite object is stored once.</summary>
    public static SpriteAtlas Pack(IEnumerable<SpriteTexture> sprites, int maxSize)
    {
        var unique = new List<SpriteTexture>();
        var seen = new HashSet<SpriteTexture>(ReferenceEqualityComparer.Instance);
        foreach (var sprite in sprites)
            if (seen.Add(sprite))
                unique.Add(sprite);
        unique.Sort((a, b) => b.Height != a.Height ? b.Height.CompareTo(a.Height) : b.Width.CompareTo(a.Width));

        long area = 0;
        var widest = 1;
        foreach (var sprite in unique)
        {
            if (sprite.Width > maxSize || sprite.Height > maxSize)
                continue; // never placed, so it must not widen the target either
            area += (long)sprite.Width * sprite.Height;
            widest = Math.Max(widest, sprite.Width);
        }
        // A roughly square target, as wide as the widest sprite at least.
        var width = Math.Clamp((int)Math.Ceiling(Math.Sqrt(area * 1.15)), Math.Min(Math.Max(widest, 64), maxSize), maxSize);

        var placed = new List<(SpriteTexture Sprite, AtlasRect Rect)>(unique.Count);
        int x = 0, y = 0, shelf = 0;
        foreach (var sprite in unique)
        {
            if (sprite.Width > maxSize || sprite.Height > maxSize)
                continue;
            if (x + sprite.Width > width)
            {
                y += shelf;
                x = 0;
                shelf = 0;
            }
            if (y + sprite.Height > maxSize)
                continue; // no room left (a smaller sprite later may still fit on an earlier row, but the shelves are closed)
            placed.Add((sprite, new AtlasRect(x, y, sprite.Width, sprite.Height)));
            x += sprite.Width;
            shelf = Math.Max(shelf, sprite.Height);
        }

        var height = Math.Max(1, y + shelf);
        var rgba = new byte[width * height * 4];
        var atlas = new SpriteAtlas(width, height, rgba);
        foreach (var (sprite, rect) in placed)
        {
            for (var row = 0; row < rect.Height; row++)
            for (var column = 0; column < rect.Width; column++)
            {
                var argb = sprite.Argb[row * sprite.Width + column];
                var at = ((rect.Y + row) * width + rect.X + column) * 4;
                rgba[at] = (byte)(argb >> 16);
                rgba[at + 1] = (byte)(argb >> 8);
                rgba[at + 2] = (byte)argb;
                rgba[at + 3] = (byte)(argb >> 24);
            }
            atlas._rects[sprite] = rect;
        }
        return atlas;
    }
}
