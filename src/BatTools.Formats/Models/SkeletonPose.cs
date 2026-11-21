namespace BatTools.Formats.Models;

/// <summary>
/// The pose of a skeleton at one key of an animation: <see cref="Skin"/> are the matrices the game hands to the skinning
/// (<c>bones[i]</c> of <c>func_80029ABC</c>), <see cref="Joints"/> the origin of every bone frame in the posed model.
/// </summary>
public sealed class SkeletonPose(IReadOnlyList<FixedMatrix> skin, IReadOnlyList<(int X, int Y, int Z)> joints, FixedMatrix? actorMatrix = null)
{
    /// <summary>Matrix of each bone (root first). A vertex of bone <c>i</c> in the file is transformed by it.</summary>
    public IReadOnlyList<FixedMatrix> Skin { get; } = skin;

    /// <summary>Position of each bone's joint in vertex units (translation of the bone frame, <c>t &gt;&gt; 4</c>).</summary>
    public IReadOnlyList<(int X, int Y, int Z)> Joints { get; } = joints;

    /// <summary>
    /// Works out the bone matrices for <paramref name="key"/> exactly as <c>func_80029ABC</c> does (integer matrices, commands 0-10).
    /// The default actor matrix is the identity, and the root's translation is kept (the game drops its X and Z in one mode,
    /// <c>D_80069D76 == 1</c>).
    /// </summary>
    /// <param name="rootMotion">
    /// False drops the root's X and Z translation (the game does that while <c>D_80069D76 == 1</c> and adds the difference to the actor's
    /// ground position instead), so a walking model stays in place.
    /// </param>
    /// <param name="actorMatrix">The outer matrix for the pose, applied before the first bone's transforms are composed.</param>
    public static SkeletonPose Compute(ModelSkeleton skeleton, ModelAnimation animation, int key, SineTable sine, bool rootMotion = true,
        FixedMatrix? actorMatrix = null)
    {
        if (animation.Tracks.Count < skeleton.TrackCount)
            throw new InvalidDataException(
                $"{animation.Id} has {animation.Tracks.Count} tracks, the skeleton {skeleton.Id} consumes {skeleton.TrackCount}.");
        if ((uint)key >= (uint)Math.Max(animation.Keys, 1))
            throw new ArgumentOutOfRangeException(nameof(key), key, $"The animation has {animation.Keys} keys.");

        var count = skeleton.Bones.Count;
        var skin = new FixedMatrix[count];
        var joints = new (int, int, int)[count];
        var track = 0;

        for (var i = 0; i < count; i++)
        {
            var bone = skeleton.Bones[i];
            FixedMatrix a;
            FixedMatrix c = FixedMatrix.Identity;
            if (i == 0)
            {
                a = FixedMatrix.Identity;
            }
            else
            {
                if (bone.Commands.Count == 0)
                {
                    skin[i] = skin[bone.Parent]; // a bone without commands is a copy of its parent's matrix
                    joints[i] = skin[i].Origin;
                    continue;
                }
                a = FixedMatrix.Multiply(skin[bone.Parent], bone.Local);
            }

            foreach (var command in bone.Commands)
            {
                var combine = true;
                FixedMatrix b;
                switch (command)
                {
                    case 0: b = FixedMatrix.Identity.WithTranslation(animation.Move(track, key), 0, 0); combine = i != 0; break;
                    case 1: b = FixedMatrix.Identity.WithTranslation(0, animation.Move(track, key), 0); combine = i != 0; break;
                    case 2: b = FixedMatrix.Identity.WithTranslation(0, 0, animation.Move(track, key)); combine = i != 0; break;
                    case 3: b = FixedMatrix.RotateX(animation.Angle(track, key), sine); break;
                    case 4: b = FixedMatrix.RotateY(animation.Angle(track, key), sine); break;
                    case 5: b = FixedMatrix.RotateZ(animation.Angle(track, key), sine); break;
                    case 6: b = FixedMatrix.Stretch(animation.Move(track, key), bone.Axis.ToArray()); break;
                    case 7:
                        b = FixedMatrix.Identity.WithTranslation(animation.Move(track, key), animation.Move(track + 1, key), animation.Move(track + 2, key));
                        combine = i != 0;
                        track += 2;
                        break;
                    case 8:
                        b = FixedMatrix.Identity.WithTranslation(animation.Move(track + 2, key), animation.Move(track + 1, key), animation.Move(track, key));
                        combine = i != 0;
                        track += 2;
                        break;
                    case 9:
                        b = FixedMatrix.FromEuler(animation.SignedAngle(track, key), animation.SignedAngle(track + 1, key), animation.SignedAngle(track + 2, key), sine);
                        track += 2;
                        break;
                    case 10:
                        // func_800295B0(r2, r1, r0): the last angle read goes first.
                        b = FixedMatrix.FromAnglesABC(animation.Angle(track + 2, key), animation.Angle(track + 1, key), animation.Angle(track, key), sine);
                        track += 2;
                        break;
                    default:
                        b = FixedMatrix.Identity; // the game ignores unknown commands but still consumes a track
                        break;
                }

                if (combine)
                    a = FixedMatrix.Multiply(a, b);
                else
                    c = b;
                track++;
            }

            if (i == 0)
            {
                if (!rootMotion)
                    c = c.WithTranslation(0, c.Translation(1), 0);
                skin[0] = FixedMatrix.Multiply(FixedMatrix.Multiply(actorMatrix ?? FixedMatrix.Identity, c), a);
                joints[0] = skin[0].Origin;
            }
            else
            {
                joints[i] = a.Origin; // the frame of the bone before its `after` matrix: where the joint is
                skin[i] = FixedMatrix.Multiply(a, bone.After);
            }
        }
        return new SkeletonPose(skin, joints, actorMatrix);
    }

