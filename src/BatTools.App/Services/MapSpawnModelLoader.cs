using BatTools.Formats;
using BatTools.Formats.Containers;
using BatTools.Formats.Enemies;
using BatTools.Formats.Exe;
using BatTools.Formats.Levels;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;
using BatTools.Formats.World;
using BatTools.Rendering;

namespace BatTools.App.Services;

/// <summary>Placed geometry in the same order as the enemy and pickup records, for one map texture source.</summary>
public sealed record MapSpawnModels(IReadOnlyList<ModelPart?> Parts);

/// <summary>Resolves the model numbers of spawn records against the archives loaded for their level.</summary>
public static class MapSpawnModelLoader
{
    public static IReadOnlyDictionary<string, MapSpawnModels> Load(IGameFiles files, string mapPath, MapPiece map,
        MapTextureSet? mapTextures, ExeInfo? exe, Func<IReadOnlyList<TextureFormEntry>> allTextures)
    {
        var result = new Dictionary<string, MapSpawnModels>(StringComparer.OrdinalIgnoreCase);
        var slash = mapPath.LastIndexOf('/');
        if (map.Enemies + map.Pickups == 0 || slash < 0)
            return result;
        var chunkPath = mapPath[..slash];
        var candidates = Districts(files, chunkPath, exe);
        var commonPath = exe?.AssetPath(0) ?? "GFX0/INGAME.MCD";
        var common = ReadForms(files, commonPath, n => n == "PIKM");
        var enemyTypes = ReadEnemyTypes(files, commonPath);
        var districts = candidates.ToDictionary(path => path, path => ReadForms(files, path, IsDistrictForm), StringComparer.OrdinalIgnoreCase);
        var assets = new PlacedModels(files, exe, allTextures);
        var sources = mapTextures?.Sources;

        if (sources is not { Count: > 0 })
            result[""] = Assemble(null);
        else
            foreach (var source in sources)
                result[source.Archive] = Assemble(source);
        return result;

        MapSpawnModels Assemble(MapTextureSource? source)
        {
            const string suffix = "_TPAGE.MCD";
            var archive = source?.Archive;
            var primary = archive is not null && archive.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                ? archive[..^suffix.Length] + ".MCD" : null;
            var levels = districts
                .Where(kv => primary is null || !IsExteriorDistrict(primary) || kv.Key.Equals(primary, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(kv => Coverage(kv.Value, map))
                .ThenByDescending(kv => kv.Key.Equals(primary, StringComparison.OrdinalIgnoreCase))
                .SelectMany(kv => kv.Value)
                .ToArray();
            var parts = new List<ModelPart?>(map.Enemies + map.Pickups);
            foreach (var enemy in map.EnemyTable)
                parts.Add(assets.Place(Find(levels, enemy.Model, enemy: true), map.SpawnPosition(enemy),
                    enemy.Yaw, InitialAnimation(enemyTypes, enemy), map.TextureKeys, source));
            foreach (var pickup in map.PickupTable)
                parts.Add(assets.Place(Find(levels, pickup.Model, enemy: false) ?? Find(common, pickup.Model, enemy: false),
                    map.SpawnPosition(pickup), 0, -1, map.TextureKeys, source));
            return new MapSpawnModels(parts);
        }
    }

    // The game's initialization reads animation slot 4 of the enemy type.
    private static int InitialAnimation(EnemyTypeFile? types, MapEnemy enemy) =>
        types is not null && enemy.Type < types.Records.Count ? types.Records[enemy.Type].Animation(4) : -1;

    /// <summary>Keeps model forms, textures and posed meshes available across all pieces of the same grid.</summary>
    internal sealed class DistrictSpawnLibrary(IGameFiles files, string district, string? sharedInteriorChunk,
        ExeInfo? exe, Func<IReadOnlyList<TextureFormEntry>> allTextures)
    {
        private readonly IReadOnlyList<FormEntry> _district = ReadForms(files, district, IsDistrictForm);
        // Mission variants can use the same map pieces with different model tables.
        private readonly IReadOnlyList<FormEntry> _variants = sharedInteriorChunk is null ? [] :
            Districts(files, sharedInteriorChunk, exe).Where(path => !path.Equals(district, StringComparison.OrdinalIgnoreCase))
                .SelectMany(path => ReadForms(files, path, IsDistrictForm)).ToArray();
        private readonly IReadOnlyList<FormEntry> _common = ReadForms(files, exe?.AssetPath(0) ?? "GFX0/INGAME.MCD", n => n == "PIKM");
        private readonly EnemyTypeFile? _enemyTypes = ReadEnemyTypes(files, exe?.AssetPath(0) ?? "GFX0/INGAME.MCD");
        private readonly PlacedModels _assets = new(files, exe, allTextures);

        public ModelPart? Place(MapPiece piece, MapEnemy enemy, ModelVertex position, MapTextureSource source) =>
            _assets.Place(FindDistrictModel(enemy.Model, enemy: true), position, enemy.Yaw, InitialAnimation(_enemyTypes, enemy),
                piece.TextureKeys, source);

        public ModelPart? Place(MapPiece piece, MapPickup pickup, ModelVertex position, MapTextureSource source) =>
            _assets.Place(FindDistrictModel(pickup.Model, enemy: false) ?? Find(_common, pickup.Model, enemy: false), position,
                0, -1, piece.TextureKeys, source);

        public ModelPart? Place(MapPiece piece, int? model, ModelVertex position, int yaw, MapTextureSource source) =>
            model is { } number
                ? _assets.Place(FindDistrictModel(number, enemy: false) ?? Find(_common, number, enemy: false),
                    position, yaw, -1, piece.TextureKeys, source)
                : null;

        private (FormEntry Entry, ModelMesh Mesh)? FindDistrictModel(int number, bool enemy) =>
            Find(_district, number, enemy) ?? Find(_variants, number, enemy);
    }

    private sealed class PlacedModels(IGameFiles files, ExeInfo? exe, Func<IReadOnlyList<TextureFormEntry>> allTextures)
    {
        private readonly IReadOnlyList<int>? _flags = exe is null ? null : ModelTextureLoader.UvFlagsOf(exe);
        private readonly SineTable _sine = exe?.SineTable ?? SineTable.Computed;
        private readonly Dictionary<FormEntry, ModelTextureSet> _textures = [];
        private readonly Dictionary<(ModelMesh Mesh, int Animation), IReadOnlyList<ModelVertex>> _posed = [];

        public ModelPart? Place((FormEntry Entry, ModelMesh Mesh)? match, ModelVertex? position, int yaw, int animation,
            IReadOnlyList<MapTextureKey> keys, MapTextureSource? source)
        {
            if (match is not { } model || position is not { } origin || model.Mesh.Vertices.Count == 0)
                return null;
            var (entry, mesh) = model;
            if (!_posed.TryGetValue((mesh, animation), out var vertices))
                _posed[(mesh, animation)] = vertices = Pose(entry.Form, mesh, animation, _sine, exe);
            var baseline = mesh.IsBig ? vertices.Min(v => v.Y) : 0;
            var rotation = FixedMatrix.RotateY(yaw, _sine);
            var placed = new ModelVertex[vertices.Count];
            for (var i = 0; i < placed.Length; i++)
            {
                var v = vertices[i];
                var r = rotation.TransformPoint(v.X, 0, v.Z);
                placed[i] = new ModelVertex(
                    (short)Math.Clamp(origin.X + r.X, short.MinValue, short.MaxValue),
                    (short)Math.Clamp(origin.Y + v.Y - baseline, short.MinValue, short.MaxValue),
                    (short)Math.Clamp(origin.Z + r.Z, short.MinValue, short.MaxValue));
            }

            if (mesh.TextureSet == 'w')
                return TileMapped(mesh, keys, source, placed, _flags);
            if (!_textures.TryGetValue(entry, out var set))
            {
                try
                {
                    set = ModelTextureLoader.Load(files, entry.Path, entry.Form, _flags, null, _sine, allTextures);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException)
                {
                    set = new ModelTextureSet(new Dictionary<char, ModelTextureSource>(), _flags, null);
                }
                _textures[entry] = set;
            }
            var modelTexture = set.Sets.TryGetValue(char.ToLowerInvariant(mesh.TextureSet), out var sprites)
                ? new ModelTextures(sprites.Sprites, _flags)
                : null;
            return new ModelPart(placed, mesh.Primitives, modelTexture);
        }
    }

    private sealed record FormEntry(string Path, ModelForm Form);

    private static EnemyTypeFile? ReadEnemyTypes(IGameFiles files, string archive)
    {
        if (!files.Exists(archive))
            return null;
        try
        {
            var entry = McdArchive.ReadDirectory(files.ReadRange(archive, 0, McdArchive.SectorSize).Span)
                .FirstOrDefault(e => EnemyTypeFile.IsEnemyTypeName(e.Name));
            return entry is null ? null : EnemyTypeFile.Read(files.ReadRange(archive, entry.Offset, checked((int)entry.Length)).Span);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return null;
        }
    }

    private static IReadOnlyList<FormEntry> ReadForms(IGameFiles files, string archive, Func<string, bool> include)
    {
        var result = new List<FormEntry>();
        if (!files.Exists(archive))
            return result;
        try
        {
            var entries = McdArchive.ReadDirectory(files.ReadRange(archive, 0, McdArchive.SectorSize).Span);
            foreach (var entry in entries.Where(e => include(e.Name)))
            {
                try
                {
                    var bytes = files.ReadRange(archive, entry.Offset, checked((int)entry.Length));
                    if (ModelForm.IsModelForm(bytes.Span))
                        result.Add(new FormEntry($"{archive}/{entry.Name}", ModelForm.Read(bytes.Span)));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException)
                {
                    // One unreadable model form must not hide the rest of the map.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
        }
        return result;
    }

    private static bool IsDistrictForm(string name) =>
        name is "MODL" or "MNME" || name is ['N', 'M', 'E', >= '0' and <= '9'];

    private static bool IsExteriorDistrict(string path) =>
        Path.GetFileNameWithoutExtension(path) is "E1" or "E2" or "E3";

    private static IReadOnlyList<string> Districts(IGameFiles files, string chunkPath, ExeInfo? exe)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var levels = exe?.AssetPath(9);
        if (levels is not null && files.Exists(levels))
        {
            try
            {
                foreach (var level in LevelDescriptors.Read(files.ReadAll(levels).Span).Levels)
                    if (Enumerable.Range(0, LevelRecord.ChunkFileCount).Any(i =>
                        string.Equals(chunkPath, exe!.AssetPath(level.ChunkFile(i)), StringComparison.OrdinalIgnoreCase))
                        && exe!.AssetPath(level.MainFile) is { } path && files.Exists(path))
                        paths.Add(path);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
            }
        }
        const string suffix = "_CHUNK.MCD";
        if (paths.Count == 0 && chunkPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            var stem = chunkPath[..^suffix.Length];
            if (files.Exists(stem + ".MCD"))
                paths.Add(stem + ".MCD");
            else if (ChunkGroups.ExteriorFiles.Contains(Path.GetFileName(chunkPath), StringComparer.OrdinalIgnoreCase))
            {
                var dir = chunkPath[..(chunkPath.LastIndexOf('/') + 1)];
                foreach (var day in new[] { "E1", "E2", "E3" })
                    if (files.Exists(dir + day + ".MCD"))
                        paths.Add(dir + day + ".MCD");
            }
        }
        return paths.ToArray();
    }

    private static int Coverage(IReadOnlyList<FormEntry> forms, MapPiece map) =>
        map.EnemyTable.Count(enemy => Find(forms, enemy.Model, enemy: true) is not null)
        + map.PickupTable.Count(pickup => Find(forms, pickup.Model, enemy: false) is not null);

    private static (FormEntry Entry, ModelMesh Mesh)? Find(IEnumerable<FormEntry> forms, int number, bool enemy)
    {
        (FormEntry, ModelMesh)? found = null;
        foreach (var entry in forms)
        foreach (var mesh in entry.Form.Meshes)
        {
            if (mesh.Number != number)
                continue;
            if (mesh.IsBig == enemy)
                return (entry, mesh);
            found ??= (entry, mesh);
        }
        return found;
    }

    private static IReadOnlyList<ModelVertex> Pose(ModelForm form, ModelMesh mesh, int preferredAnimation, SineTable sine, ExeInfo? exe)
    {
        if (!mesh.IsBig)
            return mesh.Vertices;

        // MapCommandCodeToValue selects ScaleVectors for this enemy. DrawMocapCharacter starts the actor matrix at 1/16
        // and applies that vector before building the pose. ModelChunkHandlerLarge's factor of 14 is for collision bounds.
        var scaleIndex = mesh.Number switch
        {
            0x29 => 4,
            0x2A or 0x30 => 6,
            0x2C => 5,
            0x2D => 7,
            _ => 0,
        };
        var (sx, sy, sz) = exe?.ActorScale(scaleIndex) ?? (SineTable.One, SineTable.One, SineTable.One);
        var actor = new FixedMatrix([(short)(sx >> 4), 0, 0, 0, (short)(sy >> 4), 0, 0, 0, (short)(sz >> 4)], [0, 0, 0]);

        if (form.SkeletonOf(mesh) is { } skeleton && form.SkinOf(mesh) is { } skin)
        {
            var animation = form.Animations.Where(a => a.Keys > 0 && a.Tracks.Count == skeleton.TrackCount)
                .OrderByDescending(a => a.Number == preferredAnimation).FirstOrDefault();
            if (animation is not null)
                return SkeletonPose.Compute(skeleton, animation, 0, sine, rootMotion: false, actorMatrix: actor).Apply(mesh.Vertices, skin);
        }

        return mesh.Vertices.Select(vertex =>
        {
            var (x, y, z) = actor.TransformVertex(vertex.X, vertex.Y, vertex.Z);
            return new ModelVertex(x, y, z);
        }).ToArray();
    }

    private static ModelPart TileMapped(ModelMesh mesh, IReadOnlyList<MapTextureKey> keys, MapTextureSource? source,
        ModelVertex[] placed, IReadOnlyList<int>? flags)
    {
        if (source is null)
            return new ModelPart(placed, mesh.Primitives, null);
        var primitives = mesh.Primitives.Select(p =>
        {
            var uv = (int)p.Uv;
            for (var page = 0; page < keys.Count; page++)
            {
                var count = keys[page].IsUsed ? keys[page].Extra : 0;
                if (uv < count)
                    return p with { Uv = (ushort)(page << 13 | uv) };
                uv -= count;
            }
            return p with { Uv = 0xFFFF };
        }).ToArray();
        return new ModelPart(placed, primitives, new ModelTextures(source.Pages[0] ?? [], flags,
            source.Pages.Skip(1).Select(page => page ?? []).ToArray()));
    }
}
