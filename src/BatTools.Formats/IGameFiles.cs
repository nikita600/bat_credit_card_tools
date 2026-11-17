namespace BatTools.Formats;

/// <summary>
/// Hides where game bytes come from: an extracted directory, a BIN/CUE image or an in-memory fixture.
/// Read only by design; edits are layered on top elsewhere.
/// Paths use '/' as the separator and have no leading slash (for example <c>GFX0/FRONTEND.MCD</c>).
/// </summary>
public interface IGameFiles
{
    IEnumerable<string> EnumeratePaths();
    bool Exists(string path);
    long GetLength(string path);
    ReadOnlyMemory<byte> ReadAll(string path);

    /// <summary>Reads up to <paramref name="count"/> bytes from <paramref name="offset"/>; shorter at the end of the file.</summary>
    ReadOnlyMemory<byte> ReadRange(string path, long offset, int count);
}
