using System.Buffers.Binary;

namespace BatTools.Formats.Models;

/// <summary>
/// Sine of a 12-bit angle (4096 = full turn) scaled by 4096, as the game's table <c>D_80062C50</c>. The table is read from the
/// user's EXE (<see cref="Exe.ExeInfo.SineTable"/>); <see cref="Computed"/> is the rounded sine, which differs from the table by 1
/// in 41 of the 4096 entries (checked against the NTSC-U EXE) and is only a fallback.
/// </summary>
public sealed class SineTable
{
    public const int Size = 4096;
    public const int One = 4096;

    private readonly short[] _values;

    public SineTable(ReadOnlySpan<short> values)
    {
        if (values.Length != Size)
            throw new ArgumentException($"A sine table has {Size} entries.", nameof(values));
        _values = values.ToArray();
    }

    public static SineTable Computed { get; } = new(Enumerable.Range(0, Size)
        .Select(i => (short)Math.Round(One * Math.Sin(2 * Math.PI * i / Size))).ToArray());

    public int Sin(int angle) => _values[angle & (Size - 1)];
    public int Cos(int angle) => _values[(angle + Size / 4) & (Size - 1)];
}

/// <summary>
/// The game's <c>Matrix</c> (PsyQ <c>MATRIX</c>): a 3 x 3 rotation of s16 in 1/4096 plus an s32 translation, 0x20 bytes
/// (<c>s16 m[3][3]; s16 pad; s32 t[3]</c>). The operations repeat the integer arithmetic of the game (<c>func_80029830</c>
/// and the builders in <c>text_80028E08.c</c>) so a pose comes out as the game computes it. Immutable.
/// </summary>
public sealed class FixedMatrix
{
    public const int Size = 0x20;
    private const int One = SineTable.One;

    private readonly short[] _r;
    private readonly int[] _t;

    /// <param name="rotation">Nine values, row-major: <c>m[i][j] = rotation[i * 3 + j]</c>.</param>
    public FixedMatrix(ReadOnlySpan<short> rotation, ReadOnlySpan<int> translation, short pad = 0)
    {
        if (rotation.Length != 9 || translation.Length != 3)
            throw new ArgumentException("A matrix has 9 rotation values and 3 translation values.");
        _r = rotation.ToArray();
        _t = translation.ToArray();
        Pad = pad;
    }

    public short Pad { get; }

    public short this[int row, int column] => _r[row * 3 + column];
    public int Translation(int axis) => _t[axis];

    public static FixedMatrix Identity { get; } = new([One, 0, 0, 0, One, 0, 0, 0, One], [0, 0, 0]);

