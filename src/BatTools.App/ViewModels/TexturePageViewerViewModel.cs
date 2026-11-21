using System.Collections.ObjectModel;
using BatTools.App.Services;
using BatTools.Formats.Maps;
using BatTools.Formats.Textures;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>Decoded pixels for the view: <c>0xAARRGGBB</c>, row-major.</summary>
public sealed record PixelImage(int Width, int Height, uint[] Pixels);

/// <summary>A rectangle drawn over the image, in image pixels.</summary>
public readonly record struct OverlayRect(int X, int Y, int Width, int Height);

/// <summary>How the page is coloured: one palette for the whole page, or each bound rectangle with its own palette.</summary>
public sealed record PaletteChoice(string Label, int? Palette)
{
    public override string ToString() => Label;
}

/// <summary>One line of the sprite list.</summary>
public sealed record SpriteItem(TextureRegion Region, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A page of the form for the page list.</summary>
public sealed record TexturePageItem(string Title, string Detail, TextureImage? Image,
    IReadOnlyList<ushort[]> Palettes, IReadOnlyList<SpriteItem> Sprites, string? TileArchive = null);

/// <summary>Viewer for indexed texture pages with their palettes and sprite rectangles.</summary>
public sealed partial class TexturePageViewerViewModel : ViewerViewModel
{
    public TexturePageViewerViewModel(TreeNodeViewModel node, IReadOnlyList<TexturePage> pages)
        : this(node.Path, $"FORM _GFX · {pages.Count} pages", pages.Select(Describe), isMap: false)
    {
    }

    public TexturePageViewerViewModel(string title, DistrictTilePages pages)
        : this(title, $"{pages.Pages.Count} map tile pages{pages.Note}", pages.Pages.Select(Describe), isMap: true)
    {
    }

    private TexturePageViewerViewModel(string title, string summary, IEnumerable<TexturePageItem> pages, bool isMap)
    {
        Title = title;
        Summary = summary;
        SpriteHeading = isMap ? "Tiles (MBX records)" : "Sprites (B records)";
        BoundsHeading = isMap ? "Show tile bounds" : "Show sprite bounds";
        foreach (var page in pages)
            Pages.Add(page);
        SelectedPage = Pages.FirstOrDefault();
    }

    public string Title { get; }
    public string Summary { get; }
    public string SpriteHeading { get; }
    public string BoundsHeading { get; }

    public ObservableCollection<TexturePageItem> Pages { get; } = [];
    public ObservableCollection<PaletteChoice> PaletteChoices { get; } = [];
    public ObservableCollection<SpriteItem> Sprites { get; } = [];
    public static IReadOnlyList<int> Zooms { get; } = [1, 2, 3, 4, 6, 8];

    [ObservableProperty]
    private TexturePageItem? _selectedPage;

    [ObservableProperty]
    private PaletteChoice? _selectedPalette;

    [ObservableProperty]
    private SpriteItem? _selectedSprite;

    [ObservableProperty]
    private int _zoom = 2;

    [ObservableProperty]
    private bool _showBounds = true;

    [ObservableProperty]
    private PixelImage? _image;

    [ObservableProperty]
    private IReadOnlyList<OverlayRect> _boundRects = [];

    [ObservableProperty]
    private OverlayRect? _highlight;

    /// <summary>The palette in use as a 16-colour-wide strip.</summary>
    [ObservableProperty]
    private PixelImage? _paletteImage;

    [ObservableProperty]
    private string _pageInfo = "";

    partial void OnSelectedPageChanged(TexturePageItem? value)
    {
        PaletteChoices.Clear();
        Sprites.Clear();
        SelectedSprite = null;
        var page = value;
        if (page is null)
        {
            BoundRects = [];
            SelectedPalette = null;
            Render();
            return;
        }

        var paletteCount = page.Palettes.Count;
        if (page.Sprites.Count > 0 && paletteCount > 0 && (page.TileArchive is null || page.Image?.Depth == 4))
            PaletteChoices.Add(new PaletteChoice(page.TileArchive is null ? "Own palette per sprite (B)" : "Own palette per tile (MBX)", null));
        for (var i = 0; i < paletteCount; i++)
            PaletteChoices.Add(new PaletteChoice($"Palette {i}", i));
        if (paletteCount == 0)
            PaletteChoices.Add(new PaletteChoice("No CLUT: grey ramp", -1));

        foreach (var sprite in page.Sprites)
            Sprites.Add(sprite);
        BoundRects = page.Sprites.Select(s => RectOf(s.Region)).ToArray();

        if (SelectedPalette == PaletteChoices[0])
            Render();
        else
            SelectedPalette = PaletteChoices[0];
    }

    partial void OnSelectedPaletteChanged(PaletteChoice? value) => Render();

    partial void OnSelectedSpriteChanged(SpriteItem? value) =>
        Highlight = value is { Region: var region } ? RectOf(region) : null;

    private static OverlayRect RectOf(TextureRegion region) => new(region.X, region.Y, region.Width, region.Height);

    private void Render()
    {
        var page = SelectedPage;
        if (page?.Image is not { } image)
        {
            Image = null;
            PaletteImage = null;
            PageInfo = page is null ? "" : $"{page.Title} has no T chunk: nothing to draw.";
            return;
        }

        var palettes = page.Palettes.Select(p => page.TileArchive is null
            ? TextureDecoder.PaletteToArgb(p) : MapTilePage.PaletteToArgb(image.Depth, p)).ToList();
        var fallback = palettes.Count > 0 ? palettes[0] : TextureDecoder.GreyRamp(image.Depth);
        var info = $"{TextureImage.Width}x{image.Height}, {image.Depth} bpp";

        uint[] pixels;
        if (SelectedPalette is { Palette: null } && page.Sprites.Count > 0)
        {
            pixels = TextureDecoder.DecodeRegions(image, palettes, fallback, page.Sprites.Select(s => s.Region), out var missing);
            PaletteImage = PaletteStrip(fallback);
            info += page.TileArchive is null ? " · outside the sprites: palette 0" : " · outside the tiles: palette 0";
            if (missing > 0)
                info += $" · {missing} sprites name a palette the CLUT does not have (left in palette 0)";
        }
        else
        {
            var palette = SelectedPalette?.Palette is >= 0 and var p && p < palettes.Count ? palettes[p] : fallback;
            pixels = TextureDecoder.Decode(image, palette);
            PaletteImage = PaletteStrip(palette);
        }
        if (palettes.Count > 0)
            info += page.TileArchive is not null && image.Depth == 4 ? " · transparent = raw colour 001F" : " · transparent = index 0";
        if (!string.IsNullOrEmpty(page.TileArchive))
            info += $" · {page.TileArchive}";
        PageInfo = info;
        Image = new PixelImage(TextureImage.Width, image.Height, pixels);
    }

    private static PixelImage PaletteStrip(uint[] palette)
    {
        const int width = 16;
        var pixels = new uint[(palette.Length + width - 1) / width * width];
        palette.CopyTo(pixels, 0);
        return new PixelImage(width, pixels.Length / width, pixels);
    }

    private static TexturePageItem Describe(TexturePage page)
    {
        var parts = new List<string> { $"{page.Depth} bpp" };
        parts.Add(page.Image is { } image ? $"{TextureImage.Width}x{image.Height}" : "no T");
        parts.Add(page.Clut is { } clut ? $"{clut.Palettes.Count} pal" : "no C");
        parts.Add(page.Bounds is { } bounds ? $"{bounds.Count} sprites" : "no B");
        var sprites = page.Bounds?.Select((b, i) => DescribeSprite(i, new TextureRegion(b.X, b.Y, b.Width, b.Height, b.Palette),
            b.Unused != 0 ? $"  byte5 0x{b.Unused:X2}" : "")).ToArray() ?? [];
        return new TexturePageItem($"page {page.Key}", string.Join(" · ", parts), page.Image, page.Clut?.Palettes ?? [], sprites);
    }

    private static TexturePageItem Describe(NamedMapTilePage entry)
    {
        var page = entry.Page;
        var sprites = page.Records.Select((record, i) => DescribeSprite(i, record.Region with { Palette = page.Depth == 8 ? 0 : record.Palette },
            record.U0 > record.U1 || record.V0 > record.V2 ? "  mirrored" : "")).ToArray();
        return new TexturePageItem($"Page {entry.Name}", $"{page.Depth} bpp · {page.Palettes.Count} pal · {sprites.Length} tiles",
            page.Image, page.Palettes, sprites, entry.Archive);
    }

    private static SpriteItem DescribeSprite(int index, TextureRegion region, string extra) =>
        new(region, $"#{index,-3} x {region.X,3} y {region.Y,3}  {region.Width,3}x{region.Height,-3} pal {region.Palette}{extra}");
}
