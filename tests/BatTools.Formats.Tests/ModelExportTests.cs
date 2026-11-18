using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Models;
using BatTools.Rendering;
using BatTools.Rendering.Gltf;
using Xunit;

namespace BatTools.Formats.Tests;

/// <summary>Checks a GLB file against the rules of the glTF 2.0 specification that a viewer would trip over.</summary>
internal static class GlbChecker
{
    public sealed record Result(JsonElement Json, byte[] Bin, int VertexCount, int JointCount, int AnimationCount);

    public static Result Check(byte[] glb)
    {
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(glb));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(4)));
        Assert.Equal((uint)glb.Length, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(8)));
        var jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12));
        Assert.Equal(0x4E4F534Au, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(16)));
        Assert.Equal(0, jsonLength % 4);
        var json = JsonDocument.Parse(glb.AsMemory(20, jsonLength)).RootElement;
        var binAt = 20 + jsonLength;
        var binLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(binAt));
        Assert.Equal(0x004E4942u, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(binAt + 4)));
        Assert.Equal(glb.Length, binAt + 8 + binLength);
        var bin = glb.AsSpan(binAt + 8, binLength).ToArray();

        Assert.Equal(binLength, json.GetProperty("buffers")[0].GetProperty("byteLength").GetInt32() + (4 - json.GetProperty("buffers")[0].GetProperty("byteLength").GetInt32() % 4) % 4);

        var views = json.GetProperty("bufferViews").EnumerateArray().ToList();
        foreach (var view in views)
        {
            var offset = view.GetProperty("byteOffset").GetInt32();
            Assert.Equal(0, offset % 4);
            Assert.True(offset + view.GetProperty("byteLength").GetInt32() <= binLength);
        }

        var accessors = json.GetProperty("accessors").EnumerateArray().ToList();
        foreach (var accessor in accessors)
        {
            var view = views[accessor.GetProperty("bufferView").GetInt32()];
            var components = accessor.GetProperty("type").GetString() switch
            {
                "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, var other => throw new InvalidDataException(other),
            };
            var size = accessor.GetProperty("componentType").GetInt32() switch { 5126 => 4, 5125 => 4, 5123 => 2, 5121 => 1, var c => throw new InvalidDataException($"{c}") };
            Assert.True(accessor.GetProperty("count").GetInt32() * components * size <= view.GetProperty("byteLength").GetInt32());
            Assert.True(accessor.GetProperty("count").GetInt32() > 0);
        }

        // The mesh: positions inside min / max, indices below the vertex count, whole triangles.
        var primitive = json.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var attributes = primitive.GetProperty("attributes");
        var position = accessors[attributes.GetProperty("POSITION").GetInt32()];
        var vertexCount = position.GetProperty("count").GetInt32();
        var floats = ReadFloats(json, bin, views, position, 3);
        var min = position.GetProperty("min").EnumerateArray().Select(e => e.GetSingle()).ToArray();
        var max = position.GetProperty("max").EnumerateArray().Select(e => e.GetSingle()).ToArray();
        for (var i = 0; i < floats.Length; i++)
        {
            Assert.True(floats[i] >= min[i % 3] && floats[i] <= max[i % 3]);
        }
        Assert.Contains(Enumerable.Range(0, 3), a => Enumerable.Range(0, vertexCount).Any(v => floats[v * 3 + a] == min[a]));
        Assert.Equal(vertexCount, accessors[attributes.GetProperty("TEXCOORD_0").GetInt32()].GetProperty("count").GetInt32());
        var uv = ReadFloats(json, bin, views, accessors[attributes.GetProperty("TEXCOORD_0").GetInt32()], 2);
        Assert.All(uv, u => Assert.InRange(u, 0f, 1f));

        var indexAccessor = accessors[primitive.GetProperty("indices").GetInt32()];
        var indexCount = indexAccessor.GetProperty("count").GetInt32();
        Assert.Equal(0, indexCount % 3);
        var indexView = views[indexAccessor.GetProperty("bufferView").GetInt32()];
        for (var i = 0; i < indexCount; i++)
            Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(indexView.GetProperty("byteOffset").GetInt32() + i * 4)) < vertexCount);

        // Image: a valid PNG that matches its header.
        var image = json.GetProperty("images")[0];
        var imageView = views[image.GetProperty("bufferView").GetInt32()];
        var png = bin.AsSpan(imageView.GetProperty("byteOffset").GetInt32(), imageView.GetProperty("byteLength").GetInt32());
        DecodePng(png);

        var jointCount = 0;
        if (json.TryGetProperty("skins", out var skins))
        {
            var skin = skins[0];
            jointCount = skin.GetProperty("joints").GetArrayLength();
            Assert.Equal(jointCount, accessors[skin.GetProperty("inverseBindMatrices").GetInt32()].GetProperty("count").GetInt32());
            var nodeCount = json.GetProperty("nodes").GetArrayLength();
            Assert.All(skin.GetProperty("joints").EnumerateArray(), j => Assert.InRange(j.GetInt32(), 0, nodeCount - 1));

            var jointsAccessor = accessors[attributes.GetProperty("JOINTS_0").GetInt32()];
            var jointsView = views[jointsAccessor.GetProperty("bufferView").GetInt32()];
            Assert.Equal(vertexCount, jointsAccessor.GetProperty("count").GetInt32());
            for (var i = 0; i < vertexCount * 4; i++)
                Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(jointsView.GetProperty("byteOffset").GetInt32() + i * 2)) < jointCount);
            var weights = ReadFloats(json, bin, views, accessors[attributes.GetProperty("WEIGHTS_0").GetInt32()], 4);
            for (var v = 0; v < vertexCount; v++)
                Assert.Equal(1f, weights[v * 4] + weights[v * 4 + 1] + weights[v * 4 + 2] + weights[v * 4 + 3], 3);
        }

        var animationCount = 0;
        if (json.TryGetProperty("animations", out var animations))
        {
            foreach (var animation in animations.EnumerateArray())
            {
                animationCount++;
                var samplers = animation.GetProperty("samplers").EnumerateArray().ToList();
                var channelCount = animation.GetProperty("channels").GetArrayLength();
                Assert.Equal(jointCount * 3, channelCount);
                foreach (var channel in animation.GetProperty("channels").EnumerateArray())
                {
                    var sampler = samplers[channel.GetProperty("sampler").GetInt32()];
                    var input = accessors[sampler.GetProperty("input").GetInt32()];
                    var output = accessors[sampler.GetProperty("output").GetInt32()];
                    Assert.Equal(input.GetProperty("count").GetInt32(), output.GetProperty("count").GetInt32());
                    var path = channel.GetProperty("target").GetProperty("path").GetString();
                    Assert.Equal(path == "rotation" ? "VEC4" : "VEC3", output.GetProperty("type").GetString());
                    if (path == "rotation")
                    {
                        var q = ReadFloats(json, bin, views, output, 4);
                        for (var i = 0; i < q.Length; i += 4)
                            Assert.Equal(1f, MathF.Sqrt(q[i] * q[i] + q[i + 1] * q[i + 1] + q[i + 2] * q[i + 2] + q[i + 3] * q[i + 3]), 3);
                    }
                }
                var times = ReadFloats(json, bin, views, accessors[samplers[0].GetProperty("input").GetInt32()], 1);
                for (var i = 1; i < times.Length; i++)
                    Assert.True(times[i] > times[i - 1]);
            }
        }
        return new Result(json, bin, vertexCount, jointCount, animationCount);
    }

    public static float[] ReadFloats(JsonElement json, byte[] bin, List<JsonElement> views, JsonElement accessor, int components)
    {
        var view = views[accessor.GetProperty("bufferView").GetInt32()];
        var offset = view.GetProperty("byteOffset").GetInt32();
        var result = new float[accessor.GetProperty("count").GetInt32() * components];
        for (var i = 0; i < result.Length; i++)
            result[i] = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(offset + i * 4));
        return result;
    }

    /// <summary>Decodes the PNGs of <see cref="PngEncoder"/> (RGBA, filter 0) and returns <c>0xAARRGGBB</c> pixels.</summary>
    public static (int Width, int Height, uint[] Pixels) DecodePng(ReadOnlySpan<byte> png)
    {
        Assert.True(png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
        var position = 8;
        int width = 0, height = 0;
        var idat = new MemoryStream();
        while (position < png.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png[position..]);
            var type = System.Text.Encoding.ASCII.GetString(png.Slice(position + 4, 4));
            var data = png.Slice(position + 8, length);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(png[(position + 8 + length)..]);
            Assert.Equal(Crc32(png.Slice(position + 4, 4 + length)), crc);
            if (type == "IHDR")
            {
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(data);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                Assert.Equal((8, 6), (data[8], data[9]));
            }
            else if (type == "IDAT")
            {
                idat.Write(data);
            }
            position += 12 + length;
        }
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var bytes = raw.ToArray();
        Assert.Equal(height * (1 + width * 4), bytes.Length);
        var pixels = new uint[width * height];
        for (var y = 0; y < height; y++)
        {
            Assert.Equal(0, bytes[y * (1 + width * 4)]);
            for (var x = 0; x < width; x++)
            {
                var at = y * (1 + width * 4) + 1 + x * 4;
                pixels[y * width + x] = (uint)(bytes[at + 3] << 24 | bytes[at] << 16 | bytes[at + 1] << 8 | bytes[at + 2]);
            }
        }
        return (width, height, pixels);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}

