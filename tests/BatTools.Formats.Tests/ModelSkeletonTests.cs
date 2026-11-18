using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Models;
using Xunit;

namespace BatTools.Formats.Tests;

public class ModelSkeletonTests
{
    private const int One = 4096;

    private static void PutMatrix(Span<byte> at, int tx = 0, int ty = 0, int tz = 0)
    {
        short[] r = [One, 0, 0, 0, One, 0, 0, 0, One];
        for (var i = 0; i < 9; i++)
            BinaryPrimitives.WriteInt16LittleEndian(at[(i * 2)..], r[i]);
        BinaryPrimitives.WriteInt32LittleEndian(at[0x14..], tx);
        BinaryPrimitives.WriteInt32LittleEndian(at[0x18..], ty);
        BinaryPrimitives.WriteInt32LittleEndian(at[0x1C..], tz);
    }

    /// <summary>Root without commands, bone 1 (parent root) rotates about X at height 100, bone 2 (parent bone 1) rotates about Z 50 higher.</summary>
    internal static byte[] SkeletonChunk()
    {
        var names = Encoding.ASCII.GetBytes("hip\0knee\0");
        var data = new byte[ModelSkeleton.BoneSize * 3 + names.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 2); // last bone
        // data[8] = 0 commands at the root.

        var b1 = data.AsSpan(ModelSkeleton.BoneSize);
        BinaryPrimitives.WriteInt16LittleEndian(b1, -1);   // stored parent - 1: the root
        b1[3] = 1;
        b1[4] = 3;                                          // rotation about X
        PutMatrix(b1[0x08..], ty: 100 * 16);
        PutMatrix(b1[0x28..]);

        var b2 = data.AsSpan(ModelSkeleton.BoneSize * 2);
        BinaryPrimitives.WriteInt16LittleEndian(b2, 0);    // bone 1
        b2[3] = 1;
        b2[4] = 5;                                          // rotation about Z
        PutMatrix(b2[0x08..], ty: 50 * 16);
        PutMatrix(b2[0x28..]);
        names.CopyTo(data.AsSpan(ModelSkeleton.BoneSize * 3));
        return data;
    }

    /// <summary>Two keys (= frames), two tracks: the angle of key 0 is 1024 (a quarter turn), of key 1 about 1040.</summary>
    internal static byte[] AnimationChunk(int trackCount = 2)
    {
        var data = new List<byte>();
        data.AddRange(new byte[8]);                                       // motion
        data.AddRange(BitConverter.GetBytes((ushort)2));                  // frames
        data.AddRange(BitConverter.GetBytes((ushort)2));                  // keys
        data.AddRange(BitConverter.GetBytes((ushort)7680));               // speed
        data.AddRange(BitConverter.GetBytes((ushort)trackCount));
        for (var t = 0; t < trackCount; t++)
        {
            var last = t == trackCount - 1;
            data.AddRange(BitConverter.GetBytes((short)(last ? 0 : 8)));  // stride
            data.AddRange(BitConverter.GetBytes((ushort)0x4000));         // base: 16384 -> angle 1024
            data.AddRange(BitConverter.GetBytes((ushort)256));            // scale
            data.Add(0);                                                  // sample of key 0
            data.Add(255);                                                // sample of key 1
        }
        return data.ToArray();
    }

    /// <summary>Record 0: vertices 0-1 (no blends); record 1: vertex 2 and vertex 0 blended by half.</summary>
    internal static byte[] SkinChunk()
    {
        var data = new List<byte> { (byte)'W', (byte)'E', (byte)'I', 5, 0, 0 };
        data.AddRange(BitConverter.GetBytes((ushort)2));
        data.AddRange(BitConverter.GetBytes((ushort)2)); data.AddRange(BitConverter.GetBytes((ushort)0));
        data.AddRange(BitConverter.GetBytes((ushort)0)); data.AddRange(BitConverter.GetBytes((ushort)0));
        data.AddRange(BitConverter.GetBytes((ushort)1)); data.AddRange(BitConverter.GetBytes((ushort)1));
        data.AddRange(BitConverter.GetBytes((ushort)1)); data.AddRange(BitConverter.GetBytes((ushort)2));
        data.AddRange(BitConverter.GetBytes((ushort)0)); data.AddRange(BitConverter.GetBytes((ushort)0x8000));
        return data.ToArray();
    }

