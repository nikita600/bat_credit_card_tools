using BatTools.Formats;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Maps;
using BatTools.Formats.Textures;
using BatTools.Rendering;

namespace BatTools.App.Services;

/// <summary>
/// The sprites of one tile page archive for one map piece: <paramref name="Pages"/>[k] is the decoded uv table of texture key k of the
/// piece (index = uv index of a polygon), null when the key is unused or its tile page is not in this archive.
/// </summary>
/// <param name="Archive">Path of the <c>*_TPAGE.MCD</c>.</param>
/// <param name="Pages">Six entries, one per texture key.</param>
/// <param name="Missing">Number of used keys whose tile page was not found (or has the wrong bit depth).</param>
/// <param name="Note">What the reader of the viewer should know.</param>
public sealed record MapTextureSource(string Archive, IReadOnlyList<IReadOnlyList<SpriteTexture?>?> Pages, int Missing, string Note)
{
    public string Name => Archive[(Archive.LastIndexOf('/') + 1)..];
}

/// <summary>
/// The texture candidates of a map piece plus what the viewer takes from the user's EXE: the uv flags per handler for the corner order
/// and the full handler flags (bit <c>0x1000</c> = the uv reference names a texture animation record). Null = EXE not available.
/// </summary>
public sealed record MapTextureSet(
    IReadOnlyList<MapTextureSource> Sources, IReadOnlyList<int>? UvFlags, IReadOnlyList<int>? HandlerFlags, string? ExeNote);

/// <summary>The decoded sprites of one tile page and its bit depth (4 or 8): a texture key fits only a page of the depth it names.</summary>
public sealed record TilePageSprites(int Depth, IReadOnlyList<SpriteTexture?> Sprites);

public sealed record NamedMapTilePage(string Archive, string Name, MapTilePage Page);

public sealed record DistrictTilePages(IReadOnlyList<NamedMapTilePage> Pages, string Note);

/// <summary>
/// Finds and decodes the textures of a map piece (<c>MAP0</c>). The six texture keys of the header name tile pages (sub files
/// <c>00xx</c>) of a <c>*_TPAGE.MCD</c>. The interiors have their own archive (<c>IB_CHUNK.MCD</c> -&gt; <c>IB_TPAGE.MCD</c>); the exterior chunk
/// files (<c>EA_CHUNK.MCD</c> ...) are shared by the three days, which have one archive each (<c>E1</c> / <c>E2</c> / <c>E3_TPAGE.MCD</c>), so
/// all three are offered and the first one that holds every page is the default. The pairing by name is a <b>guess</b> from the names;
/// the level descriptor names the archive by file id (<c>LEVDATA.BND</c>), which needs the asset table of the EXE.
/// </summary>
public static class MapTextureLoader
{
    private static readonly string[] ExteriorArchives = ["E1_TPAGE.MCD", "E2_TPAGE.MCD", "E3_TPAGE.MCD"];

