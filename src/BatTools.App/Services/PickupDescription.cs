using BatTools.Formats;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Maps;
using BatTools.Formats.Text;

namespace BatTools.App.Services;

internal static class PickupDescription
{
    public static LocalisedText? LoadNames(IGameFiles files, ExeInfo? exe)
    {
        const string name = "ENGG";
        var archive = exe?.AssetPath(0) ?? "GFX0/INGAME.MCD";
        if (!files.Exists(archive))
            return null;

        try
        {
            var entry = McdArchive.ReadDirectory(files.ReadRange(archive, 0, McdArchive.SectorSize).Span)
                .FirstOrDefault(entry => entry.Name == name);
            return entry is { Length: > 0 } && entry.Offset + entry.Length <= files.GetLength(archive)
                ? LocalisedText.Read(name, files.ReadRange(archive, entry.Offset, checked((int)entry.Length)).Span)
                : null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return null;
        }
    }

    // OVL2 ApplyPickupToPlayer: the game can substitute a different kind at spawn.
    public static (string Name, string Effect) Describe(MapPickup pickup, LocalisedText? names = null) =>
        Describe(pickup.Kind, pickup.Amount, names);

    public static (string Name, string Effect) Describe(byte kind, ushort amount, LocalisedText? names)
    {
        string? ReadName(int index) => names is not null && (uint)index < names.Strings.Count
            ? LocalisedText.Display(names.Strings[index])
            : null;

        // OVL2 GaugeColumnLines carries text indices 133, 134, 135, ordered by gauges 1, 3, 2.
        // LoadScreenMessages places the ENGG table at index 0x30.
        string Ability(int number) => ReadName(number switch { 1 => 85, 2 => 87, _ => 86 }) ?? $"Ability {number}";

        // OVL2 FirstListMenu and SecondListMenu map flagsA/flagsB inventory slots to TextStrings.
        // These indices are relative to ENGG (the HUD table index minus 0x30).
        string Gadget(int slot) => ReadName(slot switch
        {
            >= 0 and <= 13 => 55 + slot,
            14 => 73, 15 => 74, 18 => 75, 20 => 70, 21 => 69,
            _ => -1,
        }) ?? $"Gadget slot {slot}";

        string Secondary(int slot) => ReadName(slot switch
        {
            0 => 71, 1 => 72, >= 3 and <= 8 => 73 + slot,
            _ => -1,
        }) ?? $"Secondary item slot {slot}";

        return kind switch
        {
            0x00 => ("Health", $"Restores up to {(amount == 10 ? 20 : amount)} HP"),
            >= 0x01 and <= 0x03 => ($"{Ability(kind)} upgrade", $"+{amount} to the base level, capped at 100"),
            >= 0x04 and <= 0x06 => ($"{Ability(kind - 3)} boost", $"+{amount}% of the base level, capped at 150"),
            0x07 => ("Power cell", $"+{amount * 60} ticks to the power timer, capped at 360"),
            0x08 => ("Extra life", $"+{amount} spare lives, capped at 6"),
            0x09 => ("Full restore", "Sets health to 150 and resets temporary boosts"),
            0x0A => ("Full boost", "Sets health and all three boosted abilities to 150"),
            0x0B => ("Vehicle shield reserve", "+1 shield charge, capped at 6"),
            0x0C => ("Special gadget", "Can always be collected"),
            >= 0x10 and <= 0x1F or 0x22 or 0x24 or 0x25 => (Gadget(kind - 0x10), $"+{amount} to its inventory count"),
            0x20 => ("Character gadget", $"+{amount}: {Gadget(8)} / {Gadget(12)} / {Gadget(10)}"),
            0x21 => ("Character gadget", $"+{amount}: {Gadget(9)} / {Gadget(13)} / {Gadget(11)}"),
            0x30 or 0x31 or >= 0x33 and <= 0x38 => (Secondary(kind - 0x30), $"+{amount} to its inventory count"),
            0x39 => ("Character secondary item", $"+{amount}: {Secondary(5)} / {Secondary(7)} / {Secondary(6)}"),
            0x50 => ("Clue", "Checks for available type 2 and 3 clue events"),
            0x51 => ("Clue", "Triggers a type 1 clue for this slot"),
            0x52 => ("Clue", "Triggers the next type 2 clue"),
            0x53 => ("Clue", "Triggers a random type 4 clue"),
            0x54 => ("Clue", "Triggers a random type 5 clue"),
            0x55 => ("Clue", $"Checks type 6 clue selector {amount - 0x82}"),
            0x56 => ("Clue", $"Triggers type 7 clue selector {amount}"),
            0x57 => ("Clue", "Triggers a type 1 clue marker"),
            0x58 => ("Clue", "Triggers a random type 0 clue"),
            0x59 => ("Clue", "Triggers the next type 0 clue"),
            _ => ($"Pickup (0x{kind:X2})", "No known built-in collection effect"),
        };
    }

    public static string Behaviour(MapPickup pickup) => pickup.Behaviour switch
    {
        0 => "Rests in place",
        1 => "Floats and spins",
        2 => "Deferred vehicle drop",
        3 => "Falls, then floats",
        _ => $"Behaviour 0x{pickup.Behaviour:X2}",
    };

    public static string SpawnStatus(MapPickup pickup) => pickup.Behaviour switch
    {
        2 => "Vehicle drop",
        _ => pickup.Enabled ? "Enabled by default" : "Inactive by default",
    };
}