public class ModelExportTests
{
    [Fact]
    public void PngEncoderRoundTrips()
    {
        uint[] pixels = [0xFFFF0000, 0x8000FF00, 0x000000FF, 0xFFFFFFFF, 0xFF123456, 0x00000000];
        var (width, height, decoded) = GlbChecker.DecodePng(PngEncoder.Encode(3, 2, pixels));

        Assert.Equal((3, 2), (width, height));
        Assert.Equal(pixels, decoded);
        Assert.Throws<ArgumentException>(() => PngEncoder.Encode(2, 2, pixels));
    }

    [Fact]
    public void ExportsAStaticMeshWithItsSprite()
    {
        var chunk = ModelFormTests.MeshChunk();
        chunk[0x20 + 9] = 0; // uv page 0 for the triangle too
        var mesh = ModelMesh.Read("M001", chunk);
        var red = new SpriteTexture(2, 2, [0xFFFF0000, 0xFF00FF00, 0xFF0000FF, 0x00000000]);
        var sprites = Enumerable.Range(0, 8).Select(i => i is 5 or 7 ? red : null).ToArray();

        var glb = GlbExporter.Export(mesh, new ModelTextures(sprites), null, null, [], "M001");
        var result = GlbChecker.Check(glb);

        Assert.Equal(7, result.VertexCount);                         // a quad (4) and a triangle (3) with their own corners
        Assert.Equal(0, result.JointCount);
        Assert.False(result.Json.TryGetProperty("skins", out _));
        Assert.Equal(9, result.Json.GetProperty("accessors")[result.Json.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("indices").GetInt32()].GetProperty("count").GetInt32());
        Assert.Equal("MASK", result.Json.GetProperty("materials")[0].GetProperty("alphaMode").GetString());

        // Sprite records 5 and 7 are two records (here with equal pixels): the atlas holds both, next to the grey pixel.
        var views = result.Json.GetProperty("bufferViews").EnumerateArray().ToList();
        var image = views[result.Json.GetProperty("images")[0].GetProperty("bufferView").GetInt32()];
        var (w, h, pixels) = GlbChecker.DecodePng(result.Bin.AsSpan(image.GetProperty("byteOffset").GetInt32(), image.GetProperty("byteLength").GetInt32()));
        Assert.Equal(2, pixels.Count(p => p == 0xFFFF0000));
        Assert.Equal(2, pixels.Count(p => p == 0xFF00FF00));
        Assert.Equal(0xFF808080u, pixels[0]);
        Assert.True(w >= 256 && h >= 2);
    }

