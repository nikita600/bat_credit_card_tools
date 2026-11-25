using System.Text;

namespace BatTools.Formats.Maps;

/// <summary>One 4-byte script command <c>{opcode, a, b, c}</c> (see <c>docs/file_formats/map_scripts.md</c> in the research repo).</summary>
public readonly record struct ScriptCommand(byte Opcode, byte A, byte B, byte C);

/// <summary>
/// One script of the script section of a <c>MAP0</c>: <c>u16 n; u16 reserved; n x command</c>. <see cref="Reserved"/> is always 0 on
/// the disc and is kept so that a write can reproduce the bytes.
/// </summary>
public sealed record MapScript(int Index, ushort Reserved, IReadOnlyList<ScriptCommand> Commands);

/// <summary>One line of a script listing.</summary>
/// <param name="Line">Command index in the script (0-based: the line numbers of <c>goto line</c> count from the first command).</param>
/// <param name="Bytes">The four bytes as hex.</param>
/// <param name="Text">The command in the words of the game's debug strings.</param>
/// <param name="Indent">Nesting depth of <c>Loop { ... }</c> blocks.</param>
/// <param name="IsTarget">Some <c>goto line</c> of the same script jumps here.</param>
public sealed record ScriptLine(int Line, string Bytes, string Text, int Indent, bool IsTarget);

/// <summary>
/// The command set of the map script interpreter (<c>HandleGameCommands</c>, handler table at 0x800D0D78, 130 opcodes
/// <c>0x00..0x81</c>) and a text rendering of it. The command texts are the debug format strings of the game
/// (<c>0x800D0B70</c>), with the three argument bytes inserted in order; opcodes whose handler is the "illegal" stub do nothing and are
/// listed as raw data.
/// </summary>
public static class MapScriptDisassembler
{
    /// <summary>Number of opcodes the interpreter knows; a larger opcode is reported by the game and skipped.</summary>
    public const int OpcodeCount = 0x82;

    // Debug format strings; null = illegal stub. Opcodes with a note in map_scripts.md ("Illegal %d" with a real handler) are overridden
    // in Describe.
    private static readonly string?[] Templates = BuildTemplates();

