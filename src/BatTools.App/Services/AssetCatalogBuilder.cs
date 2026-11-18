using BatTools.App.ViewModels;
using BatTools.Formats;
using BatTools.Formats.Containers;

namespace BatTools.App.Services;

/// <summary>
/// Builds the Assets tab: one root per <see cref="AssetKind"/>, with every disc file and MCD sub file of that kind below it.
/// Only headers are read while scanning; content is read when a node is selected.
/// </summary>
public static class AssetCatalogBuilder
{
    public const int HeaderSize = 16;

    public static IReadOnlyList<TreeNodeViewModel> Build(IGameFiles files, IReadOnlyList<AssetKind> kinds)
    {
        var found = kinds.ToDictionary(k => k, _ => new List<TreeNodeViewModel>());
        foreach (var candidate in EnumerateCandidates(files))
        {
            var header = candidate.ReadHeader();
            foreach (var kind in kinds)
                if (kind.Matches(candidate.Node.Name, header.Span))
                    found[kind].Add(candidate.Node);
        }

        return kinds.Select(kind =>
        {
            var children = found[kind];
            var path = $"Assets/{kind.Name}";
            return new TreeNodeViewModel(kind.Name, path, NodeKind.AssetGroup, note: kind.Description,
                location: $"{children.Count}", children: () => children);
        }).ToList();
    }

    private sealed record Candidate(TreeNodeViewModel Node, Func<ReadOnlyMemory<byte>> ReadHeader);

    private static IEnumerable<Candidate> EnumerateCandidates(IGameFiles files)
    {
        foreach (var path in files.EnumeratePaths().Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = path[(path.LastIndexOf('/') + 1)..];
            var length = files.GetLength(path);
            if (!name.EndsWith(".MCD", StringComparison.OrdinalIgnoreCase))
            {
                var node = new TreeNodeViewModel(name, path, NodeKind.File, length, location: ParentFolder(path),
                    content: () => files.ReadAll(path));
                yield return new Candidate(node, () => files.ReadRange(path, 0, HeaderSize));
                continue;
            }

            IReadOnlyList<McdEntry> entries;
            try
            {
                entries = McdArchive.ReadDirectory(files.ReadRange(path, 0, McdArchive.SlotCount * McdArchive.EntrySize).Span);
            }
            catch (InvalidDataException)
            {
                continue; // The Files tab shows the error under the archive.
            }
            foreach (var entry in entries.OrderBy(e => e.StartSector))
            {
                if (entry.Offset + entry.Length > length)
                    continue;
                var subPath = $"{path}/{entry.Name}";
                ReadOnlyMemory<byte>? cached = null;
                var node = new TreeNodeViewModel(entry.Name, subPath, NodeKind.McdSubFile, entry.Length,
                    $"slot 0x{entry.Slot:X2}, sectors {entry.Sectors}, start sector 0x{entry.StartSector:X} (offset 0x{entry.Offset:X})",
                    () => cached ??= files.ReadRange(path, entry.Offset, checked((int)entry.Length)),
                    location: name);
                yield return new Candidate(node, () => files.ReadRange(path, entry.Offset, HeaderSize));
            }
        }
    }

    private static string ParentFolder(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }
}
