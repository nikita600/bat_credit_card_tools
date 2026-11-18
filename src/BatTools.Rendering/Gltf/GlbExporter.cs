using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using BatTools.Formats.Models;

namespace BatTools.Rendering.Gltf;

/// <summary>One animation to export: the skin matrices of every frame (bone 0 first), played at <paramref name="FramesPerSecond"/>.</summary>
public sealed record ExportAnimation(string Name, double FramesPerSecond, IReadOnlyList<IReadOnlyList<FixedMatrix>> Frames);

/// <summary>
/// Writes a model as a binary glTF 2.0 file (<c>.glb</c>): one mesh with its sprites packed into a single RGBA atlas, and, when a skeleton
/// and a skin are given, a skin with one joint per skin record and one animation per <see cref="ExportAnimation"/>.
/// <para>
/// Conventions: the file's coordinates (y down) are mapped to <c>(x, -y, z)</c>, which makes the model upright and keeps the texture text
/// the right way round (the viewer shows the same). Quads become two triangles, the winding of the outline <c>v0, v1, v2, v3</c> is kept
/// (front faces counter-clockwise). Primitives the game never draws are left out. The game's skin matrices are absolute transforms of the
/// stored (T pose) vertices, so the joints are flat nodes with identity inverse bind matrices, animated by those matrices
/// (rotation / translation / scale taken from <c>R / 4096</c> and <c>t / 16</c>, conjugated by the axis flip; the matrices carry a small
/// shear that a node transform cannot hold, see <see cref="Decompose"/>).
/// A blended vertex gets two joints: its own bone and the blending bone with the weight of the file.
/// </para>
/// </summary>
public static class GlbExporter
{
    private const int FloatType = 5126, UnsignedShortType = 5123, UnsignedIntType = 5125;
    private const int ArrayBuffer = 34962, ElementArrayBuffer = 34963;
    private const float TextureInset = 0.01f;