    private static string?[] BuildTemplates()
    {
        var t = new string?[OpcodeCount];
        void Set(int opcode, string text) => t[opcode] = text;
        Set(0x00, "Enemy(%d).Power += %d");
        Set(0x01, "Enemy(%d).Power -= %d");
        Set(0x02, "Enemy(%d).Power = %d");
        Set(0x03, "Give world position To enemy (%d)");
        Set(0x04, "Wait until enemy %d has property %d");
        Set(0x05, "Kill if enemy %d has property %d");
        Set(0x06, "Kill all enemies");
        Set(0x0A, "Pickup(%d).Power += %d");
        Set(0x0B, "Pickup(%d).Power -= %d");
        Set(0x0C, "Pickup(%d).Power = %d");
        Set(0x0D, "Give world position To pickup (%d)");
        Set(0x0E, "Wait until pickup %d has property %d");
        Set(0x0F, "Kill if pickup %d has property %d");
        Set(0x14, "3DObject(%d).Power += %d");
        Set(0x15, "3DObject(%d).Power -= %d");
        Set(0x16, "3DObject(%d).Power = %d");
        Set(0x17, "Give world position To 3DObject (%d)");
        Set(0x18, "Is Object %d Powered up");
        Set(0x19, "Damage object %d, behaviour %d, -%d Hit pts");
        Set(0x1A, "Wait until object %d has property %d");
        Set(0x1C, "Use object %d as camera for %d 1/10th secs, flags=%d");
        Set(0x1E, "Lift(%d).Power += %d");
        Set(0x1F, "Lift(%d).Power -= %d");
        Set(0x20, "Lift(%d).Power = %d");
        Set(0x21, "Force Lift(%d) to %d, spd(%d)");
        Set(0x22, "Kill if lift(%d) not powered");
        Set(0x23, "Lift(%d) goes to hgt(%d), spd(%d)");
        Set(0x24, "Wait until Lift(%d) stops");
        Set(0x25, "Change lift model to %d");
        Set(0x32, "Wait until Var(%d) [%d] %d");
        Set(0x33, "Terminate if Var(%d) [%d] %d");
        Set(0x34, "Wait until Flag(%d) = %d");
        Set(0x35, "Terminate if Flag(%d) = %d");
        Set(0x36, "Goto if Flag(%d) = %d, event %d");
        Set(0x37, "if Var(%d) = %d, goto line %d");
        Set(0x38, "if Var(%d) <> %d, goto line %d");
        Set(0x39, "if Flag(%d) = SET, goto line %d");
        Set(0x3A, "if Flag(%d) = CLEAR, goto line %d");
        Set(0x3B, "Terminate if Var(%d) [%d] Var(%d)");
        Set(0x3C, "Var(%d) += %d");
        Set(0x3D, "Var(%d) -= %d");
        Set(0x3E, "Var(%d) = %d");
        Set(0x3F, "Var(%d) -> Var(%d)");
        Set(0x40, "Var(%d) = Random(0 -> %d)");
        Set(0x41, "Var(%d) = Var(%d) + Var(%d)");
        Set(0x43, "Toggle Flag(%d)");
        Set(0x44, "Set Flag(%d)");
        Set(0x45, "Clear Flag(%d)");
        Set(0x46, "Debug Marker (%d)");
        Set(0x47, "Press a key...");
        Set(0x48, "Turn on full debugging");
        Set(0x4C, "Wait until level %d is the current, unfinished mission"); // debug text "Illegal %d", meaning from the code
        Set(0x4D, "Set user defined camera attribute %d to be camera type %d");
        Set(0x4E, "Use load buffer, type %d, flags %d");
        Set(0x4F, "Wait For mocap slot to be free");
        Set(0x50, "Wait (%d * 1/10sec)");
        Set(0x51, "Wait (%d frames)");
        Set(0x52, "Wait (%d seconds)");
        Set(0x53, "Set trigger %d timer to %d");
        Set(0x54, "User Attribute %d = %d");
        Set(0x55, "Play CDDA track %d, Vol");
        Set(0x56, "SFX %d, Vol %d");
        Set(0x57, "--End of day--");
        Set(0x58, "Display hint message %d for %d 1/10ths of a sec.");
        Set(0x59, "Kill if not chunk (X:%d, Y:%d in chunkmap)");
        Set(0x5A, "Goto event (%d)");
        Set(0x5B, "Start event (%d)");
        Set(0x5C, "Stop event (%d)");
        Set(0x5D, "Never run event (%d)");
        Set(0x5E, "Loop (%d) {");
        Set(0x5F, "} EndLoop");
        Set(0x60, "Cheat %d = %d (1=on, 0=off)");
        Set(0x61, "Attract-mode replay flag (no effect otherwise)"); // debug text "Illegal %d"
        Set(0x62, "Terminate unless the player stands in a cell with script zone %d"); // debug text "Illegal %d"
        Set(0x63, "Loose game");
        Set(0x64, "Anim(%d).Power += %d");
        Set(0x65, "Anim(%d).Power -= %d");
        Set(0x66, "Anim(%d).Power = %d");
        Set(0x67, "Start Anim %d");
        Set(0x68, "Force Anim %d");
        Set(0x6A, "Frame L:%d, H:%d, wait(%d)");
        Set(0x6B, "Frame L:%d, H:%d, wait(Random(%d))");
        Set(0x6D, "Reset Animation %d");
        Set(0x6E, "Light(%d).Power += %d");
        Set(0x6F, "Light(%d).Power -= %d");
        Set(0x70, "Light(%d).Power = %d");
        Set(0x78, "Teleport to X=%d,Y=%d, Flag=%d");
        Set(0x79, "Change player to character %d");
        Set(0x7A, "Swimming function (1=on,0=off) %d");
        Set(0x7B, "Change level to %d");
        Set(0x7C, "Enable (1) Disable (0) player = %d");
        Set(0x7D, "Give pickup, collection behav %d, Data1 %d");
        Set(0x7E, "Player in car");
        Set(0x7F, "Player into duct, direction %d");
        Set(0x80, "Player out of duct, direction %d");
        Set(0x81, "Start player combo %d");
        return t;
    }

    /// <summary>True when the interpreter has a real handler for the opcode (the others are the "illegal" stub or out of range).</summary>
    public static bool IsKnown(byte opcode) => opcode < OpcodeCount && Templates[opcode] is not null;

    /// <summary>The local pickup record named by a command, if any. Give pickup uses a collection kind instead.</summary>
    public static int? PickupRecordIndex(ScriptCommand command) =>
        command.Opcode is >= 0x0A and <= 0x0F ? command.A : null;

