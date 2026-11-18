using System.Text;
using BatTools.Formats.Levels;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>One entry of the level list.</summary>
public sealed record LevelItem(LevelRecord Record)
{
    public string Title => $"Level {Record.Level}";
    public string Detail => Record.MainFile == LevelRecord.NoFile ? "no map" : $"main file id {Record.MainFile}";
}

/// <summary>Viewer for <c>LEVDATA.BND</c>: the level list on the left, every field of the selected level record on the right.</summary>
public sealed partial class LevelViewerViewModel : ViewerViewModel
{
    public LevelViewerViewModel(TreeNodeViewModel node, LevelDescriptors descriptors)
    {
        Title = node.Path;
        Summary = $"Level descriptors · {descriptors.Levels.Count} records of {LevelRecord.Size} bytes";
        Levels = descriptors.Levels.Select(l => new LevelItem(l)).ToList();
        SelectedLevel = Levels.FirstOrDefault();
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<LevelItem> Levels { get; }

    [ObservableProperty]
    private LevelItem? _selectedLevel;

    [ObservableProperty]
    private string _details = "";

    partial void OnSelectedLevelChanged(LevelItem? value) => Details = value is null ? "" : Describe(value.Record);

    private static string FileId(uint id) => id == LevelRecord.NoFile ? "none (0xFFFF)" : id.ToString();

    private static string Describe(LevelRecord r)
    {
        var text = new StringBuilder();
        text.AppendLine($"Level {r.Level}  (chunk {r.ChunkId}, data at 0x{r.DataOffset:X})");
        text.AppendLine();
        text.AppendLine($"flags            0x{r.Flags:X2}  {FlagNames(r.Flags)}");
        text.AppendLine($"start cell       x {r.StartX}, z {r.StartZ}  (cells of 512 units)");
        text.AppendLine($"start yaw        {r.StartYaw}  (12-bit angle)");
        text.AppendLine($"tpage file       {FileId(r.TpageFile)}");
        text.AppendLine($"chunk files      {string.Join(", ", Enumerable.Range(0, LevelRecord.ChunkFileCount).Select(i => FileId(r.ChunkFile(i))))}");
        text.AppendLine($"main file        {FileId(r.MainFile)}");
        text.AppendLine($"max chunk / body 0x{r.MaxChunk:X} / 0x{r.MaxBody:X}");
        text.AppendLine($"objects / units  {r.Objects} / {r.Units}");
        text.AppendLine($"tpage contexts   {r.TpageContexts}");
        text.AppendLine($"textures         kind 1: {r.TexturesKind1}, kind 4: {r.TexturesKind4}, kind 3: {r.TexturesKind3}, kind 9: {r.TexturesKind9}");
        text.AppendLine($"music            0x{r.Music:X4}");
        text.AppendLine($"loading picture  A: {PictureNumber(r.LoadingA)}, B: {PictureNumber(r.LoadingB)}");
        text.AppendLine($"fog              near {r.FogNear}, far {r.FogFar}");
        text.AppendLine($"view             {r.View}");
        text.AppendLine();
        text.AppendLine("texture records (x, y, bits per pixel, kind; 0xFF = tile page context):");
        for (var i = 0; i < LevelRecord.TextureRecordCount; i++)
        {
            var t = r.TextureRecord(i);
            text.AppendLine(t.Type == 0
                ? $"  {i,2}: unused"
                : $"  {i,2}: x {t.X,4}, y {t.Y,4}, {t.Type} bpp, kind 0x{t.Kind:X}");
        }
        text.AppendLine();
        text.AppendLine("view table (angle, scale; the negative angle ends it):");
        foreach (var pair in r.ViewTable())
            text.AppendLine($"  {pair.Angle,5}, {pair.Scale}");
        return text.ToString();
    }

    private static string PictureNumber(ushort value) => value == 0xFFFF ? "default" : value.ToString();

    private static string FlagNames(uint flags)
    {
        var names = new List<string>();
        if ((flags & 0x01) != 0) names.Add("full load at start");
        if ((flags & 0x02) != 0) names.Add("passes 8 to the loader");
        if ((flags & 0x04) != 0) names.Add("objects set up per frame");
        if ((flags & 0x08) != 0) names.Add("horizon ring");
        if ((flags & 0x10) != 0) names.Add("sky tiles");
        if ((flags & 0x20) != 0) names.Add("backdrop sprites");
        if ((flags & 0x40) != 0) names.Add("yaw backdrop");
        if ((flags & 0x80) != 0) names.Add("sound state");
        return names.Count == 0 ? "" : $"({string.Join(", ", names)})";
    }
}