    public static byte[] Export(
        ModelMesh mesh, ModelTextures? textures, ModelSkeleton? skeleton, ModelSkin? skin, IReadOnlyList<ExportAnimation> animations, string name)
    {
        var skinned = skeleton is not null && skin is not null;
        var atlas = BuildAtlas(mesh, textures);
        var influences = skinned ? BuildInfluences(mesh, skin!) : null;

        // --- geometry: one vertex per primitive corner ---
        var positions = new List<float>();
        var uvs = new List<float>();
        var joints = new List<ushort>();
        var weights = new List<float>();
        var indices = new List<uint>();
        foreach (var primitive in mesh.Primitives)
        {
            var shape = primitive.Shape;
            if (shape == PrimitiveShape.None)
                continue;
            var count = shape == PrimitiveShape.Quad ? 4 : 3;
            int[] source = [primitive.V0, primitive.V1, primitive.V2, primitive.Vertex3];
            if (source.Take(count).Any(v => v >= mesh.Vertices.Count))
                continue;

            var sprite = SpriteOf(primitive, textures);
            var corners = ModelUv.CornersFor(shape, FlagsOf(primitive, textures));
            var first = (uint)(positions.Count / 3);
            for (var i = 0; i < count; i++)
            {
                var v = mesh.Vertices[source[i]];
                positions.Add(v.X);
                positions.Add(-v.Y);
                positions.Add(v.Z);
                var (u, t) = atlas.Uv(sprite, corners[i]);
                uvs.Add(u);
                uvs.Add(t);
                if (influences is not null)
                {
                    var influence = influences[source[i]];
                    for (var k = 0; k < 4; k++)
                    {
                        joints.Add(influence.Joints[k]);
                        weights.Add(influence.Weights[k]);
                    }
                }
            }
            indices.AddRange([first, first + 1, first + 2]);
            if (count == 4)
                indices.AddRange([first, first + 2, first + 3]);
        }

        var binary = new BufferBuilder();
        var json = new Dictionary<string, object?> { ["asset"] = new Dictionary<string, object?> { ["version"] = "2.0", ["generator"] = "BatTools" } };
        var accessors = new List<object>();
        var attributes = new Dictionary<string, object?>();

        if (indices.Count == 0)
            throw new InvalidOperationException($"{mesh.Id}: no drawable primitive to export.");

        // Positions with the bounds glTF requires.
        var min = new[] { float.MaxValue, float.MaxValue, float.MaxValue };
        var max = new[] { float.MinValue, float.MinValue, float.MinValue };
        for (var i = 0; i < positions.Count; i++)
        {
            min[i % 3] = Math.Min(min[i % 3], positions[i]);
            max[i % 3] = Math.Max(max[i % 3], positions[i]);
        }
        attributes["POSITION"] = AddAccessor(accessors, binary.AddFloats(positions, ArrayBuffer), FloatType, positions.Count / 3, "VEC3", min, max);
        attributes["TEXCOORD_0"] = AddAccessor(accessors, binary.AddFloats(uvs, ArrayBuffer), FloatType, uvs.Count / 2, "VEC2");
        if (skinned)
        {
            attributes["JOINTS_0"] = AddAccessor(accessors, binary.AddUShorts(joints, ArrayBuffer), UnsignedShortType, joints.Count / 4, "VEC4");
            attributes["WEIGHTS_0"] = AddAccessor(accessors, binary.AddFloats(weights, ArrayBuffer), FloatType, weights.Count / 4, "VEC4");
        }
        var indexAccessor = AddAccessor(accessors, binary.AddUInts(indices, ElementArrayBuffer), UnsignedIntType, indices.Count, "SCALAR");

        // --- texture, material, mesh ---
        var png = PngEncoder.Encode(atlas.Width, atlas.Height, atlas.Pixels);
        var imageView = binary.AddBytes(png, null);
        json["images"] = new[] { new Dictionary<string, object?> { ["bufferView"] = imageView, ["mimeType"] = "image/png" } };
        json["samplers"] = new[] { new Dictionary<string, object?> { ["magFilter"] = 9728, ["minFilter"] = 9728, ["wrapS"] = 33071, ["wrapT"] = 33071 } };
        json["textures"] = new[] { new Dictionary<string, object?> { ["sampler"] = 0, ["source"] = 0 } };
        json["materials"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["name"] = "sprites",
                ["pbrMetallicRoughness"] = new Dictionary<string, object?>
                {
                    ["baseColorTexture"] = new Dictionary<string, object?> { ["index"] = 0 },
                    ["metallicFactor"] = 0, ["roughnessFactor"] = 1,
                },
                ["alphaMode"] = "MASK", ["alphaCutoff"] = 0.5, ["doubleSided"] = true,
                ["extensions"] = new Dictionary<string, object?> { ["KHR_materials_unlit"] = new Dictionary<string, object?>() },
            },
        };
        json["extensionsUsed"] = new[] { "KHR_materials_unlit" };
        json["meshes"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["name"] = name,
                ["primitives"] = new[] { new Dictionary<string, object?> { ["attributes"] = attributes, ["indices"] = indexAccessor, ["material"] = 0, ["mode"] = 4 } },
            },
        };

        // --- nodes: the mesh, then one flat joint per skin record ---
        var nodes = new List<object>();
        var meshNode = new Dictionary<string, object?> { ["name"] = name, ["mesh"] = 0 };
        nodes.Add(meshNode);
        var sceneNodes = new List<int> { 0 };
        if (skinned)
        {
            var jointCount = skin!.Bones.Count;
            var jointNodes = new List<int>();
            for (var k = 0; k < jointCount; k++)
            {
                var boneName = k + 1 < skeleton!.Bones.Count ? skeleton.Bones[k + 1].Name : null;
                nodes.Add(new Dictionary<string, object?> { ["name"] = boneName ?? $"bone{k + 1}" });
                jointNodes.Add(nodes.Count - 1);
                sceneNodes.Add(nodes.Count - 1);
            }
            var inverseBind = new List<float>();
            for (var k = 0; k < jointCount; k++)
                inverseBind.AddRange([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
            var ibmAccessor = AddAccessor(accessors, binary.AddFloats(inverseBind, null), FloatType, jointCount, "MAT4");
            json["skins"] = new[] { new Dictionary<string, object?> { ["name"] = name, ["inverseBindMatrices"] = ibmAccessor, ["joints"] = jointNodes } };
            meshNode["skin"] = 0;

            var gltfAnimations = new List<object>();
            foreach (var animation in animations.Where(a => a.Frames.Count > 0))
                gltfAnimations.Add(BuildAnimation(animation, jointNodes, accessors, binary));
            if (gltfAnimations.Count > 0)
                json["animations"] = gltfAnimations;
        }
        json["nodes"] = nodes;
        json["scenes"] = new[] { new Dictionary<string, object?> { ["nodes"] = sceneNodes } };
        json["scene"] = 0;
        json["accessors"] = accessors;
        json["bufferViews"] = binary.Views;
        json["buffers"] = new[] { new Dictionary<string, object?> { ["byteLength"] = binary.Length } };

        return Pack(JsonSerializer.SerializeToUtf8Bytes(json), binary.ToArray());
    }

    // ------------------------------------------------------------------ geometry helpers

    private static int FlagsOf(ModelPrimitive p, ModelTextures? textures) =>
        textures?.UvFlags is { } table && p.EffectiveHandler < table.Count ? table[p.EffectiveHandler] : 0;

    private static int? SpriteOf(ModelPrimitive p, ModelTextures? textures) =>
        textures is not null && p.UvPage == 0 && p.UvIndex < textures.Sprites.Count && textures.Sprites[p.UvIndex] is not null ? p.UvIndex : null;

    private readonly record struct Influence(ushort[] Joints, float[] Weights);

    /// <summary>
    /// Up to four joints per vertex: the bone whose run holds it with the rest of the weight, then each blending bone in record order
    /// (<c>out = out * (1 - w) + new * w</c>, as the game applies them one after the other). The game walks the records in order, so a
    /// blend from a record <b>before</b> the vertex's own run is overwritten when that run is transformed later: it has no effect and is
    /// left out. A fifth influence replaces the smallest.
    /// </summary>
    private static Influence[] BuildInfluences(ModelMesh mesh, ModelSkin skin)
    {
        var owner = skin.OwnerOfVertices(mesh.Vertices.Count);
        var result = new Influence[mesh.Vertices.Count];
        for (var v = 0; v < result.Length; v++)
        {
            result[v] = new Influence(new ushort[4], new float[4]);
            result[v].Joints[0] = (ushort)Math.Max(owner[v], 0);
            result[v].Weights[0] = 1;
        }
        for (var b = 0; b < skin.Bones.Count; b++)
        foreach (var blend in skin.Bones[b].Blended)
        {
            if (blend.Vertex >= result.Length || owner[blend.Vertex] < 0 || b < owner[blend.Vertex])
                continue;
            var influence = result[blend.Vertex];
            var share = (float)blend.Share;
            for (var k = 0; k < 4; k++)
                influence.Weights[k] *= 1 - share;
            var slot = Array.FindIndex(influence.Weights, w => w == 0);
            if (slot < 0)
                slot = Array.IndexOf(influence.Weights, influence.Weights.Min());
            influence.Joints[slot] = (ushort)b;
            influence.Weights[slot] = share;
        }
        foreach (var influence in result) // renormalise (a dropped influence leaves a gap)
        {
            var sum = influence.Weights.Sum();
            if (sum > 0)
                for (var k = 0; k < 4; k++)
                    influence.Weights[k] /= sum;
        }
        return result;
    }

    // ------------------------------------------------------------------ atlas

    private sealed class Atlas
    {
        public int Width, Height;
        public uint[] Pixels = [];
        public Dictionary<int, (int X, int Y)> Place = [];
        public IReadOnlyList<SpriteTexture?> Sprites = [];

        /// <summary>Atlas uv of a corner of a sprite (or of the grey pixel for a primitive without sprite), inset a little against bleeding.</summary>
        public (float U, float V) Uv(int? sprite, int corner)
        {
            if (sprite is not { } index || !Place.TryGetValue(index, out var at))
                return (0.5f / Width, 0.5f / Height); // the grey pixel at (0, 0)
            var s = Sprites[index]!;
            var right = corner is UvCorner.TopRight or UvCorner.BottomRight;
            var bottom = corner is UvCorner.BottomLeft or UvCorner.BottomRight;
            var u = at.X + (right ? s.Width - TextureInset : TextureInset);
            var v = at.Y + (bottom ? s.Height - TextureInset : TextureInset);
            return (u / Width, v / Height);
        }
    }

    /// <summary>Packs the sprites the drawn primitives use into rows of one image; a 2 x 2 grey block at the origin serves untextured polygons.</summary>
    private static Atlas BuildAtlas(ModelMesh mesh, ModelTextures? textures)
    {
        var used = textures is null
            ? []
            : mesh.Primitives.Where(p => p.Shape != PrimitiveShape.None).Select(p => SpriteOf(p, textures)).OfType<int>().Distinct().OrderBy(i => i).ToList();
        var sprites = textures?.Sprites ?? [];
        var widest = used.Count == 0 ? 2 : used.Max(i => sprites[i]!.Width);
        var width = Math.Max(256, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)widest));

        var atlas = new Atlas { Width = width, Sprites = sprites };
        int x = 2, y = 0, rowHeight = 2;
        foreach (var index in used.OrderByDescending(i => sprites[i]!.Height))
        {
            var s = sprites[index]!;
            if (x + s.Width > width)
            {
                x = 0;
                y += rowHeight;
                rowHeight = 0;
            }
            atlas.Place[index] = (x, y);
            x += s.Width;
            rowHeight = Math.Max(rowHeight, s.Height);
        }
        atlas.Height = Math.Max(2, y + rowHeight);
        atlas.Pixels = new uint[atlas.Width * atlas.Height];
        foreach (var (px, py) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
            atlas.Pixels[py * atlas.Width + px] = 0xFF808080;
        foreach (var (index, at) in atlas.Place)
        {
            var s = sprites[index]!;
            for (var row = 0; row < s.Height; row++)
                Array.Copy(s.Argb, row * s.Width, atlas.Pixels, (at.Y + row) * atlas.Width + at.X, s.Width);
        }
        return atlas;
    }

    // ------------------------------------------------------------------ animation

    private static object BuildAnimation(ExportAnimation animation, List<int> jointNodes, List<object> accessors, BufferBuilder binary)
    {
        var frameCount = animation.Frames.Count;
        var times = Enumerable.Range(0, frameCount).Select(f => (float)(f / animation.FramesPerSecond)).ToList();
        var timeAccessor = AddAccessor(accessors, binary.AddFloats(times, null), FloatType, frameCount, "SCALAR", [times[0]], [times[^1]]);

        var samplers = new List<object>();
        var channels = new List<object>();
        for (var k = 0; k < jointNodes.Count; k++)
        {
            var translation = new List<float>();
            var rotation = new List<float>();
            var scale = new List<float>();
            float[]? previous = null;
            foreach (var frame in animation.Frames)
            {
                var (t, q, s) = Decompose(frame[k + 1]);
                if (previous is not null && previous[0] * q[0] + previous[1] * q[1] + previous[2] * q[2] + previous[3] * q[3] < 0)
                    q = [-q[0], -q[1], -q[2], -q[3]]; // keep the shortest way between frames
                previous = q;
                translation.AddRange(t);
                rotation.AddRange(q);
                scale.AddRange(s);
            }
            foreach (var (path, data, type) in new[] { ("translation", translation, "VEC3"), ("rotation", rotation, "VEC4"), ("scale", scale, "VEC3") })
            {
                var output = AddAccessor(accessors, binary.AddFloats(data, null), FloatType, frameCount, type);
                samplers.Add(new Dictionary<string, object?> { ["input"] = timeAccessor, ["output"] = output, ["interpolation"] = "LINEAR" });
                channels.Add(new Dictionary<string, object?>
                {
                    ["sampler"] = samplers.Count - 1,
                    ["target"] = new Dictionary<string, object?> { ["node"] = jointNodes[k], ["path"] = path },
                });
            }
        }
        return new Dictionary<string, object?> { ["name"] = animation.Name, ["samplers"] = samplers, ["channels"] = channels };
    }

    /// <summary>
    /// Translation, rotation (x, y, z, w) and scale of a skin matrix in glTF space: <c>t / 16</c> and the polar decomposition
    /// <c>R / 4096 = Q * P</c> (<c>Q</c> the nearest rotation, <c>P</c> symmetric) with the scale taken from the diagonal of <c>P</c>,
    /// everything conjugated by the axis flip <c>diag(1, -1, 1)</c>.
    /// <para>
    /// A node transform cannot hold a shear, and the game's matrices have a little: the columns of <c>R</c> are not exactly orthogonal after
    /// the chains of <c>local * commands * after</c> (median error of this approximation on the disc's poses 0.3 %, 90th percentile 2 %,
    /// 99th percentile 14 % of a unit vector, worst at hands and fingers).
    /// </para>
    /// </summary>
    public static (float[] T, float[] Q, float[] S) Decompose(FixedMatrix m)
    {
        var a = new double[3, 3];
        for (var i = 0; i < 3; i++)
        for (var j = 0; j < 3; j++)
            a[i, j] = m[i, j] / 4096.0;

        // Newton iteration for the polar factor: Q <- (Q + Q^-T) / 2.
        var q = (double[,])a.Clone();
        for (var iteration = 0; iteration < 40; iteration++)
        {
            var inverseTranspose = Transpose(Inverse(q));
            if (inverseTranspose is null)
                break;
            var change = 0.0;
            for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
            {
                var next = 0.5 * (q[i, j] + inverseTranspose[i, j]);
                change = Math.Max(change, Math.Abs(next - q[i, j]));
                q[i, j] = next;
            }
            if (change < 1e-12)
                break;
        }
        if (Inverse(q) is null)
            q = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } }; // singular: no rotation to recover

        // P = Q^T A; the scale along each axis is its diagonal.
        var scale = new double[3];
        for (var j = 0; j < 3; j++)
            scale[j] = q[0, j] * a[0, j] + q[1, j] * a[1, j] + q[2, j] * a[2, j];

        // Axis flip: R' = F R F with F = diag(1, -1, 1).
        var r = new double[3, 3];
        for (var i = 0; i < 3; i++)
        for (var j = 0; j < 3; j++)
            r[i, j] = (i == 1 ? -1 : 1) * (j == 1 ? -1 : 1) * q[i, j];

        double x, y, z, w;
        var trace = r[0, 0] + r[1, 1] + r[2, 2];
        if (trace > 0)
        {
            var t = Math.Sqrt(trace + 1) * 2;
            w = t / 4; x = (r[2, 1] - r[1, 2]) / t; y = (r[0, 2] - r[2, 0]) / t; z = (r[1, 0] - r[0, 1]) / t;
        }
        else if (r[0, 0] > r[1, 1] && r[0, 0] > r[2, 2])
        {
            var t = Math.Sqrt(1 + r[0, 0] - r[1, 1] - r[2, 2]) * 2;
            w = (r[2, 1] - r[1, 2]) / t; x = t / 4; y = (r[0, 1] + r[1, 0]) / t; z = (r[0, 2] + r[2, 0]) / t;
        }
        else if (r[1, 1] > r[2, 2])
        {
            var t = Math.Sqrt(1 + r[1, 1] - r[0, 0] - r[2, 2]) * 2;
            w = (r[0, 2] - r[2, 0]) / t; x = (r[0, 1] + r[1, 0]) / t; y = t / 4; z = (r[1, 2] + r[2, 1]) / t;
        }
        else
        {
            var t = Math.Sqrt(1 + r[2, 2] - r[0, 0] - r[1, 1]) * 2;
            w = (r[1, 0] - r[0, 1]) / t; x = (r[0, 2] + r[2, 0]) / t; y = (r[1, 2] + r[2, 1]) / t; z = t / 4;
        }
        var length = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (length < 1e-12)
            (x, y, z, w, length) = (0, 0, 0, 1, 1);
        return (
            [m.Translation(0) / 16f, -m.Translation(1) / 16f, m.Translation(2) / 16f],
            [(float)(x / length), (float)(y / length), (float)(z / length), (float)(w / length)],
            [(float)scale[0], (float)scale[1], (float)scale[2]]);
    }

    private static double[,]? Transpose(double[,]? a)
    {
        if (a is null)
            return null;
        var r = new double[3, 3];
        for (var i = 0; i < 3; i++)
        for (var j = 0; j < 3; j++)
            r[i, j] = a[j, i];
        return r;
    }

    private static double[,]? Inverse(double[,] a)
    {
        var det = a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) - a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0]) + a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);
        if (Math.Abs(det) < 1e-12)
            return null;
        var r = new double[3, 3];
        r[0, 0] = (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) / det;
        r[0, 1] = (a[0, 2] * a[2, 1] - a[0, 1] * a[2, 2]) / det;
        r[0, 2] = (a[0, 1] * a[1, 2] - a[0, 2] * a[1, 1]) / det;
        r[1, 0] = (a[1, 2] * a[2, 0] - a[1, 0] * a[2, 2]) / det;
        r[1, 1] = (a[0, 0] * a[2, 2] - a[0, 2] * a[2, 0]) / det;
        r[1, 2] = (a[0, 2] * a[1, 0] - a[0, 0] * a[1, 2]) / det;
        r[2, 0] = (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]) / det;
        r[2, 1] = (a[0, 1] * a[2, 0] - a[0, 0] * a[2, 1]) / det;
        r[2, 2] = (a[0, 0] * a[1, 1] - a[0, 1] * a[1, 0]) / det;
        return r;
    }

    // ------------------------------------------------------------------ buffer and container

    private static int AddAccessor(List<object> accessors, int view, int componentType, int count, string type, float[]? min = null, float[]? max = null)
    {
        var accessor = new Dictionary<string, object?> { ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type };
        if (min is not null)
            accessor["min"] = min;
        if (max is not null)
            accessor["max"] = max;
        accessors.Add(accessor);
        return accessors.Count - 1;
    }

    private sealed class BufferBuilder
    {
        private readonly MemoryStream _data = new();

        public List<object> Views { get; } = [];
        public int Length => (int)_data.Length;

        public byte[] ToArray() => _data.ToArray();

        public int AddFloats(List<float> values, int? target)
        {
            var bytes = new byte[values.Count * 4];
            for (var i = 0; i < values.Count; i++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            return AddBytes(bytes, target);
        }

        public int AddUShorts(List<ushort> values, int? target)
        {
            var bytes = new byte[values.Count * 2];
            for (var i = 0; i < values.Count; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
            return AddBytes(bytes, target);
        }

        public int AddUInts(List<uint> values, int? target)
        {
            var bytes = new byte[values.Count * 4];
            for (var i = 0; i < values.Count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
            return AddBytes(bytes, target);
        }

        /// <summary>Appends 4-byte aligned data and returns the number of its buffer view.</summary>
        public int AddBytes(byte[] bytes, int? target)
        {
            while (_data.Length % 4 != 0)
                _data.WriteByte(0);
            var view = new Dictionary<string, object?> { ["buffer"] = 0, ["byteOffset"] = (int)_data.Length, ["byteLength"] = bytes.Length };
            if (target is { } t)
                view["target"] = t;
            _data.Write(bytes);
            Views.Add(view);
            return Views.Count - 1;
        }
    }

    /// <summary>GLB container: 12 byte header, JSON chunk padded with spaces, BIN chunk padded with zeros.</summary>
    private static byte[] Pack(byte[] json, byte[] bin)
    {
        var jsonLength = (json.Length + 3) & ~3;
        var binLength = (bin.Length + 3) & ~3;
        var total = 12 + 8 + jsonLength + 8 + binLength;
        var glb = new byte[total];
        BinaryPrimitives.WriteUInt32LittleEndian(glb, 0x46546C67); // "glTF"
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8), (uint)total);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(12), (uint)jsonLength);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(16), 0x4E4F534A); // "JSON"
        json.CopyTo(glb, 20);
        Array.Fill(glb, (byte)' ', 20 + json.Length, jsonLength - json.Length);
        var binAt = 20 + jsonLength;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binAt), (uint)binLength);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binAt + 4), 0x004E4942); // "BIN\0"
        bin.CopyTo(glb, binAt + 8);
        return glb;
    }
}
