using BatTools.Formats.Maps;

namespace BatTools.App.Services;

internal static class PickupDescription
{
    // OVL2 ApplyPickupToPlayer: the game can substitute a different kind at spawn.
    public static (string Name, string Effect) Describe(MapPickup pickup)
    {
        var amount = pickup.Amount;
        return pickup.Kind switch
        {
            0x00 => ("Health", $"Restores up to {(amount == 10 ? 20 : amount)} HP"),
            >= 0x01 and <= 0x03 => ($"Ability {pickup.Kind} upgrade", $"+{amount} to the base level, capped at 100"),
            >= 0x04 and <= 0x06 => ($"Ability {pickup.Kind - 3} boost", $"+{amount}% of the base level, capped at 150"),
            0x07 => ("Power cell", $"+{amount * 60} ticks to the power timer, capped at 360"),
            0x08 => ("Extra life", $"+{amount} spare lives, capped at 6"),
            0x09 => ("Full restore", "Sets health to 150 and resets temporary boosts"),
            0x0A => ("Full boost", "Sets health and all three boosted abilities to 150"),
            0x0B => ("Vehicle shield reserve", "+1 shield charge, capped at 6"),
            0x0C => ("Special gadget", "Can always be collected"),
            >= 0x10 and <= 0x1F or 0x22 or 0x24 or 0x25 => ($"Gadget slot {pickup.Kind - 0x10}", $"+{amount} to its inventory count"),
            0x20 => ("Character gadget", $"+{amount} to gadget slot 8, 12 or 10"),
            0x21 => ("Character gadget", $"+{amount} to gadget slot 9, 13 or 11"),
            0x30 or 0x31 or >= 0x33 and <= 0x38 => ($"Secondary item slot {pickup.Kind - 0x30}", $"+{amount} to its inventory count"),
            0x39 => ("Character secondary item", $"+{amount} to secondary slot 5, 7 or 6"),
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
            _ => ($"Pickup (0x{pickup.Kind:X2})", "No known built-in collection effect"),
        };
    }

    public static string SpawnStatus(MapPickup pickup) => pickup.Behaviour switch
    {
        2 => "Vehicle drop",
        _ => pickup.Enabled ? "Enabled by default" : "Inactive by default",
    };
}