    // --- skeleton ---

    [Fact]
    public void ReadsBonesAndNames()
    {
        var chunk = SkeletonChunk();
        var skeleton = ModelSkeleton.Read("S006", chunk);

        Assert.Equal(6, skeleton.Number);
        Assert.Equal(3, skeleton.Bones.Count);
        Assert.Equal(["hip", "knee"], skeleton.Names);
        Assert.Equal((-1, 0, 1), (skeleton.Bones[0].Parent, skeleton.Bones[1].Parent, skeleton.Bones[2].Parent));
        Assert.Equal("knee", skeleton.Bones[2].Name);
        Assert.Equal([3], skeleton.Bones[1].Commands);
        Assert.Equal(2, skeleton.TrackCount);
        Assert.Equal((0, 100, 0), skeleton.Bones[1].Local.Origin);
        Assert.Equal(chunk, skeleton.Write());
    }

    [Fact]
    public void TriplesConsumeThreeTracks()
    {
        var chunk = SkeletonChunk();
        chunk[8] = 2; // root: two commands
        chunk[9] = 9; // rotation triple
        chunk[10] = 8; // translation triple
        var skeleton = ModelSkeleton.Read("S006", chunk);
        Assert.Equal(6 + 2, skeleton.TrackCount);
    }

    [Fact]
    public void RejectsBrokenSkeletons()
    {
        var chunk = SkeletonChunk();
        Assert.Throws<InvalidDataException>(() => ModelSkeleton.Read("S006", new byte[10]));
        Assert.Throws<InvalidDataException>(() => ModelSkeleton.Read("S006", chunk.AsSpan(0, 0x80)));   // bones past the end
        var badParent = (byte[])chunk.Clone();
        BinaryPrimitives.WriteInt16LittleEndian(badParent.AsSpan(ModelSkeleton.BoneSize * 2), 5);       // a later bone
        Assert.Throws<InvalidDataException>(() => ModelSkeleton.Read("S006", badParent));
        var tooMany = (byte[])chunk.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(tooMany.AsSpan(4), 0x20);
        Assert.Throws<InvalidDataException>(() => ModelSkeleton.Read("S006", tooMany));
    }

    // --- skin ---

    [Fact]
    public void ReadsSkinRecordsAndOwners()
    {
        var chunk = SkinChunk();
        var skin = ModelSkin.Read("W006", chunk);

        Assert.Equal(2, skin.Bones.Count);
        Assert.Equal((2, 0, 0), (skin.Bones[0].Count, skin.Bones[0].Blended.Count, skin.Bones[0].First));
        Assert.Equal(new SkinBlend(0, 0x8000), skin.Bones[1].Blended[0]);
        Assert.Equal(0.5, skin.Bones[1].Blended[0].Share);
        Assert.Equal([0, 0, 1], skin.OwnerOfVertices(3));
        Assert.Throws<InvalidDataException>(() => skin.OwnerOfVertices(2)); // run 1 points past two vertices
        Assert.Equal(chunk, skin.Write());
    }

