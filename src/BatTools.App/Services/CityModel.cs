using System.Numerics;
using BatTools.Formats;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Maps;
using BatTools.Formats.World;
using BatTools.Rendering;

namespace BatTools.App.Services;

/// <summary>
/// The pieces of a whole district laid out by its world grid <c>CMAP</c>: where each piece lies, where its geometry comes from
/// (<c>*_CHUNK.MCD</c>, chosen by the group of the tile id) and the sprites of the district's tile pages in one atlas. Meshes are
/// built on demand by <see cref="BuildMesh"/> (safe from several threads); a mesh is in piece coordinates (x and z relative to the
/// middle of the piece), so a piece that stands on several cells is built once and drawn at several offsets.
/// </summary>
/// <remarks>
/// The day of an exterior is the archive that holds the <c>CMAP</c> (<c>E1</c> / <c>E2</c> / <c>E3</c>), whose <c>*_TPAGE.MCD</c> carries the
/// tile pages; interiors use their own <c>X_CHUNK.MCD</c> and <c>X_TPAGE.MCD</c>. Pieces are placed at
/// <c>(column * 32768 + 16384, row * 32768 + 16384)</c>: the vertex x / z of a piece are relative to its middle, and neighbours share
/// their edge vertices (checked on the exterior: of 753 east and 765 south neighbour pairs with vertices on both edges, about three
/// quarters have a vertex in common, with the same orientation of x and z as the cells, rows growing with z).
/// </remarks>
public sealed class CityModel
{
    private readonly IGameFiles _files;
    private readonly ChunkArchives _chunks;
    private readonly IReadOnlyList<int>? _uvFlags, _handlerFlags;
    private readonly Dictionary<string, TilePageSprites> _pages;

    private CityModel(IGameFiles files, ChunkArchives chunks, Dictionary<string, TilePageSprites> pages, SpriteAtlas atlas,
        IReadOnlyList<PlacedPiece> placements, IReadOnlyDictionary<int, CityPiece> pieces, ExeInfo? exe, string description)
    {
        _files = files;
        _chunks = chunks;
        _pages = pages;
        Atlas = atlas;
        Placements = placements;
        Pieces = pieces;
        Description = description;
        (_uvFlags, _handlerFlags) = MapTextureLoader.FlagsOf(exe);
    }

    /// <summary>One atlas of every sprite of the district's tile pages.</summary>
    public SpriteAtlas Atlas { get; }

    /// <summary>Cells whose piece exists in the chunk archive, row by row.</summary>
    public IReadOnlyList<PlacedPiece> Placements { get; }

    /// <summary>The distinct pieces by tile id (their meshes are filled in by the caller through <see cref="BuildMesh"/>).</summary>
    public IReadOnlyDictionary<int, CityPiece> Pieces { get; }

    /// <summary>What was found, for the status line.</summary>
    public string Description { get; }

