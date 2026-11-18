using System.Text;
using BatTools.Formats.Enemies;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>One entry of the type list.</summary>
public sealed record EnemyTypeItem(EnemyTypeRecord Record)
{
    public string Title => $"Type {Record.Index}";
    public string Detail => $"tint {Convert.ToHexString(Record.Tint)}";
}

/// <summary>Viewer for <c>NMES</c>: type list on the left, tint, weighted action tables and animation slots of the selected type.</summary>
public sealed partial class EnemyTypeViewerViewModel : ViewerViewModel
{
    public EnemyTypeViewerViewModel(TreeNodeViewModel node, EnemyTypeFile file)
    {
        Title = node.Path;
        Summary = $"Enemy types · {file.Records.Count} records of {EnemyTypeFile.RecordSize} bytes (the game fills 0..46)";
        Types = file.Records.Select(r => new EnemyTypeItem(r)).ToList();
        SelectedType = Types[0];
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<EnemyTypeItem> Types { get; }

    [ObservableProperty]
    private EnemyTypeItem? _selectedType;

    [ObservableProperty]
    private string _details = "";

    partial void OnSelectedTypeChanged(EnemyTypeItem? value) => Details = value is null ? "" : Describe(value.Record);

    private static string Describe(EnemyTypeRecord record)
    {
        var text = new StringBuilder();
        text.AppendLine($"Type {record.Index}   tint {Convert.ToHexString(record.Tint)} (guess)");
        text.AppendLine();
        text.AppendLine("Weighted action tables: action until cumulative limit (probability out of 255)");
        foreach (var table in EnemyTypeFile.Tables)
        {
            text.Append($"  table 0x{table.Id:X2} (+0x{table.Offset:X2}):");
            var previous = 0;
            foreach (var choice in record.Choices(table))
            {
                if (choice.Limit <= previous)
                    break; // unused pair ({255, 0}) or end of the real pairs
                text.Append($" {choice.Action} until {choice.Limit} ({choice.Limit - previous}/255);");
                previous = choice.Limit;
                if (previous == 255)
                    break;
            }
            text.AppendLine();
        }
        text.AppendLine();
        text.AppendLine("Animation by action slot (-1 = overlay default):");
        for (var slot = 0; slot < EnemyTypeRecord.AnimationCount; slot++)
            text.AppendLine($"  slot {slot,2}: {record.Animation(slot)}");
        return text.ToString();
    }
}
