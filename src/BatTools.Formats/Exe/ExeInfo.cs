using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Models;

namespace BatTools.Formats.Exe;

/// <summary>One entry of the render command table (<c>{u32 handler, u32 flags}</c>, 0x71 entries at 0x800226E8).</summary>
/// <param name="Handler">Address of the handler function in the EXE (0 = none).</param>
/// <param name="Flags">Low half: handler flags; high half: mask the request's mask must share a bit with, else the command is skipped.</param>
public readonly record struct RenderCommandEntry(uint Handler, uint Flags)
{
    /// <summary><c>RenderPolys</c>: textured quad <c>POLY_FT4</c>.</summary>
    public const uint RenderPolys = 0x8002060C;

    /// <summary><c>RenderPolys_2</c> (entry 0x20): textured quad.</summary>
    public const uint RenderPolys2 = 0x80020A98;

    /// <summary><c>func_80020934</c>: textured triangle <c>POLY_FT3</c>.</summary>
    public const uint RenderTriangle = 0x80020934;

    public ushort HandlerFlags => (ushort)(Flags & 0xFFFF);
    public ushort Mask => (ushort)(Flags >> 16);

    /// <summary>True when the handler reads the uv flags the way <c>RenderPolys</c> / the triangle handler do (rotation, mirror, other corners).</summary>
    public bool UsesUvFlags => Handler is RenderPolys or RenderPolys2 or RenderTriangle;
}

/// <summary>
/// What is read from the user's own <c>SLUS_003.93</c> (NTSC-U): the PS-X EXE header and the render command table.
/// Offsets of the EXE live here and nowhere else (see <c>docs/formats.md</c>); another version is refused.
/// </summary>
public sealed class ExeInfo
{
    public const int HeaderSize = 0x800;
    public const uint CommandTableAddress = 0x800226E8;
    public const int CommandCount = 0x71;
    public const uint SineTableAddress = 0x80062C50;
    private const uint ActorScaleTableAddress = 0x80061B70;
    private const int ActorScaleCount = 9;
    private const uint AssetTableAddress = 0x80061CB0;
    private const int AssetCount = 131;
    private const int AssetEntrySize = 20;

    private ExeInfo(uint loadAddress, IReadOnlyList<RenderCommandEntry> commands, SineTable? sineTable, string?[] assetPaths,
        (int X, int Y, int Z)[] actorScales)
    {
        LoadAddress = loadAddress;
        Commands = commands;
        SineTable = sineTable;
        _assetPaths = assetPaths;
        _actorScales = actorScales;
    }

    private readonly string?[] _assetPaths;
    private readonly (int X, int Y, int Z)[] _actorScales;

    /// <summary>Actor scale vector from the executable in units of 1/4096.</summary>
    public (int X, int Y, int Z)? ActorScale(int index) => (uint)index < _actorScales.Length ? _actorScales[index] : null;

    /// <summary>Disc path for a level descriptor's file ID, with forward slashes.</summary>
    public string? AssetPath(uint id) => id < _assetPaths.Length ? _assetPaths[id] : null;

    /// <summary>The wave table <c>D_80062C50</c> (4096 s16: sine of a 12-bit angle scaled by 4096); null when the image is too short to hold it.</summary>
    public SineTable? SineTable { get; }

    public uint LoadAddress { get; }

    /// <summary>The 0x71 render commands, indexed by the handler number of a primitive record.</summary>
    public IReadOnlyList<RenderCommandEntry> Commands { get; }

    public static ExeInfo Parse(ReadOnlySpan<byte> exe)
    {
        if (exe.Length < HeaderSize || !exe[..8].SequenceEqual("PS-X EXE"u8))
            throw new InvalidDataException("EXE: no 'PS-X EXE' header at offset 0x0.");
        var load = BinaryPrimitives.ReadUInt32LittleEndian(exe[0x18..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(exe[0x1C..]);
        var offset = (long)CommandTableAddress - load + HeaderSize;
        var length = CommandCount * 8L;
        if (load > CommandTableAddress || CommandTableAddress + length > (long)load + size || offset + length > exe.Length)
            throw new InvalidDataException(
                $"EXE: the command table 0x{CommandTableAddress:X} is outside the image (load address 0x{load:X}, size 0x{size:X}); only the NTSC-U SLUS_003.93 is supported.");

        var commands = new RenderCommandEntry[CommandCount];
        for (var i = 0; i < commands.Length; i++)
            commands[i] = new RenderCommandEntry(
                BinaryPrimitives.ReadUInt32LittleEndian(exe[(int)(offset + i * 8)..]),
                BinaryPrimitives.ReadUInt32LittleEndian(exe[(int)(offset + i * 8 + 4)..]));

        // Entries 0 and 1 are a quad and a triangle with the two main handlers in every build the research repo knows.
        if (commands[0].Handler != RenderCommandEntry.RenderPolys || commands[1].Handler != RenderCommandEntry.RenderTriangle)
            throw new InvalidDataException(
                $"EXE: render command table entries 0 / 1 are 0x{commands[0].Handler:X} / 0x{commands[1].Handler:X}, expected 0x{RenderCommandEntry.RenderPolys:X} / 0x{RenderCommandEntry.RenderTriangle:X}; only the NTSC-U SLUS_003.93 is supported.");

        SineTable? sine = null;
        var sineOffset = (long)SineTableAddress - load + HeaderSize;
        if (SineTableAddress + (long)Models.SineTable.Size * 2 <= (long)load + size && sineOffset + Models.SineTable.Size * 2 <= exe.Length)
        {
            var values = new short[Models.SineTable.Size];
            for (var i = 0; i < values.Length; i++)
                values[i] = BinaryPrimitives.ReadInt16LittleEndian(exe[(int)(sineOffset + i * 2)..]);
            sine = new SineTable(values);
        }
        var paths = new string?[AssetCount];
        var assetOffset = (long)AssetTableAddress - load + HeaderSize;
        var imageEnd = (int)Math.Min(exe.Length, size + (long)HeaderSize);
        if (assetOffset >= HeaderSize && assetOffset + AssetCount * AssetEntrySize <= imageEnd)
        {
            for (var i = 0; i < paths.Length; i++)
            {
                var address = BinaryPrimitives.ReadUInt32LittleEndian(exe[((int)assetOffset + i * AssetEntrySize)..]);
                var at = (long)address - load + HeaderSize;
                if (at < HeaderSize || at >= imageEnd)
                    continue;
                var tail = exe[(int)at..imageEnd];
                var end = tail.IndexOf((byte)0);
                if (end > 0)
                    paths[i] = Encoding.ASCII.GetString(tail[..end]).Replace('\\', '/');
            }
        }
        var scaleOffset = (long)ActorScaleTableAddress - load + HeaderSize;
        const int scaleSize = 3 * sizeof(int);
        (int X, int Y, int Z)[] actorScales = [];
        if (scaleOffset >= HeaderSize && scaleOffset + ActorScaleCount * scaleSize <= imageEnd)
        {
            actorScales = new (int, int, int)[ActorScaleCount];
            for (var i = 0; i < actorScales.Length; i++)
            {
                var vector = exe[((int)scaleOffset + i * scaleSize)..];
                actorScales[i] = (BinaryPrimitives.ReadInt32LittleEndian(vector),
                    BinaryPrimitives.ReadInt32LittleEndian(vector[4..]), BinaryPrimitives.ReadInt32LittleEndian(vector[8..]));
            }
        }
        return new ExeInfo(load, commands, sine, paths, actorScales);
    }
}