    /// <summary>
    /// Opens the district whose <c>CMAP</c> is at <paramref name="gridPath"/> (<c>SECT1/E1.MCD/CMAP</c>); null with a <paramref name="reason"/>
    /// when the district has no chunk archive on the disc (the spare copy in <c>INGAME.MCD</c>, <c>IU</c>).
    /// </summary>
    public static CityModel? Open(IGameFiles files, string gridPath, WorldGrid grid, ExeInfo? exe, out string reason)
    {
        reason = "";
        var slash = gridPath.LastIndexOf('/');
        var mcdPath = slash < 0 ? "" : gridPath[..slash];
        var directorySlash = mcdPath.LastIndexOf('/');
        var directory = directorySlash < 0 ? "" : mcdPath[..(directorySlash + 1)];
        var mcdName = mcdPath[(directorySlash + 1)..];
        if (!mcdName.EndsWith(".MCD", StringComparison.OrdinalIgnoreCase))
        {
            reason = "The world grid is not inside a district archive, so the pieces cannot be found.";
            return null;
        }
        var district = mcdName[..^4];

        var own = directory + district + "_CHUNK.MCD";
        Func<int, string?> chunkOf;
        string? fallbackTexturesDirectory = null;
        if (files.Exists(own))
        {
            chunkOf = _ => own;
        }
        else
        {
            // The exterior grids (E1 / E2 / E3, and the byte-identical copies in IU and INGAME) take their pieces from the six exterior
            // chunk files, wherever the district archive itself lies.
            var exteriorDirectory = files.EnumeratePaths()
                .Where(path => path.EndsWith("EA_CHUNK.MCD", StringComparison.OrdinalIgnoreCase))
                .Select(path => path[..^"EA_CHUNK.MCD".Length]).FirstOrDefault();
            var exterior = exteriorDirectory is null ? [] : ChunkGroups.ExteriorFiles.Select(n => exteriorDirectory + n).ToArray();
            if (exterior.Length == 0 || !exterior.All(files.Exists))
            {
                reason = $"{district}.MCD has no {district}_CHUNK.MCD and the exterior chunk files (EA .. ES_CHUNK.MCD) are not on the disc.";
                return null;
            }
            chunkOf = group => ChunkGroups.FileIndex(group) is var i and >= 0 ? exterior[i] : null;
            exteriorDirectory ??= directory;
            fallbackTexturesDirectory = exteriorDirectory;
        }

        // Tile pages: the district's own archive (anywhere on the disc: IU_TPAGE.MCD lies in another folder than IU.MCD), else day 1.
        var tpageName = district + "_TPAGE.MCD";
        var tpage = files.EnumeratePaths().FirstOrDefault(path => path.EndsWith(tpageName, StringComparison.OrdinalIgnoreCase) &&
                                                                 (path.Length == tpageName.Length || path[path.Length - tpageName.Length - 1] == '/'));
        var tpageNote = "";
        if (tpage is null && fallbackTexturesDirectory is not null && files.Exists(fallbackTexturesDirectory + "E1_TPAGE.MCD"))
        {
            tpage = fallbackTexturesDirectory + "E1_TPAGE.MCD";
            tpageNote = $" · no {tpageName}, textures of E1_TPAGE.MCD";
        }
        var pages = tpage is not null ? MapTextureLoader.LoadAllPages(files, tpage) : [];
        if (fallbackTexturesDirectory is not null && tpage is not null && !tpage.EndsWith("/E1_TPAGE.MCD", StringComparison.Ordinal) &&
            files.Exists(fallbackTexturesDirectory + "E1_TPAGE.MCD"))
        {
            // A small own archive (IU_TPAGE.MCD: 4 pages) cannot dress the whole exterior: the pages it lacks come from day 1 (a guess).
            var ownPages = pages.Count;
            foreach (var (name, page) in MapTextureLoader.LoadAllPages(files, fallbackTexturesDirectory + "E1_TPAGE.MCD"))
                pages.TryAdd(name, page);
            tpageNote = $" · {ownPages} pages of {tpageName}, the others from E1_TPAGE.MCD (a guess)";
        }
        var atlas = SpriteAtlas.Pack(
            pages.Values.SelectMany(p => p.Sprites).Where(s => s is { Width: > 0, Height: > 0 }).Select(s => s!), SpriteAtlas.MaxSize);

        var chunks = new ChunkArchives(files, chunkOf);
        var placements = new List<PlacedPiece>();
        var pieces = new Dictionary<int, CityPiece>();
        var missing = 0;
        foreach (var placed in grid.Pieces())
        {
            if (!pieces.ContainsKey(placed.TileId))
            {
                if (chunks.Find(placed.TileId) is null)
                {
                    missing++;
                    continue;
                }
                pieces[placed.TileId] = new CityPiece(placed.TileId);
            }
            placements.Add(placed);
        }
        var description = $"{district}: {placements.Count} pieces on the grid ({pieces.Count} distinct), " +
                          $"{pages.Count} tile pages, atlas {atlas.Width} x {atlas.Height}" +
                          (missing > 0 ? $", {missing} cells name a piece that is not in the chunk archive" : "") +
                          (pages.Count == 0 ? $" · no tile pages: flat shading" : tpageNote);
        return new CityModel(files, chunks, pages, atlas, placements, pieces, exe, description);
    }

    /// <summary>Builds the mesh of one piece for the given display settings (solid / edges / textured / culling / undrawn); null when the piece cannot be read.</summary>
    public ModelScene? BuildMesh(int tileId, ModelViewSettings settings)
    {
        MapPiece piece;
        try
        {
            if (_chunks.Find(tileId) is not { } located)
                return null;
            piece = MapPiece.Read(_files.ReadRange(located.Archive, located.Entry.Offset, checked((int)located.Entry.Length)).Span);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            return null;
        }

        var keys = piece.TextureKeys;
        IReadOnlyList<SpriteTexture?> Table(int k) =>
            keys[k].IsUsed && _pages.TryGetValue(keys[k].PageName, out var page) && (page.Depth == 4) == keys[k].Is4Bit ? page.Sprites : [];
        var textures = new ModelTextures(Table(0), _uvFlags, Enumerable.Range(1, 5).Select(Table).ToList());
        var mesh = new ModelSceneBuilder().Build(piece.MeshVertices, piece.ResolvedPrimitives(_handlerFlags), settings, textures, null, Atlas);
        mesh.Trim();
        return mesh;
    }

    /// <summary>World position of the middle of a piece, in units, with the grid origin at the corner of cell (0, 0).</summary>
    public static Vector3 CentreOf(PlacedPiece piece) =>
        new(piece.Column * (float)PlacedPiece.Size + PlacedPiece.Size / 2, 0, piece.Row * (float)PlacedPiece.Size + PlacedPiece.Size / 2);

    /// <summary>Finds the sub file of a tile id; keeps the directory of every chunk archive (shared by the worker threads).</summary>
    private sealed class ChunkArchives(IGameFiles files, Func<int, string?> chunkOf)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, McdEntry[]> _directories = [];

        public (string Archive, McdEntry Entry)? Find(int tileId)
        {
            if (chunkOf(tileId >> 8) is not { } archive)
                return null;
            McdEntry[] entries;
            lock (_gate)
            {
                if (!_directories.TryGetValue(archive, out entries!))
                    _directories[archive] = entries =
                        McdArchive.ReadDirectory(files.ReadRange(archive, 0, McdArchive.SlotCount * McdArchive.EntrySize).Span).ToArray();
            }
            var name = WorldGrid.PieceName(tileId);
            var entry = entries.FirstOrDefault(e => e.Name == name);
            return entry is null || entry.Offset + entry.Length > files.GetLength(archive) ? null : (archive, entry);
        }
    }
}