    [Fact]
    public void UpAxisIsFlippedAndWindingIsKept()
    {
        var mesh = ModelMesh.Read("M001", ModelFormTests.MeshChunk()); // vertex 3 is (-10, 20, 5) in the file
        var result = GlbChecker.Check(GlbExporter.Export(mesh, null, null, null, [], "M001"));
        var views = result.Json.GetProperty("bufferViews").EnumerateArray().ToList();
        var accessors = result.Json.GetProperty("accessors").EnumerateArray().ToList();
        var position = accessors[result.Json.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes").GetProperty("POSITION").GetInt32()];
        var p = GlbChecker.ReadFloats(result.Json, result.Bin, views, position, 3);

        // Primitive 0 is the quad v0..v3: its fourth corner is vertex 3.
        Assert.Equal((-10f, -20f, 5f), (p[9], p[10], p[11]));
    }

    [Fact]
    public void ExportsSkinJointsWeightsAndAnimations()
    {
        var form = ModelForm.Read(ModelFormTests.Form(
            ("O006", ModelFormTests.MeshChunk()), ("S006", ModelSkeletonTests.SkeletonChunk()),
            ("W006", ModelSkeletonTests.SkinChunk()), ("N000", ModelSkeletonTests.AnimationChunk())));
        var mesh = form.Meshes[0];
        var skeleton = form.Skeletons[0];
        var animation = form.Animations[0];
        var frames = Enumerable.Range(0, animation.Frames)
            .Select(f => (IReadOnlyList<FixedMatrix>)SkeletonPose.AtFrame(skeleton, animation, f, SineTable.Computed, rootMotion: false).Skin).ToList();

        // The synthetic skin covers three vertices; the mesh has four: use a skin that matches the mesh.
        var skinBytes = ModelSkeletonTests.SkinChunk();
        BinaryPrimitives.WriteUInt16LittleEndian(skinBytes.AsSpan(8 + 8 + 8), 1);   // record 1: one vertex ...
        var skin = ModelSkin.Read("W006", skinBytes);
        var padded = new List<ModelVertex>(mesh.Vertices);
        Assert.Equal(4, padded.Count);

        var owner = skin.OwnerOfVertices(mesh.Vertices.Count);
        Assert.Equal(3, owner.Count(o => o >= 0));                                  // vertex 3 has no run: it stays on joint 0

        var glb = GlbExporter.Export(mesh, null, skeleton, skin, [new ExportAnimation("N000", 30, frames)], "O006");
        var result = GlbChecker.Check(glb);

        Assert.Equal(2, result.JointCount);
        Assert.Equal(1, result.AnimationCount);
        Assert.Equal("hip", result.Json.GetProperty("nodes")[1].GetProperty("name").GetString());
        Assert.Equal(0, result.Json.GetProperty("nodes")[0].GetProperty("skin").GetInt32());   // the mesh node uses skin 0
    }

    [Fact]
    public void DecomposedTransformsMoveAPointAsTheGameMatrixDoes()
    {
        var sine = SineTable.Computed;
        var matrix = FixedMatrix.Multiply(
            FixedMatrix.Multiply(FixedMatrix.Identity.WithTranslation(3200, -1600, 800), FixedMatrix.RotateX(300, sine)),
            FixedMatrix.RotateZ(-700, sine));

        var (t, q, s) = GlbExporter.Decompose(matrix);
        var (x, y, z) = matrix.TransformPoint(100, 200, -50);
        // The glTF vertex is (x, -y, z) and the result is read back through the same flip.
        var expected = new[] { x, -y, z };

        var p = new[] { 100f, -200f, -50f };
        var scaled = new[] { p[0] * s[0], p[1] * s[1], p[2] * s[2] };
        var rotated = Rotate(q, scaled);
        for (var i = 0; i < 3; i++)
            Assert.Equal(expected[i], rotated[i] + t[i], 1.0);

        Assert.All(s, v => Assert.Equal(1f, v, 2));                                 // a pure rotation has no scale
        Assert.Equal(1f, MathF.Sqrt(q.Sum(c => c * c)), 4);
    }

    private static float[] Rotate(float[] q, float[] v)
    {
        // v' = v + 2 w (u x v) + 2 u x (u x v) with u = (x, y, z)
        float ux = q[0], uy = q[1], uz = q[2], w = q[3];
        var cx = uy * v[2] - uz * v[1];
        var cy = uz * v[0] - ux * v[2];
        var cz = ux * v[1] - uy * v[0];
        var dx = uy * cz - uz * cy;
        var dy = uz * cx - ux * cz;
        var dz = ux * cy - uy * cx;
        return [v[0] + 2 * (w * cx + dx), v[1] + 2 * (w * cy + dy), v[2] + 2 * (w * cz + dz)];
    }

    [Fact]
    public void RefusesAMeshWithNothingToDraw()
    {
        var chunk = ModelFormTests.MeshChunk();
        chunk[0x14 + 11] = 0x1A;
        chunk[0x20 + 11] = 0x1A;
        var mesh = ModelMesh.Read("M001", chunk);

        Assert.Throws<InvalidOperationException>(() => GlbExporter.Export(mesh, null, null, null, [], "M001"));
    }
}

/// <summary>Opt-in: every model of the disc named by <c>BAT_DISC_DIR</c> exports to a structurally valid GLB.</summary>
public class ModelExportDiscTests
{
    /// <summary>
    /// Skins the exported vertices the way a glTF viewer does (sum of weight * (T * R * S) * v over the joint nodes, with the animation
    /// values of one frame) and compares them with the game's skinning of the same frame, mapped to glTF space.
    /// </summary>
    [Fact]
    public void ExportedSkinReproducesTheGamesSkinningOfAFrame()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;
        var exe = Directory.EnumerateFiles(root, "SLUS_*", SearchOption.TopDirectoryOnly).FirstOrDefault();
        var sine = exe is null ? SineTable.Computed : ExeInfo.Parse(File.ReadAllBytes(exe)).SineTable ?? SineTable.Computed;

