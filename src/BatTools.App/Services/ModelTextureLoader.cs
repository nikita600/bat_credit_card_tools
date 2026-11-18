using BatTools.Formats;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Models;
using BatTools.Formats.Textures;
using BatTools.Rendering;

namespace BatTools.App.Services;

/// <summary>The sprites a model form uses for one texture set letter, and where they came from.</summary>
/// <param name="Set">Set letter as in the model (lower case).</param>
/// <param name="Source">Name of the <c>_GFX</c> sub file, null when none was found.</param>
/// <param name="Sprites">Decoded sprite table (index = uv index); empty when there is none.</param>
/// <param name="Needed">Largest uv index of the form's meshes of this set + 1.</param>
/// <param name="Note">What a reader of the viewer should know (not found, table too short, palettes missing).</param>
public sealed record ModelTextureSource(char Set, string? Source, IReadOnlyList<SpriteTexture?> Sprites, int Needed, string Note);

/// <summary>
/// Texture data for one model form: a source per set letter plus what the viewer takes from the user's EXE: the uv flags of the
/// render command table and the sine table for poses (null = not available).
/// </summary>
public sealed record ModelTextureSet(
    IReadOnlyDictionary<char, ModelTextureSource> Sets, IReadOnlyList<int>? UvFlags, string? ExeNote, SineTable? Sine = null)
{
    public bool HasAny => Sets.Values.Any(s => s.Sprites.Count > 0);
}

/// <summary>
/// Finds and decodes the textures of a <c>FORM MODL</c>. Texture sets are global inside an archive: the pages of a set are the
/// <c>_GFX</c> forms of the same MCD that hold chunks of that set letter. When several forms hold the set (the in-game
/// archive has one per character) the sub file whose name pairs with the model's (<c>MODL</c> / <c>TPGE</c>, <c>GR3M</c> /
/// <c>GR3T</c>) is preferred; otherwise the first whose table is long enough. The pairing is a <b>guess</b> from the names.
/// </summary>
public static class ModelTextureLoader
{
    /// <summary>Set letter of models without texture ("none").</summary>
    private const char NoSet = 'w';

    public static ModelTextureSet Load(
        IGameFiles files, string nodePath, ModelForm form, IReadOnlyList<int>? uvFlags, string? exeNote, SineTable? sine = null)
    {
        var none = new ModelTextureSet(new Dictionary<char, ModelTextureSource>(), uvFlags, exeNote, sine);
        var slash = nodePath.LastIndexOf('/');
        if (slash < 0)
            return none;
        var mcdPath = nodePath[..slash];
        var modelName = nodePath[(slash + 1)..];
        if (!mcdPath.EndsWith(".MCD", StringComparison.OrdinalIgnoreCase) || !files.Exists(mcdPath))
            return none;

        var length = files.GetLength(mcdPath);
        var forms = new List<(string Name, IReadOnlyList<TexturePage> Pages)>();
        foreach (var entry in McdArchive.ReadDirectory(files.ReadRange(mcdPath, 0, McdArchive.SlotCount * McdArchive.EntrySize).Span))
        {
            if (entry.Offset + entry.Length > length || !TexturePageSet.IsTextureForm(files.ReadRange(mcdPath, entry.Offset, AssetCatalogBuilder.HeaderSize).Span))
                continue;
            try
            {
                forms.Add((entry.Name, TexturePageSet.Read(files.ReadRange(mcdPath, entry.Offset, checked((int)entry.Length)).Span)));
            }
            catch (InvalidDataException)
            {
                // The Files tab shows the broken form; its textures are simply not offered.
            }
        }

        var sets = new Dictionary<char, ModelTextureSource>();
        foreach (var set in form.Meshes.Select(m => char.ToLowerInvariant(m.TextureSet)).Distinct())
        {
            if (set == NoSet)
                continue;
            sets[set] = Resolve(set, modelName, form, forms);
        }
        return new ModelTextureSet(sets, uvFlags, exeNote, sine);
    }