    /// <summary>
    /// The pose at an animation frame as <c>func_8002880C</c> builds it: the pose of the key before the frame, blended with the pose of the
    /// next key by <see cref="KeySegment.Weight"/> (every matrix through <see cref="FixedMatrix.Blend"/>). <paramref name="blend"/> false
    /// shows the earlier key's pose unchanged. Joints of a blended pose are the rest joints carried by the blended matrices, so the bones
    /// stay on the skinned mesh.
    /// </summary>
    public static SkeletonPose AtFrame(
        ModelSkeleton skeleton, ModelAnimation animation, int frame, SineTable sine, bool blend = true, bool rootMotion = true)
    {
        var segment = animation.SegmentAt(frame);
        var from = Compute(skeleton, animation, segment.From, sine, rootMotion);
        var weight = blend ? segment.Weight(frame) : 0;
        if (weight == 0)
            return from;
        var to = Compute(skeleton, animation, segment.To, sine, rootMotion);

        var skin = new FixedMatrix[from.Skin.Count];
        var joints = new (int, int, int)[skin.Length];
        for (var i = 0; i < skin.Length; i++)
        {
            skin[i] = FixedMatrix.Blend(from.Skin[i], to.Skin[i], weight);
            var rest = skeleton.Bones[i].Local.Origin;
            joints[i] = i == 0 ? skin[0].Origin : skin[i].TransformPoint(rest.X, rest.Y, rest.Z);
        }
        return new SkeletonPose(skin, joints);
    }

    /// <summary>
    /// Skins the vertices as <c>func_80022500</c>: for every skin record <c>k</c> its run is transformed by the matrix of bone <c>k + 1</c>,
    /// then its blended vertices are transformed again and mixed with the first result by their weight.
    /// </summary>
    public IReadOnlyList<ModelVertex> Apply(IReadOnlyList<ModelVertex> source, ModelSkin skin)
    {
        var result = new ModelVertex[source.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var v = source[i];
            if (actorMatrix is null)
                result[i] = v;
            else
            {
                var (x, y, z) = actorMatrix.TransformVertex(v.X, v.Y, v.Z);
                result[i] = new ModelVertex(x, y, z);
            }
        }

        for (var k = 0; k < skin.Bones.Count && k + 1 < Skin.Count; k++)
        {
            var matrix = Skin[k + 1];
            var bone = skin.Bones[k];
            for (var v = bone.First; v < bone.First + bone.Count && v < source.Count; v++)
            {
                var (x, y, z) = matrix.TransformVertex(source[v].X, source[v].Y, source[v].Z);
                result[v] = new ModelVertex(x, y, z);
            }
            foreach (var blend in bone.Blended)
            {
                if (blend.Vertex >= source.Count)
                    continue;
                var (x, y, z) = matrix.TransformVertex(source[blend.Vertex].X, source[blend.Vertex].Y, source[blend.Vertex].Z);
                var w = blend.Weight >> 4;
                var inverse = SineTable.One - w;
                var old = result[blend.Vertex];
                // GPF then GPL: ((old * (1 - w)) >> 12 << 12 + new * w) >> 12, saturated to 16 bits.
                short Mix(int o, int n) => (short)Math.Clamp((((o * inverse) >> 12 << 12) + n * w) >> 12, short.MinValue, short.MaxValue);
                result[blend.Vertex] = new ModelVertex(Mix(old.X, x), Mix(old.Y, y), Mix(old.Z, z));
            }
        }
        return result;
    }
}
