using BatTools.App.ViewModels;
using BatTools.Formats;
using BatTools.Formats.Containers;

namespace BatTools.App.Services;

/// <summary>
/// Builds the workspace tree from <see cref="IGameFiles"/>: disc folders and files, MCD sub files, FORM chunks.
/// Containers are recognised by extension (<c>.MCD</c>) or by the <c>FORM</c> magic.
/// </summary>
public static class WorkspaceTreeBuilder
{
    public static IReadOnlyList<TreeNodeViewModel> Build(IGameFiles files)
    {
        var root = new FolderBuilder("", "");
        foreach (var path in files.EnumeratePaths())
        {
            var parts = path.Split('/');
            var folder = root;
            for (var i = 0; i < parts.Length - 1; i++)
                folder = folder.GetOrAddFolder(parts[i]);
            folder.Files.Add(path);
        }
        return root.ToNodes(files);
    }

    private sealed class FolderBuilder(string name, string path)
    {
        public string Name { get; } = name;
        public string Path { get; } = path;
        public SortedDictionary<string, FolderBuilder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Files { get; } = [];

        public FolderBuilder GetOrAddFolder(string name)
        {
            if (!Folders.TryGetValue(name, out var folder))
                Folders[name] = folder = new FolderBuilder(name, Path.Length == 0 ? name : $"{Path}/{name}");
            return folder;
        }

        public IReadOnlyList<TreeNodeViewModel> ToNodes(IGameFiles files)
        {
            var nodes = new List<TreeNodeViewModel>();
            foreach (var folder in Folders.Values)
            {
                var children = folder.ToNodes(files);
                nodes.Add(new TreeNodeViewModel(folder.Name, folder.Path, NodeKind.Folder, children: () => children));
            }
            foreach (var path in Files.Order(StringComparer.OrdinalIgnoreCase))
                nodes.Add(DiscFile(files, path));
            return nodes;
        }
    }

    private static TreeNodeViewModel DiscFile(IGameFiles files, string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var length = files.GetLength(path);
        ReadOnlyMemory<byte> Read() => files.ReadAll(path);

        if (name.EndsWith(".MCD", StringComparison.OrdinalIgnoreCase))
            return new TreeNodeViewModel(name, path, NodeKind.McdArchive, length, content: Read,
                children: () => McdChildren(files, path));

        return new TreeNodeViewModel(name, path, NodeKind.File, length, content: Read, children: () =>
        {
            // Peek the magic only; whole files are read when a form is found.
            if (length < IffForm.HeaderSize || !IffForm.IsForm(files.ReadRange(path, 0, 4).Span))
                return [];
            return FormChildren(path, files.ReadAll(path));
        });
    }

    private static IReadOnlyList<TreeNodeViewModel> McdChildren(IGameFiles files, string mcdPath)
    {
        var mcdLength = files.GetLength(mcdPath);
        var directory = files.ReadRange(mcdPath, 0, McdArchive.SlotCount * McdArchive.EntrySize);
        var nodes = new List<TreeNodeViewModel>();
        foreach (var entry in McdArchive.ReadDirectory(directory.Span))
        {
            var path = $"{mcdPath}/{entry.Name}";
            var note = $"slot 0x{entry.Slot:X2}, sectors {entry.Sectors}, start sector 0x{entry.StartSector:X} (offset 0x{entry.Offset:X})";
            if (entry.Offset + entry.Length > mcdLength)
            {
                nodes.Add(TreeNodeViewModel.Error(path,
                    new InvalidDataException($"MCD slot 0x{entry.Slot:X2} '{entry.Name}' runs past the archive end ({note}).")));
                continue;
            }

            ReadOnlyMemory<byte>? cached = null;
            ReadOnlyMemory<byte> Read() => cached ??= files.ReadRange(mcdPath, entry.Offset, checked((int)entry.Length));

            nodes.Add(new TreeNodeViewModel(entry.Name, path, NodeKind.McdSubFile, entry.Length, note, Read, () =>
            {
                var bytes = Read();
                return IffForm.IsForm(bytes.Span) ? FormChildren(path, bytes) : [];
            }));
        }
        return nodes;
    }

    private static IReadOnlyList<TreeNodeViewModel> FormChildren(string parentPath, ReadOnlyMemory<byte> bytes)
    {
        var form = IffForm.Read(bytes.Span);
        var formLength = 8 + form.Size;
        var formPath = $"{parentPath}/FORM {form.SubType}";
        var chunks = new List<TreeNodeViewModel>();
        for (var i = 0; i < form.Chunks.Count; i++)
        {
            var chunk = form.Chunks[i];
            chunks.Add(new TreeNodeViewModel(
                chunk.Id,
                $"{formPath}/{chunk.Id} #{i}",
                NodeKind.IffChunk,
                chunk.Size,
                $"chunk #{i}, header at 0x{chunk.Offset:X}, data at 0x{chunk.DataOffset:X} (offsets inside the form; content shown without the header)",
                () => bytes.Slice(chunk.DataOffset, chunk.Size)));
        }
        return
        [
            new TreeNodeViewModel($"FORM {form.SubType}", formPath, NodeKind.IffForm, formLength,
                $"{form.Chunks.Count} chunks; padding after the form: {bytes.Length - formLength} bytes",
                () => bytes[..formLength], () => chunks),
        ];
    }
}