    /// <summary>The <c>*_TPAGE.MCD</c> paths worth trying for a piece at <paramref name="nodePath"/> (<c>SECT0/IB_CHUNK.MCD/0001</c>), in order.</summary>
    public static IReadOnlyList<string> CandidateArchives(IGameFiles files, string nodePath)
    {
        var slash = nodePath.LastIndexOf('/');
        if (slash < 0)
            return [];
        var mcdPath = nodePath[..slash];
        var directorySlash = mcdPath.LastIndexOf('/');
        var directory = directorySlash < 0 ? "" : mcdPath[..(directorySlash + 1)];
        var mcdName = mcdPath[(directorySlash + 1)..];
        const string suffix = "_CHUNK.MCD";
        if (!mcdName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return [];

        var own = directory + mcdName[..^suffix.Length] + "_TPAGE.MCD";
        if (files.Exists(own))
            return [own];
        return ExteriorArchives.Select(n => directory + n).Where(files.Exists).ToList();
    }

    public static MapTextureSet Load(IGameFiles files, string nodePath, MapPiece piece, ExeInfo? exe, string? exeNote)
    {
        var sources = CandidateArchives(files, nodePath).Select(a => LoadArchive(files, a, piece)).ToList();
        // Fewest missing pages first (stable, so the order above decides between equals).
        sources = sources.Select((s, i) => (s, i)).OrderBy(t => t.s.Missing).ThenBy(t => t.i).Select(t => t.s).ToList();

        var (uvFlags, handlerFlags) = FlagsOf(exe);
        return new MapTextureSet(sources, uvFlags, handlerFlags, exeNote);
    }

    /// <summary>The uv flags and the full handler flags of the render command table in the EXE (both null without an EXE).</summary>
    public static (IReadOnlyList<int>? UvFlags, IReadOnlyList<int>? HandlerFlags) FlagsOf(ExeInfo? exe)
    {
        if (exe is null)
            return (null, null);
        // Map pieces are drawn with the request mask 0x0480: bit 0x80 selects the mirrored uv table of triangles.
        return (exe.Commands.Select(c => c.UsesUvFlags ? c.HandlerFlags | 0x80 : 0).ToArray(),
                exe.Commands.Select(c => (int)c.HandlerFlags).ToArray());
    }

    /// <summary>
    /// Every readable tile page of a <c>*_TPAGE.MCD</c>, with its original indexed image and palette records.
    /// </summary>
    public static IReadOnlyList<NamedMapTilePage> ReadAllPages(IGameFiles files, string archive)
    {
        var entries = McdArchive.ReadDirectory(files.ReadRange(archive, 0, McdArchive.SlotCount * McdArchive.EntrySize).Span).ToArray();
        var length = files.GetLength(archive);
        var result = new List<NamedMapTilePage>();
        foreach (var entry in entries)
        {
            if (entry.Offset + entry.Length > length || entry.Length < 16 ||
                !MapTilePage.IsTilePageForm(files.ReadRange(archive, entry.Offset, 16).Span))
                continue;
            try
            {
                var page = MapTilePage.Read(files.ReadRange(archive, entry.Offset, checked((int)entry.Length)).Span);
                result.Add(new NamedMapTilePage(archive, entry.Name, page));
            }
            catch (InvalidDataException)
            {
                // a page that cannot be read leaves its polygons flat grey
            }
        }
        return result;
    }

    public static TilePageSprites DecodePage(MapTilePage page) => new(page.Depth, Decode(page, [], 0));

    private static MapTextureSource LoadArchive(IGameFiles files, string archive, MapPiece piece)
    {
        var pages = new IReadOnlyList<SpriteTexture?>?[6];
        var notes = new List<string>();
        var missing = 0;
        McdEntry[] entries;
        try
        {
            entries = McdArchive.ReadDirectory(files.ReadRange(archive, 0, McdArchive.SlotCount * McdArchive.EntrySize).Span).ToArray();
        }
        catch (InvalidDataException exception)
        {
            return new MapTextureSource(archive, pages, piece.TextureKeys.Count(k => k.IsUsed), $"cannot read the archive: {exception.Message}");
        }

        var length = files.GetLength(archive);
        var keys = piece.TextureKeys;
        var loaded = new Dictionary<string, MapTilePage?>();
        for (var k = 0; k < keys.Count; k++)
        {
            if (!keys[k].IsUsed)
                continue;
            var name = keys[k].PageName;
            if (!loaded.TryGetValue(name, out var page))
            {
                var entry = entries.FirstOrDefault(e => e.Name == name);
                page = null;
                if (entry is not null && entry.Offset + entry.Length <= length)
                {
                    try
                    {
                        page = MapTilePage.Read(files.ReadRange(archive, entry.Offset, checked((int)entry.Length)).Span);
                    }
                    catch (InvalidDataException exception)
                    {
                        notes.Add($"{name}: {exception.Message}");
                    }
                }
                loaded[name] = page;
            }
            if (page is null)
            {
                missing++;
                notes.Add($"key {k}: no tile page {name}");
                continue;
            }
            if ((page.Depth == 4) != keys[k].Is4Bit)
            {
                missing++;
                notes.Add($"key {k}: tile page {name} is {page.Depth}-bit, the key says {(keys[k].Is4Bit ? 4 : 8)}-bit");
                continue;
            }
            pages[k] = Decode(page, notes, k);
        }

        var found = keys.Count(x => x.IsUsed) - missing;
        var sprites = pages.Sum(p => p?.Count ?? 0);
        var note = $"{(archive[(archive.LastIndexOf('/') + 1)..])}: {found} of {found + missing} tile pages, {sprites} sprites" +
                   (notes.Count > 0 ? " · " + string.Join(" · ", notes) : "");
        return new MapTextureSource(archive, pages, missing, note);
    }

    /// <summary>One uv table: every record is a box of the page seen through its palette (8-bit: palette 0, 4-bit: the palette the record names).</summary>
    private static List<SpriteTexture?> Decode(MapTilePage page, List<string> notes, int key)
    {
        var palettes = new Dictionary<int, uint[]>();
        uint[]? Palette(int number)
        {
            if (palettes.TryGetValue(number, out var cached))
                return cached;
            if (number >= page.Palettes.Count)
                return null;
            return palettes[number] = MapTilePage.PaletteToArgb(page.Depth, page.Palettes[number]);
        }

        var result = new List<SpriteTexture?>(page.Records.Count);
        var noPalette = 0;
        foreach (var record in page.Records)
        {
            var palette = Palette(page.Depth == 8 ? 0 : record.Palette);
            if (palette is null)
            {
                noPalette++;
                result.Add(null);
                continue;
            }
            result.Add(DecodeRecord(page, record, palette));
        }
        if (noPalette > 0)
            notes.Add($"key {key}: {noPalette} records name a palette the page does not have");
        return result;
    }

    /// <summary>The box <c>u0..u1</c> by <c>v0..v2</c> (both ends included; a reversed pair mirrors the sprite).</summary>
    private static SpriteTexture DecodeRecord(MapTilePage page, MapUvRecord record, uint[] palette)
    {
        var image = page.Image;
        int dx = record.U1 >= record.U0 ? 1 : -1, dy = record.V2 >= record.V0 ? 1 : -1;
        var region = record.Region;
        int width = region.Width, height = region.Height;
        var pixels = new uint[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            int px = record.U0 + x * dx, py = record.V0 + y * dy;
            if (px >= TextureImage.Width || py >= image.Height)
                continue; // outside the page: transparent
            var index = image.GetIndex(px, py);
            pixels[y * width + x] = index < palette.Length ? palette[index] : 0;
        }
        return new SpriteTexture(width, height, pixels);
    }
}