    public static FixedMatrix Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < Size)
            throw new InvalidDataException($"Matrix: {data.Length} bytes, expected {Size}.");
        var r = new short[9];
        for (var i = 0; i < 9; i++)
            r[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]);
        var t = new int[3];
        for (var i = 0; i < 3; i++)
            t[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(0x14 + i * 4)..]);
        return new FixedMatrix(r, t, BinaryPrimitives.ReadInt16LittleEndian(data[0x12..]));
    }

    public FixedMatrix WithTranslation(int x, int y, int z) => new(_r, [x, y, z], Pad);

    // --- builders (text_80028E08.c) ---

    /// <summary>Rotation about X (<c>func_80029448</c>); the angle has 4096 steps per turn.</summary>
    public static FixedMatrix RotateX(int angle, SineTable sine)
    {
        int c = sine.Cos(angle), s = sine.Sin(angle);
        return new([One, 0, 0, 0, (short)c, (short)-s, 0, (short)s, (short)c], [0, 0, 0]);
    }

    /// <summary>Rotation about Y (<c>func_800294C0</c>).</summary>
    public static FixedMatrix RotateY(int angle, SineTable sine)
    {
        int c = sine.Cos(angle), s = sine.Sin(angle);
        return new([(short)c, 0, (short)s, 0, One, 0, (short)-s, 0, (short)c], [0, 0, 0]);
    }

    /// <summary>Rotation about Z (<c>func_80029538</c>).</summary>
    public static FixedMatrix RotateZ(int angle, SineTable sine)
    {
        int c = sine.Cos(angle), s = sine.Sin(angle);
        return new([(short)c, (short)-s, 0, (short)s, (short)c, 0, 0, 0, One], [0, 0, 0]);
    }

    /// <summary>Rotation from three angles (<c>func_800295B0</c>, bone command 10): <paramref name="a"/> first, <paramref name="c"/> last.</summary>
    public static FixedMatrix FromAnglesABC(int a, int b, int c, SineTable sine)
    {
        int cA = sine.Cos(a), cB = sine.Cos(b), cC = sine.Cos(c);
        int sA = sine.Sin(a), sB = sine.Sin(b), sC = sine.Sin(c);
        var acc = cA * cC;
        var acs = cA * sC;
        var asc = sA * cC;
        var ass = sA * sC;
        var bc = cB * cC;
        var bs = cB * sC;
        var asb = (asc >> 12) * sB;
        var ssb = (ass >> 12) * sB;
        var sab = sA * cB;
        var ccb = (acc >> 12) * sB;
        var csb = (acs >> 12) * sB;
        var cab = cA * cB;
        var r = new short[9];
        r[6] = (short)-sB;
        r[0] = (short)(bc >> 12);
        r[3] = (short)(bs >> 12);
        r[7] = (short)(sab >> 12);
        r[4] = (short)((acc + ssb) >> 12);
        r[1] = (short)((asb - acs) >> 12);
        r[2] = (short)((ass + ccb) >> 12);
        r[8] = (short)(cab >> 12);
        r[5] = (short)((csb - asc) >> 12);
        return new(r, [0, 0, 0]);
    }

    /// <summary>Rotation from the Euler angles <c>rot[0..2]</c> (<c>func_8002E494</c>, bone command 9); the translation is 0.</summary>
    public static FixedMatrix FromEuler(int rx, int ry, int rz, SineTable sine)
    {
        int s0 = sine.Sin(rx), c0 = sine.Cos(rx);
        int s1 = sine.Sin(ry), c1 = sine.Cos(ry);
        int s2 = sine.Sin(rz), c2 = sine.Cos(rz);
        var t = (s0 * s1) >> 12;
        var u = (c0 * s1) >> 12;
        return new(
        [
            (short)((c1 * c2) >> 12),
            (short)-((c1 * s2) >> 12),
            (short)s1,
            (short)(((c0 * s2) >> 12) + ((c2 * t) >> 12)),
            (short)(((c0 * c2) >> 12) - ((s2 * t) >> 12)),
            (short)-((s0 * c1) >> 12),
            (short)(((s0 * s2) >> 12) - ((c2 * u) >> 12)),
            (short)(((s0 * c2) >> 12) + ((s2 * u) >> 12)),
            (short)((c0 * c1) >> 12),
        ], [0, 0, 0]);
    }

    /// <summary><c>1 + (value - 1) * p * p^T</c> for the axis <paramref name="p"/> (<c>func_80029750</c>, bone command 6).</summary>
    public static FixedMatrix Stretch(int value, ReadOnlySpan<short> p)
    {
        var k = value - One;
        var e0 = (p[0] * k) >> 12;
        var e1 = (p[1] * k) >> 12;
        var e2 = (p[2] * k) >> 12;
        var p00 = p[0] * e0;
        var p11 = p[1] * e1;
        var p01 = p[0] * e1;
        var p02 = p[0] * e2;
        var p12 = p[1] * e2;
        var p22 = p[2] * e2;
        // The game shifts the off-diagonal products as unsigned values.
        short Off(int v) => (short)((uint)v >> 12);
        return new(
        [
            (short)((p00 >> 12) + One), Off(p01), Off(p02),
            Off(p01), (short)((p11 >> 12) + One), Off(p12),
            Off(p02), Off(p12), (short)((p22 >> 12) + One),
        ], [0, 0, 0]);
    }

    /// <summary>
    /// <c>a * b</c> as <c>func_80029830</c>: rotation <c>a.R * b.R</c> (each column through a 16-bit saturating <c>&gt;&gt; 12</c>),
    /// translation <c>a.R * b.t + a.t</c> with <c>b.t</c> split into a 15 bit low part and a high part, as the GTE vector holds 16 bits.
    /// </summary>
    public static FixedMatrix Multiply(FixedMatrix a, FixedMatrix b)
    {
        var r = new short[9];
        for (var j = 0; j < 3; j++)
        for (var i = 0; i < 3; i++)
        {
            long sum = 0;
            for (var k = 0; k < 3; k++)
                sum += (long)a._r[i * 3 + k] * b._r[k * 3 + j];
            sum >>= 12;
            r[i * 3 + j] = (short)Math.Clamp(sum, short.MinValue, short.MaxValue);
        }

        var hi = new long[3];
        var lo = new long[3];
        for (var k = 0; k < 3; k++)
        {
            var v = b._t[k];
            var magnitude = v < 0 ? (uint)-(long)v : (uint)v;
            hi[k] = (short)(v < 0 ? -(int)(magnitude >> 15) : (int)(magnitude >> 15));
            lo[k] = v < 0 ? -(int)(magnitude & 0x7FFF) : (int)(magnitude & 0x7FFF);
        }
        var t = new int[3];
        for (var i = 0; i < 3; i++)
        {
            long h = 0, l = 0;
            for (var k = 0; k < 3; k++)
            {
                h += (long)a._r[i * 3 + k] * hi[k];
                l += (long)a._r[i * 3 + k] * lo[k];
            }
            t[i] = (int)(l >> 12) + (int)h * 8 + a._t[i];
        }
        return new(r, t);
    }

    /// <summary>
    /// What the GTE does with <c>MVMVA</c> in the skinning: <c>(R * v &gt;&gt; 12) + (t &gt;&gt; 4)</c>, each result saturated to 16 bits.
    /// </summary>
    public (short X, short Y, short Z) TransformVertex(int x, int y, int z)
    {
        short Out(int row)
        {
            long sum = ((long)(_t[row] >> 4) << 12) + (long)_r[row * 3] * x + (long)_r[row * 3 + 1] * y + (long)_r[row * 3 + 2] * z;
            return (short)Math.Clamp(sum >> 12, short.MinValue, short.MaxValue);
        }
        return (Out(0), Out(1), Out(2));
    }

    /// <summary>
    /// <c>func_800282F0</c>: <c>a * (1 - w) + b * w</c> per element, <paramref name="weight"/> in 1/4096 for <paramref name="b"/>. The game
    /// blends with the GTE (<c>gpf</c> then <c>gpl</c>: <c>((a * (1 - w)) &gt;&gt; 12 &lt;&lt; 12 + b * w) &gt;&gt; 12</c>). The rotation is
    /// saturated to 16 bits as there; the translation is kept exact (the game's actor matrix scales a pose by 1/16, which keeps it inside
    /// the GTE's 16 bits; the viewer's identity actor matrix does not).
    /// </summary>
    public static FixedMatrix Blend(FixedMatrix a, FixedMatrix b, int weight)
    {
        var inverse = One - weight;
        var r = new short[9];
        for (var i = 0; i < 9; i++)
            r[i] = (short)Math.Clamp((((long)a._r[i] * inverse >> 12 << 12) + (long)b._r[i] * weight) >> 12, short.MinValue, short.MaxValue);
        var t = new int[3];
        for (var i = 0; i < 3; i++)
            t[i] = (int)((((long)a._t[i] * inverse >> 12 << 12) + (long)b._t[i] * weight) >> 12);
        return new FixedMatrix(r, t);
    }

    /// <summary><c>(R * v &gt;&gt; 12) + (t &gt;&gt; 4)</c> without the 16-bit saturation of the GTE (for positions that are not stored as s16).</summary>
    public (int X, int Y, int Z) TransformPoint(int x, int y, int z)
    {
        int Out(int row) => (int)((((long)(_t[row] >> 4) << 12) + (long)_r[row * 3] * x + (long)_r[row * 3 + 1] * y + (long)_r[row * 3 + 2] * z) >> 12);
        return (Out(0), Out(1), Out(2));
    }

    /// <summary>Translation in vertex units (<c>t &gt;&gt; 4</c>), the position a bone frame has in the skinned model.</summary>
    public (int X, int Y, int Z) Origin => (_t[0] >> 4, _t[1] >> 4, _t[2] >> 4);
}