        var checkedModels = 0;
        var errors = new List<double>();   // per corner: the difference as a share of the extent of the posed model
        double worstError = 0;
        var worstWhere = "";
        foreach (var path in Directory.EnumerateFiles(root, "*.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            foreach (var entry in McdArchive.ReadDirectory(mcd))
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (!ModelForm.IsModelForm(bytes))
                    continue;
                var form = ModelForm.Read(bytes);
                foreach (var mesh in form.Meshes.Where(m => form.SkeletonOf(m) is not null).Take(1))
                {
                    var skeleton = form.SkeletonOf(mesh)!;
                    var skin = form.SkinOf(mesh)!;
                    var animation = form.Animations.First(a => a.Tracks.Count == skeleton.TrackCount && a.Frames > 3);
                    var frame = animation.Frames / 2;
                    var poses = Enumerable.Range(0, animation.Frames).Select(f => SkeletonPose.AtFrame(skeleton, animation, f, sine, rootMotion: false)).ToList();
                    var glb = GlbExporter.Export(mesh, null, skeleton, skin,
                        [new ExportAnimation(animation.Id, animation.Speed / 256.0, poses.Select(p => (IReadOnlyList<FixedMatrix>)p.Skin).ToList())], mesh.Id);
                    var result = GlbChecker.Check(glb);

                    var json = result.Json;
                    var views = json.GetProperty("bufferViews").EnumerateArray().ToList();
                    var accessors = json.GetProperty("accessors").EnumerateArray().ToList();
                    var attributes = json.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
                    var position = GlbChecker.ReadFloats(json, result.Bin, views, accessors[attributes.GetProperty("POSITION").GetInt32()], 3);
                    var weights = GlbChecker.ReadFloats(json, result.Bin, views, accessors[attributes.GetProperty("WEIGHTS_0").GetInt32()], 4);
                    var jointAccessor = accessors[attributes.GetProperty("JOINTS_0").GetInt32()];
                    var jointOffset = views[jointAccessor.GetProperty("bufferView").GetInt32()].GetProperty("byteOffset").GetInt32();

                    // Joint transforms of the frame, from the animation channels.
                    var jointCount = result.JointCount;
                    var translation = new float[jointCount][];
                    var rotation = new float[jointCount][];
                    var scale = new float[jointCount][];
                    foreach (var channel in json.GetProperty("animations")[0].GetProperty("channels").EnumerateArray())
                    {
                        var jointNode = channel.GetProperty("target").GetProperty("node").GetInt32();
                        var joint = json.GetProperty("skins")[0].GetProperty("joints").EnumerateArray().Select(j => j.GetInt32()).ToList().IndexOf(jointNode);
                        var output = accessors[json.GetProperty("animations")[0].GetProperty("samplers")[channel.GetProperty("sampler").GetInt32()].GetProperty("output").GetInt32()];
                        var components = output.GetProperty("type").GetString() == "VEC4" ? 4 : 3;
                        var values = GlbChecker.ReadFloats(json, result.Bin, views, output, components).Skip(frame * components).Take(components).ToArray();
                        switch (channel.GetProperty("target").GetProperty("path").GetString())
                        {
                            case "translation": translation[joint] = values; break;
                            case "rotation": rotation[joint] = values; break;
                            default: scale[joint] = values; break;
                        }
                    }

                    // The same corners in the same order as the exporter writes them, from the game's skinning.
                    var expected = new List<float>();
                    var posed = poses[frame].Apply(mesh.Vertices, skin);
                    foreach (var p in mesh.Primitives)
                    {
                        if (p.Shape == PrimitiveShape.None)
                            continue;
                        var count = p.Shape == PrimitiveShape.Quad ? 4 : 3;
                        int[] source = [p.V0, p.V1, p.V2, p.Vertex3];
                        if (source.Take(count).Any(v => v >= mesh.Vertices.Count))
                            continue;
                        foreach (var v in source.Take(count))
                            expected.AddRange([posed[v].X, -posed[v].Y, posed[v].Z]);
                    }
                    Assert.Equal(expected.Count, position.Length);

                    var extent = Math.Max(1.0, expected.Max(Math.Abs));
                    for (var corner = 0; corner < position.Length / 3; corner++)
                    {
                        float x = 0, y = 0, z = 0;
                        for (var k = 0; k < 4; k++)
                        {
                            var w = weights[corner * 4 + k];
                            if (w == 0)
                                continue;
                            var j = BinaryPrimitives.ReadUInt16LittleEndian(result.Bin.AsSpan(jointOffset + (corner * 4 + k) * 2));
                            var scaled = new[] { position[corner * 3] * scale[j][0], position[corner * 3 + 1] * scale[j][1], position[corner * 3 + 2] * scale[j][2] };
                            var q = rotation[j];
                            float ux = q[0], uy = q[1], uz = q[2], qw = q[3];
                            var cx = uy * scaled[2] - uz * scaled[1];
                            var cy = uz * scaled[0] - ux * scaled[2];
                            var cz = ux * scaled[1] - uy * scaled[0];
                            var dx = uy * cz - uz * cy;
                            var dy = uz * cx - ux * cz;
                            var dz = ux * cy - uy * cx;
                            x += w * (scaled[0] + 2 * (qw * cx + dx) + translation[j][0]);
                            y += w * (scaled[1] + 2 * (qw * cy + dy) + translation[j][1]);
                            z += w * (scaled[2] + 2 * (qw * cz + dz) + translation[j][2]);
                        }
                        var error = Math.Max(Math.Abs(x - expected[corner * 3]), Math.Max(Math.Abs(y - expected[corner * 3 + 1]), Math.Abs(z - expected[corner * 3 + 2])));
                        errors.Add(error / extent);
                        if (error > worstError)
                        {
                            worstError = error;
                            var js = Enumerable.Range(0, 4).Select(k => $"j{BinaryPrimitives.ReadUInt16LittleEndian(result.Bin.AsSpan(jointOffset + (corner * 4 + k) * 2))}:{weights[corner * 4 + k]:0.00}");
                            worstWhere = $"{Path.GetFileName(path)}/{entry.Name} {mesh.Id} frame {frame} corner {corner}: got ({x:0},{y:0},{z:0}) want ({expected[corner * 3]},{expected[corner * 3 + 1]},{expected[corner * 3 + 2]}) {string.Join(' ', js)}";
                        }
                    }
                    checkedModels++;
                }
            }
        }
        Assert.Equal(45, checkedModels);   // one skinned mesh per form with a skeleton
        // The matrices of the game carry a small shear that a node transform cannot hold (see GlbExporter.Decompose), so the exported skin
        // is an approximation: this pins its quality (shares of the model's extent) so a change that makes it worse is noticed.
        errors.Sort();
        double Percentile(double p) => errors[(int)((errors.Count - 1) * p)];
        Assert.True(Percentile(0.5) < 0.002 && Percentile(0.9) < 0.01 && Percentile(0.99) < 0.04,
            $"median {Percentile(0.5):0.0000}, p90 {Percentile(0.9):0.0000}, p99 {Percentile(0.99):0.0000}, worst {worstError} at {worstWhere}");
    }

