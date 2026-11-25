using System.Numerics;
using BatTools.Formats;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Levels;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;
using BatTools.Formats.World;
using BatTools.Rendering;

namespace BatTools.App.Services;

[Flags]
public enum CitySpawnDisplay
{
    None = 0,
    Enemies = 1,
    Pickups = 2,
    Models = 4,
    Objects = 8,
    Lifts = 16,
}

/// <summary>A spawn in the local coordinates of its map piece.</summary>
public readonly record struct CitySpawn(CitySpawnDisplay Kind, ModelMarker Marker, ModelPart? Model, string Caption)
{
    public bool InitiallyPresent { get; init; } = true;
    public SpawnProgressWindow? ProgressWindow { get; init; }

    public Vector3 LabelPosition { get; } = FindLabelPosition(Marker, Model);

    private static Vector3 FindLabelPosition(ModelMarker marker, ModelPart? model)
    {
        var position = marker.Position;
        if (model is not { Vertices.Count: > 0 })
            return new Vector3(position.X, position.Y + 16, position.Z);

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var vertex in model.Vertices)
        {
            var point = new Vector3(vertex.X, vertex.Y, vertex.Z);
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
        return (min + max) * 0.5f;
    }
}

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
    private readonly ChunkArchives _chunks;
    private readonly WorldGrid _grid;
    private readonly TintTable? _tints;
    private readonly IReadOnlyList<int>? _uvFlags, _handlerFlags;
    private readonly Dictionary<string, TilePageSprites> _pages;
    private readonly IReadOnlyDictionary<int, CitySpawn[]> _spawns;

    private CityModel(ChunkArchives chunks, Dictionary<string, TilePageSprites> pages, SpriteAtlas atlas,
        IReadOnlyList<PlacedPiece> placements, IReadOnlyDictionary<int, CityPiece> pieces, IReadOnlyDictionary<int, CitySpawn[]> spawns,
        ExeInfo? exe, LevelRecord? level, SpriteTexture?[] sky, WorldGrid grid, TintTable? tints, string description)
    {
        _chunks = chunks;
        _grid = grid;
        _tints = tints;
        _pages = pages;
        _spawns = spawns;
        Atlas = atlas;
        Sky = sky;
        Placements = placements;
        Pieces = pieces;
        Description = description;
        if (level is not null && level.FogFar > level.FogNear && level.FogNear > 0)
            FogRange = new Vector2(level.FogNear, level.FogFar);
        (_uvFlags, _handlerFlags) = MapTextureLoader.FlagsOf(exe);
    }

    /// <summary>One atlas of every sprite of the district's tile pages.</summary>
    public SpriteAtlas Atlas { get; }

    public IReadOnlyList<SpriteTexture?> Sky { get; }

    /// <summary>Cells whose piece exists in the chunk archive, row by row.</summary>
    public IReadOnlyList<PlacedPiece> Placements { get; }

    /// <summary>The distinct pieces by tile id (their meshes are filled in by the caller through <see cref="BuildMesh"/>).</summary>
    public IReadOnlyDictionary<int, CityPiece> Pieces { get; }

    /// <summary>What was found, for the status line.</summary>
    public string Description { get; }

    public Vector2 FogRange { get; }

    public IEnumerable<CitySpawn> Spawns(int tileId, byte? missionProgress)
    {
        if (!_spawns.TryGetValue(tileId, out var spawns))
            yield break;

        foreach (var spawn in spawns)
            if (missionProgress is not { } progress ||
                (spawn.InitiallyPresent && (spawn.ProgressWindow?.Contains(progress) ?? true)))
                yield return spawn;
    }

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
        var level = FindLevel(files, exe, mcdPath);

        var own = directory + district + "_CHUNK.MCD";
        Func<int, string?> chunkOf;
        string? fallbackTexturesDirectory = null;
        string? exteriorModelArchive = null;
        string? sharedInteriorChunk = null;
        if (level is not null && exe is not null)
        {
            var singleArchive = exe.AssetPath(level.ChunkFile(0));
            if (Enumerable.Range(1, LevelRecord.ChunkFileCount - 1).All(i => level.ChunkFile(i) == LevelRecord.NoFile))
            {
                chunkOf = _ => singleArchive;
                sharedInteriorChunk = singleArchive;
            }
            else
                chunkOf = group => ChunkGroups.FileIndex(group) is var i and >= 0 ? exe.AssetPath(level.ChunkFile(i)) : null;
        }
        else if (files.Exists(own))
        {
            chunkOf = _ => own;
        }
        else
        {
            // The exterior grids (E1 / E2 / E3, and the byte-identical copies in IU and INGAME) take their pieces from the six exterior
            // chunk files, wherever the district archive itself lies.
            var exteriorDirectory = ExteriorDirectory(files);
            var exterior = exteriorDirectory is null ? [] : ChunkGroups.ExteriorFiles.Select(n => exteriorDirectory + n).ToArray();
            if (exterior.Length == 0 || !exterior.All(files.Exists))
            {
                reason = $"{district}.MCD has no {district}_CHUNK.MCD and the exterior chunk files (EA .. ES_CHUNK.MCD) are not on the disc.";
                return null;
            }
            chunkOf = group => ChunkGroups.FileIndex(group) is var i and >= 0 ? exterior[i] : null;
            exteriorDirectory ??= directory;
            fallbackTexturesDirectory = exteriorDirectory;
            var day = exteriorDirectory + "E1.MCD";
            if (district is not ("E1" or "E2" or "E3") && files.Exists(day))
                exteriorModelArchive = day;
        }

        var tilePages = ReadTexturePages(files, mcdPath, exe?.AssetPath(level?.TpageFile ?? LevelRecord.NoFile), fallbackTexturesDirectory);
        var pages = tilePages.Pages.ToDictionary(p => p.Name, p => MapTextureLoader.DecodePage(p.Page), StringComparer.OrdinalIgnoreCase);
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
        var spawns = LoadSpawns(files, chunks, pieces.Keys, pages, exteriorModelArchive ?? mcdPath, sharedInteriorChunk, exe);
        var spawnSprites = spawns.Values.SelectMany(group => group).Select(spawn => spawn.Model).OfType<ModelPart>().SelectMany(part => part.Primitives
            .Select(p => part.Textures?.Page(p.UvPage) is { } page && p.UvIndex < page.Count ? page[p.UvIndex] : null));
        var sky = LoadSky(files, mcdPath, level);
        var atlas = SpriteAtlas.Pack(sky.Concat(pages.Values.SelectMany(p => p.Sprites)).Concat(spawnSprites)
            .OfType<SpriteTexture>().Where(s => s.Width > 0 && s.Height > 0), SpriteAtlas.MaxSize);
        var description = $"{district}: {placements.Count} pieces on the grid ({pieces.Count} distinct), " +
                          $"{pages.Count} tile pages, atlas {atlas.Width} x {atlas.Height}" +
                          (missing > 0 ? $", {missing} cells name a piece that is not in the chunk archive" : "") +
                          (pages.Count == 0 ? $" · no tile pages: flat shading" : tilePages.Note);
        return new CityModel(chunks, pages, atlas, placements, pieces, spawns, exe, level, sky, grid, LoadTints(files, mcdPath), description);
    }

    private static TintTable? LoadTints(IGameFiles files, string archive)
    {
        var entry = McdArchive.ReadDirectory(files.ReadRange(archive, 0, McdArchive.SectorSize).Span)
            .FirstOrDefault(entry => TintTable.IsTintName(entry.Name));
        return entry is not null && entry.Length >= TintTable.TableSize &&
            entry.Offset + entry.Length <= files.GetLength(archive)
            ? TintTable.Read(files.ReadRange(archive, entry.Offset, TintTable.TableSize).Span)
            : null;
    }

    public Vector3 TintOf(PlacedPiece piece)
    {
        var colour = WorldGrid.ColourIndex(_grid.Words[piece.Row * WorldGrid.Side + piece.Column]);
        return _tints?.Colours[colour] is { } tint ? new Vector3(tint.R, tint.G, tint.B) : new Vector3(128);
    }

    private static SpriteTexture?[] LoadSky(IGameFiles files, string archive, LevelRecord? level)
    {
        if (level is null || (level.Flags & 0x10) == 0 || level.TexturesKind9 < 16)
            return [];

        var form = ModelTextureLoader.ScanArchive(files, archive).FirstOrDefault(form => form.Name == "TPGE");
        if (form is null)
            return [];

        // Texture set 9 is encoded as 'c' by Textures_GetTexPage.
        var sprites = ModelUv.BuildSpriteTable(form.Pages, 'c');
        if (sprites.Count < 16)
            return [];

        var missingPalettes = 0;
        return sprites.Take(16).Select(sprite => ModelTextureLoader.Decode(sprite, ref missingPalettes)).ToArray();
    }

    public static DistrictTilePages ReadTexturePages(IGameFiles files, string gridPath, ExeInfo? exe)
    {
        var slash = gridPath.LastIndexOf('/');
        if (slash < 0)
            return new DistrictTilePages([], "");
        var archive = gridPath[..slash];
        if (!archive.EndsWith(".MCD", StringComparison.OrdinalIgnoreCase))
            return new DistrictTilePages([], "");
        var level = FindLevel(files, exe, archive);
        var exterior = level is null && !files.Exists(archive[..^4] + "_CHUNK.MCD") ? ExteriorDirectory(files) : null;
        return ReadTexturePages(files, archive, exe?.AssetPath(level?.TpageFile ?? LevelRecord.NoFile), exterior);
    }

    private static DistrictTilePages ReadTexturePages(IGameFiles files, string districtArchive, string? preferred, string? exteriorDirectory)
    {
        var name = Path.GetFileNameWithoutExtension(districtArchive) + "_TPAGE.MCD";
        var primary = preferred is not null && files.Exists(preferred) ? preferred :
            files.EnumeratePaths().FirstOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));
        var fallback = exteriorDirectory is null ? null : exteriorDirectory + "E1_TPAGE.MCD";
        var pages = new Dictionary<string, NamedMapTilePage>(StringComparer.OrdinalIgnoreCase);
        if (primary is not null)
            foreach (var page in MapTextureLoader.ReadAllPages(files, primary))
                pages.TryAdd(page.Name, page);
        var note = "";
        if (fallback is not null && !string.Equals(primary, fallback, StringComparison.OrdinalIgnoreCase) && files.Exists(fallback))
        {
            var primaryCount = pages.Count;
            foreach (var page in MapTextureLoader.ReadAllPages(files, fallback))
                pages.TryAdd(page.Name, page);
            if (pages.Count > primaryCount)
                note = primaryCount == 0 ? $" ? using {Path.GetFileName(fallback)}"
                    : $" ? {primaryCount} district pages, {pages.Count - primaryCount} from {Path.GetFileName(fallback)}";
        }
        return new DistrictTilePages(pages.Values.OrderBy(page => page.Name, StringComparer.OrdinalIgnoreCase).ToArray(), note);
    }

    private static string? ExteriorDirectory(IGameFiles files) => files.EnumeratePaths()
        .Where(path => path.EndsWith("EA_CHUNK.MCD", StringComparison.OrdinalIgnoreCase))
        .Select(path => path[..^"EA_CHUNK.MCD".Length]).FirstOrDefault();

    private static LevelRecord? FindLevel(IGameFiles files, ExeInfo? exe, string archive)
    {
        if (exe?.AssetPath(9) is not { } path || !files.Exists(path))
            return null;
        try
        {
            return LevelDescriptors.Read(files.ReadAll(path).Span).Levels.FirstOrDefault(level =>
                string.Equals(exe.AssetPath(level.MainFile), archive, StringComparison.OrdinalIgnoreCase)
                && exe.AssetPath(level.ChunkFile(0)) is { } chunk && files.Exists(chunk));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static Dictionary<int, CitySpawn[]> LoadSpawns(IGameFiles files, ChunkArchives chunks, IEnumerable<int> tileIds,
        Dictionary<string, TilePageSprites> pages, string district, string? sharedInteriorChunk, ExeInfo? exe)
    {
        var result = new Dictionary<int, CitySpawn[]>();
        var textures = new Lazy<IReadOnlyList<TextureFormEntry>>(() => ModelTextureLoader.ScanDisc(files));
        var models = new MapSpawnModelLoader.DistrictSpawnLibrary(files, district, sharedInteriorChunk, exe, () => textures.Value);
        var pickupNames = PickupDescription.LoadNames(files, exe);
        foreach (var tileId in tileIds)
        {
            if (chunks.Read(tileId) is not { } piece)
                continue;
            var count = piece.Enemies + piece.Pickups + piece.Objects + piece.Lifts;
            if (count == 0)
                continue;
            var source = new MapTextureSource("", piece.TextureKeys.Select(k => SpritesOf(pages, k)).ToArray(), 0, "");
            var spawns = new List<CitySpawn>(count);
            foreach (var pickup in piece.PickupTable)
                if (piece.SpawnPosition(pickup) is { } position)
                {
                    var (name, effect) = PickupDescription.Describe(pickup, pickupNames);
                    spawns.Add(new CitySpawn(CitySpawnDisplay.Pickups, new ModelMarker(position, 0xFF4BE0B6),
                        models.Place(piece, pickup, position, source),
                        $"{name} ? #{pickup.Index} ? 0x{pickup.Kind:X2}\n{effect} ? {PickupDescription.SpawnStatus(pickup)}")
                    {
                        InitiallyPresent = pickup.Enabled && pickup.Behaviour != 2,
                        ProgressWindow = pickup.ProgressWindow,
                    });
                }
            foreach (var enemy in piece.EnemyTable)
                if (piece.SpawnPosition(enemy) is { } position)
                    spawns.Add(new CitySpawn(CitySpawnDisplay.Enemies, new ModelMarker(position, 0xFFFF6868),
                        models.Place(piece, enemy, position, source),
                        $"Enemy #{enemy.Index} · type 0x{enemy.Type:X} · model 0x{enemy.Model:X}\n" +
                        $"Power 0x{enemy.Power:X2} · flags 0x{enemy.Flags:X4}")
                    {
                        InitiallyPresent = enemy.Enabled,
                        ProgressWindow = enemy.ProgressWindow,
                    });
            foreach (var item in piece.ObjectTable)
            {
                if ((!item.InitiallyPowered && !item.CreatedAtLowPower) ||
                    (item.Kind != 0x68 && item.Behaviour >= 13) || piece.SpawnPosition(item) is not { } position)
                    continue;

                var part = item.InitiallyPowered ? models.Place(piece, item.Model, position, item.Yaw, source) : null;
                var description = item.Model is { } number ? $"model {number}" : "procedural object";
                spawns.Add(new CitySpawn(CitySpawnDisplay.Objects, new ModelMarker(position, 0xFFFFC46B), part,
                    $"Object #{item.Index} · kind 0x{item.Kind:X2} · {description}\n" +
                    $"Behaviour {item.Behaviour} · power 0x{item.Power:X2} · HP {item.Energy}")
                {
                    ProgressWindow = item.ProgressWindow,
                });
            }
            foreach (var lift in piece.LiftTable)
            {
                if (piece.SpawnPosition(lift) is not { } position)
                    continue;

                var part = models.Place(piece, lift.Model, position, 0, source);
                var name = lift.IsCeiling ? "Ceiling lift" : "Lift";
                spawns.Add(new CitySpawn(CitySpawnDisplay.Lifts, new ModelMarker(position, 0xFFBAA7FF), part,
                    $"{name} #{lift.Index} · {lift.Width}×{lift.Depth} cells\n" +
                    $"Height {lift.StartHeight} ({lift.Lower}–{lift.Upper}) · power 0x{lift.Power:X2}"));
            }
            if (spawns.Count > 0)
                result[tileId] = spawns.ToArray();
        }
        return result;
    }

    private static IReadOnlyList<SpriteTexture?>? SpritesOf(Dictionary<string, TilePageSprites> pages, MapTextureKey key) =>
        key.IsUsed && pages.TryGetValue(key.PageName, out var page) && (page.Depth == 4) == key.Is4Bit ? page.Sprites : null;

    /// <summary>Builds the mesh of one piece for the given display settings (solid / edges / textured / culling / undrawn); null when the piece cannot be read.</summary>
    public ModelScene? BuildMesh(int tileId, ModelViewSettings settings,
        CitySpawnDisplay display = CitySpawnDisplay.Enemies | CitySpawnDisplay.Pickups | CitySpawnDisplay.Models |
            CitySpawnDisplay.Objects | CitySpawnDisplay.Lifts, byte? missionProgress = null)
    {
        if (_chunks.Read(tileId) is not { } piece)
            return null;

        var keys = piece.TextureKeys;
        IReadOnlyList<SpriteTexture?> Table(int k) => SpritesOf(_pages, keys[k]) ?? [];
        var textures = new ModelTextures(Table(0), _uvFlags, Enumerable.Range(1, 5).Select(Table).ToList());
        var overlay = BuildSpawnOverlay(Spawns(tileId, missionProgress), display);
        var mesh = new ModelSceneBuilder().Build(piece.MeshVertices, piece.ResolvedPrimitives(_handlerFlags), settings, textures, overlay, Atlas, piece);
        mesh.Trim();
        return mesh;
    }

    private static ModelOverlay? BuildSpawnOverlay(IEnumerable<CitySpawn> spawns, CitySpawnDisplay display)
    {
        if ((display & ~CitySpawnDisplay.Models) == 0)
            return null;
        var parts = new List<ModelPart>();
        var markers = new List<ModelMarker>();
        foreach (var spawn in spawns)
        {
            if ((display & spawn.Kind) == 0)
                continue;
            if ((display & CitySpawnDisplay.Models) != 0 && spawn.Model is { } part)
                parts.Add(part);
            else
                markers.Add(spawn.Marker);
        }
        return parts.Count + markers.Count == 0 ? null : new ModelOverlay(Parts: parts, Markers: markers);
    }

    /// <summary>World position of the middle of a piece, in units, with the grid origin at the corner of cell (0, 0).</summary>
    public static Vector3 CentreOf(PlacedPiece piece) =>
        new(piece.Column * (float)PlacedPiece.Size + PlacedPiece.Size / 2, 0, piece.Row * (float)PlacedPiece.Size + PlacedPiece.Size / 2);

    /// <summary>Finds the sub file of a tile id; keeps the directory of every chunk archive (shared by the worker threads).</summary>
    private sealed class ChunkArchives(IGameFiles files, Func<int, string?> chunkOf)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, McdEntry[]> _directories = [];

        public MapPiece? Read(int tileId)
        {
            try
            {
                return Find(tileId) is { } located
                    ? MapPiece.Read(files.ReadRange(located.Archive, located.Entry.Offset, checked((int)located.Entry.Length)).Span)
                    : null;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return null;
            }
        }

        public (string Archive, McdEntry Entry)? Find(int tileId)
        {
            if (chunkOf(tileId >> 8) is not { } archive || !files.Exists(archive))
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
