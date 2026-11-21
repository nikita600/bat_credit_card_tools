using BatTools.Formats.Clues;
using BatTools.Formats.Demos;
using BatTools.Formats.Enemies;
using BatTools.Formats.Levels;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;
using BatTools.Formats.Pictures;
using BatTools.Formats.Sound;
using BatTools.Formats.Text;
using BatTools.Formats.Textures;
using BatTools.Formats.Vehicles;
using BatTools.Formats.World;

namespace BatTools.App.Services;

/// <summary>
/// A type of asset shown as a root of the Assets tab. <paramref name="Matches"/> decides from the file name and the first
/// <see cref="AssetCatalogBuilder.HeaderSize"/> bytes of a disc file or MCD sub file (shorter for tiny files).
/// Formats without a magic number are recognised by name.
/// </summary>
public sealed record AssetKind(string Name, string Description, AssetKind.HeaderTest Matches)
{
    public delegate bool HeaderTest(string name, ReadOnlySpan<byte> header);
}

/// <summary>The asset types the Assets tab groups by, in display order. Add a format here once it has a reader.</summary>
public static class AssetKinds
{
    public static IReadOnlyList<AssetKind> All { get; } =
    [
        new("Textures", "Texture pages: FORM _GFX (B / T / C chunks)", (_, header) => TexturePageSet.IsTextureForm(header)),
        new("City textures", "Map tile pages FORM 0000: MTP pixels, MCL palettes and MBX tile bounds (*_TPAGE.MCD)",
            (_, header) => MapTilePage.IsTilePageForm(header)),
        new("Pictures", "LZNP pictures: loading screens, language banners, WARN / SOON",
            (_, header) => LoadPictures.IsPackedPicture(header)),
        new("Maps", "Batcomputer map pictures FORM ZOOM: 300 tiles of 32 x 32 pixels, 640 x 480",
            (_, header) => BatcomputerPictures.IsZoomForm(header)),
        new("Photos", "Batcomputer clue photographs FORM GFXC: 80 x 60 pixels, 256 colour palette",
            (_, header) => BatcomputerPictures.IsPhotoForm(header)),
        new("Models", "Models FORM MODL: M / O meshes, S skeletons, W skins, N animations (district archives, CLUE.MCD)",
            (_, header) => ModelForm.IsModelForm(header)),
        new("Sound banks", "Sound banks FORM SFX0: sound parameters and SPU ADPCM samples (FRONTEND.MCD, INGAME.MCD)",
            (_, header) => SoundBanks.IsSoundForm(header)),
        new("Text", "Localised text <LANG><kind> (ENG GER SPA ITA FRE AME JAP): zero-terminated strings of glyph numbers",
            LocalisedText.IsTextFile),
        new("Vehicles", "Vehicle table VCFG: 20 records of 32 bytes (INGAME.MCD)", (name, _) => VehicleTable.IsVehicleTableName(name)),
        new("Enemy types", "Enemy type file NMES: action tables and animations, 48 records of 210 bytes (INGAME.MCD)",
            (name, _) => EnemyTypeFile.IsEnemyTypeName(name)),
        new("Clues", "Clue / event records CLU1..3 of CLUE.MCD: events, groups, positions (20-byte records)",
            (name, _) => ClueFile.IsClueName(name)),
        new("Map pieces", "Map pieces FORM 0000 / MAP0: 64 x 64 cells of 512 units, header tables (*_CHUNK.MCD)",
            (_, header) => MapPiece.IsMapForm(header)),
        new("Levels", "Level descriptors LEVDATA.BND: FORM LEVL, one 340 byte record per level",
            (_, header) => LevelDescriptors.IsLevelForm(header)),
        new("World grids", "World grid CMAP: 128 x 128 cell words, which map piece lies where (district archives)",
            (name, _) => WorldGrid.IsWorldGridName(name)),
        new("Tint tables", "Piece colour table TINT: 32 colour factors {r, g, b, 0} (district archives)",
            (name, _) => TintTable.IsTintName(name)),
        new("Demos", "Attract mode recordings MISC/DEMOn.BIN: 256 entries of pad word and frame count",
            (name, _) => DemoRecording.IsDemoName(name)),
    ];
}
