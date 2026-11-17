using System.Collections.ObjectModel;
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
public sealed record SpriteItem(int Index, TextureBound Bound, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A page of the form for the page list.</summary>
public sealed record TexturePageItem(TexturePage Page, string Title, string Detail);

/// <summary>Viewer for <c>FORM _GFX</c>: texture pages with their palettes and bound rectangles.</summary>
public sealed partial class TexturePageViewerViewModel : ViewerViewModel
{
    private const string SpritePalettesLabel = "Own palette per sprite (B)";

    public TexturePageViewerViewModel(TreeNodeViewModel node, IReadOnlyList<TexturePage> pages)
    {
        Title = node.Path;
        Summary = $"FORM _GFX · {pages.Count} pages";
        foreach (var page in pages)
            Pages.Add(new TexturePageItem(page, $"page {page.Key}", Describe(page)));
        SelectedPage = Pages.FirstOrDefault();
    }

    public string Title { get; }
    public string Summary { get; }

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
        var page = value?.Page;
        if (page is null)
        {
            SelectedPalette = null;
            Render();
            return;
        }

        var paletteCount = page.Clut?.Palettes.Count ?? 0;
        if (page.Bounds is { Count: > 0 } && paletteCount > 0)
            PaletteChoices.Add(new PaletteChoice(SpritePalettesLabel, null));
        for (var i = 0; i < paletteCount; i++)
            PaletteChoices.Add(new PaletteChoice($"Palette {i}", i));
        if (paletteCount == 0)
            PaletteChoices.Add(new PaletteChoice("No CLUT: grey ramp", -1));

        if (page.Bounds is { } bounds)
            for (var i = 0; i < bounds.Count; i++)
            {
                var b = bounds[i];
                var extra = b.Unused != 0 ? $"  byte5 0x{b.Unused:X2}" : "";
                Sprites.Add(new SpriteItem(i, b, $"#{i,-3} x {b.X,3} y {b.Y,3}  {b.Width,3}x{b.Height,-3} pal {b.Palette}{extra}"));
            }
        BoundRects = page.Bounds?.Select(b => new OverlayRect(b.X, b.Y, b.Width, b.Height)).ToList() ?? [];

        if (SelectedPalette == PaletteChoices[0])
            Render();
        else
            SelectedPalette = PaletteChoices[0];
    }

    partial void OnSelectedPaletteChanged(PaletteChoice? value) => Render();

    partial void OnSelectedSpriteChanged(SpriteItem? value) =>
        Highlight = value is { Bound: var b } ? new OverlayRect(b.X, b.Y, b.Width, b.Height) : null;

    private void Render()
    {
        var page = SelectedPage?.Page;
        if (page?.Image is not { } image)
        {
            Image = null;
            PaletteImage = null;
            PageInfo = page is null ? "" : $"page {page.Key} has no T chunk: nothing to draw.";
            return;
        }

        var palettes = page.Clut?.Palettes.Select(p => TextureDecoder.PaletteToArgb(p)).ToList() ?? [];
        var fallback = palettes.Count > 0 ? palettes[0] : TextureDecoder.GreyRamp(image.Depth);
        var info = $"{TextureImage.Width}x{image.Height}, {image.Depth} bpp";

        uint[] pixels;
        if (SelectedPalette is { Palette: null } && page.Bounds is { } bounds)
        {
            pixels = TextureDecoder.DecodeSprites(image, palettes, fallback, bounds, out var missing);
            PaletteImage = PaletteStrip(fallback);
            info += " · outside the sprites: palette 0";
            if (missing > 0)
                info += $" · {missing} sprites name a palette the CLUT does not have (left in palette 0)";
        }
        else
        {
            var palette = SelectedPalette?.Palette is >= 0 and var p && p < palettes.Count ? palettes[p] : fallback;
            pixels = TextureDecoder.Decode(image, palette);
            PaletteImage = PaletteStrip(palette);
        }
        if (page.Clut is { } clut && clut.Palettes.Count > 0)
            info += " · transparent = colour 0000";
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

    private static string Describe(TexturePage page)
    {
        var parts = new List<string> { $"{page.Depth} bpp" };
        parts.Add(page.Image is { } image ? $"{TextureImage.Width}x{image.Height}" : "no T");
        parts.Add(page.Clut is { } clut ? $"{clut.Palettes.Count} pal" : "no C");
        parts.Add(page.Bounds is { } bounds ? $"{bounds.Count} sprites" : "no B");
        return string.Join(" · ", parts);
    }
}