    [Fact]
    public void EmptySkinRecordsOwnNoVertices()
    {
        // As on the disc: a record with count 0 and first = 0xFFFF.
        var chunk = SkinChunk();
        BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(8), 0);        // record 0: no vertices
        BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(8 + 6), 0xFFFF);
        var skin = ModelSkin.Read("W006", chunk);

        Assert.Equal([-1, -1, 1], skin.OwnerOfVertices(3));
    }

    [Fact]
    public void RejectsBrokenSkins()
    {
        var chunk = SkinChunk();
        Assert.Throws<InvalidDataException>(() => ModelSkin.Read("W006", chunk.AsSpan(0, chunk.Length - 1)));
        Assert.Throws<InvalidDataException>(() => ModelSkin.Read("W006", chunk.Concat(new byte[4]).ToArray())); // chain does not end at the chunk end
        var noMagic = (byte[])chunk.Clone();
        noMagic[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => ModelSkin.Read("W006", noMagic));
        var overlap = (byte[])chunk.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(overlap.AsSpan(8 + 8 + 6), 1); // run 1 starts at vertex 1
        Assert.Throws<InvalidDataException>(() => ModelSkin.Read("W006", overlap).OwnerOfVertices(3));
    }

    // --- animation ---

    [Fact]
    public void ReadsAnimationTracksAndSamples()
    {
        var chunk = AnimationChunk();
        var animation = ModelAnimation.Read("N350", chunk);

        Assert.Equal(350, animation.Number);
        Assert.Equal((2, 2, 7680), (animation.Frames, animation.Keys, animation.Speed));
        Assert.Empty(animation.KeyList);
        Assert.Equal(2, animation.Tracks.Count);
        Assert.Equal(1024, animation.Angle(0, 0));
        Assert.Equal((0x4000 + 255) >> 4, animation.Angle(0, 1));
        Assert.Equal(1, animation.FrameOf(1));
        Assert.Equal(chunk, animation.Write());
    }

    [Fact]
    public void KeyListIsReadWhenKeysDifferFromFrames()
    {
        var data = new List<byte>(new byte[8]);
        data.AddRange(BitConverter.GetBytes((ushort)10)); // frames
        data.AddRange(BitConverter.GetBytes((ushort)2));  // keys
        data.AddRange(BitConverter.GetBytes((ushort)7680));
        data.AddRange(BitConverter.GetBytes((ushort)1));
        data.AddRange([0, 0x9B, 0, 0, 9, 0, 0, 0]);        // keys at frames 0 and 9, event 0x9B on the first
        data.AddRange([0, 0]);                              // last track: stride 0
        data.AddRange(BitConverter.GetBytes((ushort)0x1000));
        data.AddRange(BitConverter.GetBytes((ushort)0));
        data.AddRange([0, 0]);
        var animation = ModelAnimation.Read("N001", data.ToArray());

        Assert.Equal(9, animation.FrameOf(1));
        Assert.Equal(new AnimationKey(0, 0x9B, 0, 0), animation.KeyList[0]);
        Assert.Single(animation.Tracks);
    }

    [Fact]
    public void BrokenTrackChainsAreKeptWithAProblemInsteadOfFailing()
    {
        var chunk = AnimationChunk();
        Assert.Throws<InvalidDataException>(() => ModelAnimation.Read("N000", new byte[4])); // not even a header
        Assert.Null(ModelAnimation.Read("N000", chunk).Problem);

        // 10 of the 1769 chunks on the disc have extra bytes before the first track; the reader keeps their bytes and reports it.
        var shortened = ModelAnimation.Read("N000", chunk.AsSpan(0, 0x14));       // second track missing
        Assert.NotNull(shortened.Problem);
        Assert.Empty(shortened.Tracks);
        var badStride = (byte[])chunk.Clone();
        BinaryPrimitives.WriteInt16LittleEndian(badStride.AsSpan(0x10), 200);
        Assert.Contains("stride 200", ModelAnimation.Read("N000", badStride).Problem);
        var zeroStride = (byte[])chunk.Clone();
        BinaryPrimitives.WriteInt16LittleEndian(zeroStride.AsSpan(0x10), 0);       // a stride of 0 before the last track
        var withZero = ModelAnimation.Read("N000", zeroStride);
        Assert.Contains("stride 0", withZero.Problem);
        Assert.Equal(zeroStride, withZero.Write());
    }

    // --- pose and skinning ---

    [Fact]
    public void PoseAppliesTheCommandsInBoneOrder()
    {
        var skeleton = ModelSkeleton.Read("S006", SkeletonChunk());
        var animation = ModelAnimation.Read("N350", AnimationChunk());
        var pose = SkeletonPose.Compute(skeleton, animation, 0, SineTable.Computed);

        Assert.Equal(3, pose.Skin.Count);
        // Bone 1: rotation about X by a quarter turn about its joint at y = 100.
        Assert.Equal((0, 100, 0), pose.Joints[1]);
        var (x, y, z) = pose.Skin[1].TransformVertex(0, 1000, 0);
        Assert.Equal((0, 100, 1000), ((int)x, (int)y, (int)z));
        // Bone 2 hangs 50 above bone 1's joint in bone 1's frame: that frame is turned, so the offset points along z.
        Assert.Equal(0, pose.Joints[2].X);
        Assert.Equal(100, pose.Joints[2].Y);
        Assert.Equal(50, pose.Joints[2].Z);
    }

    [Fact]
    public void PoseNeedsAnAnimationWithEnoughTracks()
    {
        var skeleton = ModelSkeleton.Read("S006", SkeletonChunk());
        var shortAnimation = ModelAnimation.Read("N350", AnimationChunk(trackCount: 1));
        Assert.Throws<InvalidDataException>(() => SkeletonPose.Compute(skeleton, shortAnimation, 0, SineTable.Computed));
        var animation = ModelAnimation.Read("N350", AnimationChunk());
        Assert.Throws<ArgumentOutOfRangeException>(() => SkeletonPose.Compute(skeleton, animation, 2, SineTable.Computed));
    }

    [Fact]
    public void SkinningMovesRunsAndBlendsTheSharedVertex()
    {
        var skeleton = ModelSkeleton.Read("S006", SkeletonChunk());
        var animation = ModelAnimation.Read("N350", AnimationChunk());
        var skin = ModelSkin.Read("W006", SkinChunk());
        var pose = SkeletonPose.Compute(skeleton, animation, 0, SineTable.Computed);
        ModelVertex[] source = [new(0, 1000, 0), new(10, 1000, 0), new(0, 1000, 0)];

        var result = pose.Apply(source, skin);

        // Record 0 uses bone 1: vertices 0 and 1 are turned about X (y 1000 -> z 1000, plus the joint's y 100).
        Assert.Equal(new ModelVertex(10, 100, 1000), result[1]);
        // Record 1 uses bone 2: vertex 2 is moved by bone 2's matrix; vertex 0 is mixed half and half with it.
        var bone2 = pose.Skin[2].TransformVertex(0, 1000, 0);
        Assert.Equal(new ModelVertex(bone2.X, bone2.Y, bone2.Z), result[2]);
        var own = pose.Skin[1].TransformVertex(0, 1000, 0);
        Assert.InRange(result[0].Y, Math.Min(own.Y, bone2.Y) - 1, Math.Max(own.Y, bone2.Y) + 1);
        Assert.InRange(result[0].Z, Math.Min(own.Z, bone2.Z) - 1, Math.Max(own.Z, bone2.Z) + 1);
        Assert.Equal((own.Y + bone2.Y) / 2.0, result[0].Y, 1.0);
    }

    // --- matrices ---

    [Fact]
    public void MatrixMultiplyKeepsTheIdentityAndAddsTranslations()
    {
        var m = FixedMatrix.Identity.WithTranslation(1600, -3200, 80000);
        var product = FixedMatrix.Multiply(FixedMatrix.Identity, m);
        Assert.Equal((1600, -3200, 80000), (product.Translation(0), product.Translation(1), product.Translation(2)));
        Assert.Equal(4096, product[1, 1]);

        // Rotation by a quarter turn about Z maps the translation (x, 0, 0) to (0, x, 0).
        var turned = FixedMatrix.Multiply(FixedMatrix.RotateZ(1024, SineTable.Computed), FixedMatrix.Identity.WithTranslation(4096, 0, 0));
        Assert.Equal((0, 4096, 0), (turned.Translation(0), turned.Translation(1), turned.Translation(2)));
    }

    [Fact]
    public void SineTableIsAQuarterWaveShifted()
    {
        var sine = SineTable.Computed;
        Assert.Equal((0, 4096, 0, -4096), (sine.Sin(0), sine.Sin(1024), sine.Sin(2048), sine.Sin(3072)));
        Assert.Equal((4096, 0, -4096), (sine.Cos(0), sine.Cos(1024), sine.Cos(2048)));
        Assert.Equal(sine.Sin(5), sine.Sin(4096 + 5));
    }

    [Fact]
    public void FormReadsSkeletonSkinAndAnimations()
    {
        var form = ModelForm.Read(ModelFormTests.Form(
            ("O006", ModelFormTests.MeshChunk()), ("S006", SkeletonChunk()), ("W006", SkinChunk()), ("N000", AnimationChunk()), ("N001", AnimationChunk())));

        Assert.Equal((1, 1, 2), (form.Skeletons.Count, form.Skins.Count, form.Animations.Count));
        Assert.Same(form.Skeletons[0], form.SkeletonOf(form.Meshes[0]));
        Assert.Same(form.Skins[0], form.SkinOf(form.Meshes[0]));
        Assert.Null(form.SkeletonOf(ModelMesh.Read("M007", ModelFormTests.MeshChunk())));
    }
}

