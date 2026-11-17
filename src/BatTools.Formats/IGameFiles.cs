namespace BatTools.Formats;

/// <summary>
/// Hides where game bytes come from: an extracted directory, a BIN/CUE image or an in-memory fixture.
/// Read only by design; edits are layered on top elsewhere.
/// </summary>
public interface IGameFiles
{
    IEnumerable<string> EnumeratePaths();
    bool Exists(string path);
    ReadOnlyMemory<byte> ReadAll(string path);
}