    /// <summary>Handler flags per command number that matter for uv corners (0 for all other handlers), from the user's EXE.</summary>
    public static int[] UvFlagsOf(ExeInfo exe) =>
        exe.Commands.Select(c => c.UsesUvFlags ? (int)c.HandlerFlags : 0).ToArray();

    /// <summary>Name of the texture sub file that belongs to a model sub file (guess from the names on the disc).</summary>
    public static string? PairedTextureName(string modelName)
    {
        if (modelName.Length != 4)
            return null;
        if (modelName is "MODL" or "MNME")
            return "TPGE";
        if (modelName.StartsWith("MOD", StringComparison.Ordinal) && char.IsDigit(modelName[3]))
            return "TPG" + modelName[3];
        if (modelName.StartsWith("NME", StringComparison.Ordinal) && char.IsDigit(modelName[3]))
            return "TPGE";
        return modelName[3] == 'M' ? modelName[..3] + "T" : null;
    }

    private static ModelTextureSource Resolve(char set, string modelName, ModelForm form,
        List<(string Name, IReadOnlyList<TexturePage> Pages)> forms)
    {
        var needed = ModelUv.MaxUvIndex(form.Meshes, set) + 1;
        var paired = PairedTextureName(modelName);
        var candidates = forms
            .Select(f => (f.Name, f.Pages, Table: ModelUv.BuildSpriteTable(f.Pages, set)))
            .Where(f => f.Table.Count > 0)
            .OrderByDescending(f => f.Name == paired)
            .ToList();
        if (candidates.Count == 0)
            return new ModelTextureSource(set, null, [], needed, $"set '{set}': no texture form with this set in this archive");

        var chosen = candidates.FirstOrDefault(c => c.Table.Count >= needed);
        var notes = new List<string>();
        if (chosen.Name is null)
        {
            chosen = candidates[0];
            notes.Add($"table has {chosen.Table.Count} records, the meshes use up to {needed}");
        }
        var missing = 0;
        var sprites = chosen.Table.Select(r => Decode(r, ref missing)).ToList();
        if (missing > 0)
            notes.Add($"{missing} sprites name a palette the CLUT does not have (palette 0 used)");
        var note = $"set '{set}': {chosen.Name}, {sprites.Count} sprites" + (notes.Count > 0 ? " · " + string.Join(" · ", notes) : "");
        return new ModelTextureSource(set, chosen.Name, sprites, needed, note);
    }

    /// <summary>One sprite record through its palette: 4 bpp pages use the palette the record names, 8 bpp pages their single CLUT.</summary>
    private static SpriteTexture? Decode(SpriteRef sprite, ref int missingPalettes)
    {
        var (page, bound) = sprite;
        if (page.Image is not { } image || bound.Width == 0 || bound.Height == 0)
            return null;
        var palettes = page.Clut?.Palettes;
        uint[] palette;
        if (palettes is null || palettes.Count == 0)
        {
            palette = TextureDecoder.GreyRamp(image.Depth);
        }
        else
        {
            var index = image.Depth == 8 ? 0 : bound.Palette;
            if (index >= palettes.Count)
            {
                missingPalettes++;
                index = 0;
            }
            palette = TextureDecoder.PaletteToArgb(palettes[index]);
        }

        var pixels = new uint[bound.Width * bound.Height];
        for (var y = 0; y < bound.Height; y++)
        for (var x = 0; x < bound.Width; x++)
        {
            int px = bound.X + x, py = bound.Y + y;
            if (px >= TextureImage.Width || py >= image.Height)
                continue; // outside the page: transparent
            var colour = image.GetIndex(px, py);
            pixels[y * bound.Width + x] = colour < palette.Length ? palette[colour] : 0;
        }
        return new SpriteTexture(bound.Width, bound.Height, pixels);
    }
}