/// <summary>Opt-in: skeletons, skins and animations of the disc named by <c>BAT_DISC_DIR</c>.</summary>
public class ModelSkeletonDiscTests
{
    private static IEnumerable<(string File, string Entry, ModelForm Form)> Forms(string root)
    {
        foreach (var path in Directory.EnumerateFiles(root, "*.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            foreach (var entry in McdArchive.ReadDirectory(mcd))
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (ModelForm.IsModelForm(bytes))
                    yield return (Path.GetFileName(path), entry.Name, ModelForm.Read(bytes));
            }
        }
    }

    [Fact]
    public void SkeletonsSkinsAndAnimationsMatchTheDocument()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var shapes = new Dictionary<(int Bones, int Tracks), int>();
        var skinned = 0;
        var problems = new List<string>();
        foreach (var (file, entry, form) in Forms(root))
        {
            problems.AddRange(form.Animations.Where(a => a.Problem is not null).Select(a => $"{file}/{entry} {a.Id}: {a.Problem}"));
            foreach (var skeleton in form.Skeletons)
            {
                var where = $"{file}/{entry} {skeleton.Id}";
                shapes[(skeleton.Bones.Count - 1, skeleton.TrackCount)] = shapes.GetValueOrDefault((skeleton.Bones.Count - 1, skeleton.TrackCount)) + 1;
                Assert.Equal(skeleton.Bones.Count - 1, skeleton.Names.Count);

                // models.md: the skin's runs partition the vertices of the mesh with the same number.
                var mesh = form.Meshes.Single(m => m.Number == skeleton.Number);
                var skin = form.SkinOf(mesh)!;
                Assert.True(skin != null, where);
                Assert.Equal(skeleton.Bones.Count - 1, skin.Bones.Count);
                Assert.DoesNotContain(-1, skin.OwnerOfVertices(mesh.Vertices.Count));
                skinned++;

                Assert.Contains(form.Animations, a => a.Tracks.Count == skeleton.TrackCount);
            }
        }
        // models.md: 142 skeletons of 27 bones consume 67 tracks, 6 of 26 bones consume 84.
        Assert.Equal(148, skinned);
        Assert.Equal(142, shapes[(27, 67)]);
        Assert.Equal(6, shapes[(26, 84)]);
        Assert.Equal(2, shapes.Count);
        // models.md says every animation chain ends at the chunk end; 10 of the 1769 chunks do not (see ModelAnimation.Problem).
        Assert.True(problems.Count == 10, $"{problems.Count} animations with a broken track chain: {string.Join(" | ", problems)}");
    }

    [Fact]
    public void EveryFittingAnimationPosesEverySkeletonWithoutLeavingTheModel()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;
        var exe = Directory.EnumerateFiles(root, "SLUS_*", SearchOption.TopDirectoryOnly).FirstOrDefault();
        var sine = exe is null ? SineTable.Computed : ExeInfo.Parse(File.ReadAllBytes(exe)).SineTable ?? SineTable.Computed;

        var poses = 0;
        foreach (var (file, entry, form) in Forms(root))
        foreach (var skeleton in form.Skeletons)
        {
            var mesh = form.Meshes.Single(m => m.Number == skeleton.Number);
            var skin = form.SkinOf(mesh)!;
            // The T pose of the file is the extent a posed model has to stay within (arms and legs move, they do not fly off).
            var limit = mesh.Vertices.Max(v => Math.Max(Math.Abs((int)v.X), Math.Max(Math.Abs((int)v.Y), Math.Abs((int)v.Z)))) * 4;
            foreach (var animation in form.Animations.Where(a => a.Tracks.Count == skeleton.TrackCount))
            foreach (var key in new[] { 0, animation.Keys - 1 })
            {
                var pose = SkeletonPose.Compute(skeleton, animation, key, sine);
                var posed = pose.Apply(mesh.Vertices, skin);
                var worst = posed.Max(v => Math.Max(Math.Abs((int)v.X), Math.Max(Math.Abs((int)v.Y), Math.Abs((int)v.Z))));
                Assert.True(worst <= limit, $"{file}/{entry} {skeleton.Id} {animation.Id} key {key}: vertex at {worst}, T pose extent {limit / 4}");
                poses++;
            }
        }
        Assert.True(poses > 1000);
    }
}