    /// <summary>
    /// The script operator of the compare commands (<c>func_800A0BE0</c>): 0 =, 1 &lt;&gt;, 2 &gt;, 3 &lt; (left operand against right);
    /// any other value never holds.
    /// </summary>
    public static string OperatorText(byte op) => op switch
    {
        0 => "=",
        1 => "<>",
        2 => ">",
        3 => "<",
        _ => $"?{op}",
    };

    /// <summary>The line a <c>goto line</c> command jumps to, or null for every other command.</summary>
    public static int? JumpLine(ScriptCommand c) => c.Opcode switch
    {
        0x37 or 0x38 => c.C,
        0x39 or 0x3A => c.B,
        _ => null,
    };

    /// <summary>The command in words. Argument bytes the command does not use are shown as a trailing comment when they are not 0.</summary>
    public static string Describe(ScriptCommand c)
    {
        if (c.Opcode >= OpcodeCount)
            return $".db 0x{c.Opcode:X2}, {c.A}, {c.B}, {c.C} ; opcode past 0x81: reported and skipped by the game";
        var template = Templates[c.Opcode];
        if (template is null)
            return $".db 0x{c.Opcode:X2}, {c.A}, {c.B}, {c.C} ; illegal opcode: the handler does nothing";

        var used = 0;
        string text;
        switch (c.Opcode)
        {
            case 0x32 or 0x33:
                text = $"{(c.Opcode == 0x32 ? "Wait until" : "Terminate if")} Var({c.A}) {OperatorText(c.B)} {c.C}";
                used = 3;
                break;
            case 0x3B:
                text = $"Terminate if Var({c.A}) {OperatorText(c.B)} Var({c.C})";
                used = 3;
                break;
            case 0x34 or 0x35: // b = 1: the flag is set, any other value: it is clear (func_800A0D8C / func_800A0DF4)
                text = $"{(c.Opcode == 0x34 ? "Wait until" : "Terminate if")} Flag({c.A}) = {(c.B == 1 ? "SET" : "CLEAR")}";
                used = 2;
                break;
            case 0x5E:
                text = c.A == 0xFF ? "Loop (forever) {" : $"Loop ({c.A}) {{"; // an EndLoop count of 0xFF is never decremented
                used = 1;
                break;
            default:
                text = Substitute(template, c, out used);
                break;
        }

        var extra = new StringBuilder();
        if (used < 1 && c.A != 0)
            extra.Append($" a={c.A}");
        if (used < 2 && c.B != 0)
            extra.Append($" b={c.B}");
        if (used < 3 && c.C != 0)
            extra.Append($" c={c.C}");
        return extra.Length == 0 ? text : $"{text} ;{extra}";
    }

    private static string Substitute(string template, ScriptCommand c, out int used)
    {
        Span<byte> args = [c.A, c.B, c.C];
        var text = new StringBuilder();
        used = 0;
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] == '%' && i + 1 < template.Length && template[i + 1] == 'd')
            {
                text.Append(used < 3 ? args[used] : 0);
                used++;
                i++;
            }
            else
                text.Append(template[i]);
        }
        return text.ToString();
    }

    /// <summary>The listing of one script: line numbers, bytes, text, loop nesting and the lines other commands jump to.</summary>
    public static IReadOnlyList<ScriptLine> Listing(MapScript script)
    {
        var targets = script.Commands.Select(JumpLine).Where(t => t is not null).Select(t => t!.Value).ToHashSet();
        var lines = new List<ScriptLine>(script.Commands.Count);
        var depth = 0;
        for (var i = 0; i < script.Commands.Count; i++)
        {
            var c = script.Commands[i];
            if (c.Opcode == 0x5F && depth > 0)
                depth--;
            var text = Describe(c);
            // EV_GOTO_LINE: a line past the last command is not taken (the script goes on); a line equal to the count ends the script.
            if (JumpLine(c) is { } jump && jump >= script.Commands.Count)
                text += jump == script.Commands.Count ? " ; = end of the script" : " ; past the end: never taken";
            lines.Add(new ScriptLine(i, $"{c.Opcode:X2} {c.A:X2} {c.B:X2} {c.C:X2}", text, depth, targets.Contains(i)));
            if (c.Opcode == 0x5E)
                depth++;
        }
        return lines;
    }

    /// <summary>The whole listing as text, one line per command (for copying and for the CLI).</summary>
    public static string ListingText(MapScript script)
    {
        var text = new StringBuilder();
        foreach (var line in Listing(script))
            text.AppendLine($"{(line.IsTarget ? ">" : " ")}{line.Line,3}  {line.Bytes}  {new string(' ', line.Indent * 2)}{line.Text}");
        return text.ToString();
    }
}