    [Fact]
    public void EveryModelOfTheDiscExportsToAValidGlb()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;
        var exe = Directory.EnumerateFiles(root, "SLUS_*", SearchOption.TopDirectoryOnly).FirstOrDefault();
        var sine = exe is null ? SineTable.Computed : ExeInfo.Parse(File.ReadAllBytes(exe)).SineTable ?? SineTable.Computed;

        int meshes = 0, skinned = 0, animations = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            foreach (var entry in McdArchive.ReadDirectory(mcd))
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (!ModelForm.IsModelForm(bytes))
                    continue;
                var form = ModelForm.Read(bytes);
                foreach (var mesh in form.Meshes)
                {
                    var skeleton = form.SkeletonOf(mesh);
                    var skin = form.SkinOf(mesh);
                    var exports = new List<ExportAnimation>();
                    if (skeleton is not null && skin is not null)
                    {
                        // One animation per model keeps the test quick; the viewer exports all that fit.
                        var animation = form.Animations.First(a => a.Tracks.Count == skeleton.TrackCount);
                        var frames = Enumerable.Range(0, animation.Frames)
                            .Select(f => (IReadOnlyList<FixedMatrix>)SkeletonPose.AtFrame(skeleton, animation, f, sine, rootMotion: false).Skin).ToList();
                        exports.Add(new ExportAnimation(animation.Id, animation.Speed / 256.0, frames));
                    }
                    byte[] glb;
                    try
                    {
                        glb = GlbExporter.Export(mesh, null, skeleton, skin, exports, mesh.Id);
                    }
                    catch (InvalidOperationException)
                    {
                        continue; // a mesh whose primitives are all undrawn (handler 0x11) has nothing to export
                    }
                    var result = GlbChecker.Check(glb);
                    meshes++;
                    if (result.JointCount > 0)
                        skinned++;
                    animations += result.AnimationCount;
                }
            }
        }
        Assert.True(meshes > 1000, $"{meshes} meshes exported");
        Assert.Equal(148, skinned);
        Assert.Equal(148, animations);
    }
}
