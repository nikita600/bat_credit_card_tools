using BatTools.Formats.Sound;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>One entry of the bank list.</summary>
public sealed record SoundBankItem(SoundBank Bank)
{
    public string Title => Bank.ChunkId;
    public string Detail => $"sounds {Bank.FirstSound}..{Bank.FirstSound + Bank.Entries.Count - 1} · {Bank.SampleSize} bytes of samples";
}

/// <summary>Viewer for <c>FORM SFX0</c>: banks on the left, the parameter table of the selected bank on the right (no playback yet).</summary>
public sealed partial class SoundBankViewerViewModel : ViewerViewModel
{
    public const string Header =
        "snd  prio len  offset   flags vol   pitch  ar   aMode dr   sr   sMode sl rr   rMode";

    public SoundBankViewerViewModel(TreeNodeViewModel node, SoundBanks banks, int formSize)
    {
        Title = node.Path;
        Summary = $"Sound banks · {banks.Banks.Count} chunks · {banks.Banks.Sum(b => b.Entries.Count)} sounds · {formSize} bytes " +
                  "(SPU ADPCM samples, playback is not implemented yet)";
        Banks = banks.Banks.Select(b => new SoundBankItem(b)).ToList();
        SelectedBank = Banks.FirstOrDefault();
    }

    public string Title { get; }
    public string Summary { get; }
    public string ColumnHeader => Header;
    public IReadOnlyList<SoundBankItem> Banks { get; }

    [ObservableProperty]
    private SoundBankItem? _selectedBank;

    [ObservableProperty]
    private IReadOnlyList<string> _rows = [];

    partial void OnSelectedBankChanged(SoundBankItem? value) =>
        Rows = value is null ? [] : value.Bank.Entries.Select(Format).ToList();

    private static string Format(SoundEntry e) =>
        $"{e.Number,-4} {e.Priority,4} {e.Length,4} {e.SampleOffset,8} {e.Flags,5} {e.Volume,5} {e.Pitch,6} {e.AttackRate,4} " +
        $"{e.AttackMode,5} {e.DecayRate,4} {e.SustainRate,4} {e.SustainMode,5} {e.SustainLevel,2} {e.ReleaseRate,4} {e.ReleaseMode,5}";
}
