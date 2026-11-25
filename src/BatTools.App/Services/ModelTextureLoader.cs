using BatTools.Formats;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Models;
using BatTools.Formats.Textures;
using BatTools.Rendering;

namespace BatTools.App.Services;

/// <summary>A texture form found on the disc: the archive path, the sub file name and its pages.</summary>
public sealed record TextureFormEntry(string Archive, string Name, IReadOnlyList<TexturePage> Pages);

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
        IGameFiles files, string nodePath, ModelForm form, IReadOnlyList<int>? uvFlags, string? exeNote, SineTable? sine = null,
        Func<IReadOnlyList<TextureFormEntry>>? allForms = null)
    {
        var none = new ModelTextureSet(new Dictionary<char, ModelTextureSource>(), uvFlags, exeNote, sine);
        var slash = nodePath.LastIndexOf('/');
        if (slash < 0)
            return none;
        var mcdPath = nodePath[..slash];
        var modelName = nodePath[(slash + 1)..];
        if (!mcdPath.EndsWith(".MCD", StringComparison.OrdinalIgnoreCase) || !files.Exists(mcdPath))
            return none;

        var forms = ScanArchive(files, mcdPath);

        var sets = new Dictionary<char, ModelTextureSource>();
        foreach (var set in form.Meshes.Select(m => char.ToLowerInvariant(m.TextureSet)).Distinct())
        {
            if (set == NoSet)
                continue;
            sets[set] = Resolve(set, modelName, form, forms, mcdPath, allForms);
        }
        return new ModelTextureSet(sets, uvFlags, exeNote, sine);
    }

    /// <summary>The texture forms of one MCD (forms that do not parse are left out; the Files tab shows them as errors).</summary>
    public static List<TextureFormEntry> ScanArchive(IGameFiles files, string mcdPath)
    {
        var forms = new List<TextureFormEntry>();
        var length = files.GetLength(mcdPath);
        IReadOnlyList<McdEntry> entries;
        try
        {
            entries = McdArchive.ReadDirectory(files.ReadRange(mcdPath, 0, McdArchive.SlotCount * McdArchive.EntrySize).Span);
        }
        catch (InvalidDataException)
        {
            return forms;
        }
        foreach (var entry in entries)
        {
            if (entry.Offset + entry.Length > length || !TexturePageSet.IsTextureForm(files.ReadRange(mcdPath, entry.Offset, AssetCatalogBuilder.HeaderSize).Span))
                continue;
            try
            {
                forms.Add(new TextureFormEntry(mcdPath, entry.Name, TexturePageSet.Read(files.ReadRange(mcdPath, entry.Offset, checked((int)entry.Length)).Span)));
            }
            catch (InvalidDataException)
            {
            }
        }
        return forms;
    }

    /// <summary>Every texture form of every MCD on the disc (about 36), for sets that have no pages in the model's own archive.</summary>
    public static IReadOnlyList<TextureFormEntry> ScanDisc(IGameFiles files) =>
        files.EnumeratePaths()
            .Where(p => p.EndsWith(".MCD", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .SelectMany(p => ScanArchive(files, p))
            .ToList();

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

    private static ModelTextureSource Resolve(
        char set, string modelName, ModelForm form, List<TextureFormEntry> forms, string mcdPath, Func<IReadOnlyList<TextureFormEntry>>? allForms)
    {
        var needed = ModelUv.MaxUvIndex(form.Meshes, set) + 1;
        var own = forms.Select(f => new TableCandidate(f.Name, ModelUv.BuildSpriteTable(f.Pages, set))).ToList();
        var notes = new List<string>();
        var chosen = ModelUv.ChooseTable(own, needed, PairedTextureName(modelName));
        var where = chosen?.Name;

        if (chosen is null && allForms is not null)
        {
            // No page of this set in the model's archive (the clue models, the pickup models): look on the whole disc. A table whose
            // record count equals the largest uv index + 1 is the best evidence there is; a longer one is a guess.
            var elsewhere = allForms().Where(f => !string.Equals(f.Archive, mcdPath, StringComparison.OrdinalIgnoreCase))
                .Select(f => new TableCandidate($"{f.Archive}/{f.Name}", ModelUv.BuildSpriteTable(f.Pages, set))).ToList();
            chosen = ModelUv.ChooseTable(elsewhere, needed, preferExact: true, allowTooShort: false);
            if (chosen is not null)
            {
                where = chosen.Name;
                notes.Add(chosen.Table.Count == needed
                    ? "another archive: the record count equals the largest uv index + 1"
                    : $"another archive, a guess: first form with enough records ({chosen.Table.Count} >= {needed})");
            }
        }
        if (chosen is null)
            return new ModelTextureSource(set, null, [], needed, $"set '{set}': no texture form with this set on the disc that is long enough");

        if (chosen.Table.Count < needed)
            notes.Add($"table has {chosen.Table.Count} records, the meshes use up to {needed}");
        var missing = 0;
        var sprites = chosen.Table.Select(r => Decode(r, ref missing)).ToList();
        if (missing > 0)
            notes.Add($"{missing} sprites name a palette the CLUT does not have (palette 0 used)");
        var note = $"set '{set}': {where}, {sprites.Count} sprites" + (notes.Count > 0 ? " · " + string.Join(" · ", notes) : "");
        return new ModelTextureSource(set, where, sprites, needed, note);
    }

    /// <summary>One sprite record through its palette: 4 bpp pages use the palette the record names, 8 bpp pages their single CLUT.</summary>
    internal static SpriteTexture? Decode(SpriteRef sprite, ref int missingPalettes)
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
