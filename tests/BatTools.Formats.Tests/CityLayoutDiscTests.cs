using BatTools.Formats.Containers;
using BatTools.Formats.Maps;
using BatTools.Formats.World;
using Xunit;

namespace BatTools.Formats.Tests;

/// <summary>
/// Opt-in (<c>BAT_DISC_DIR</c> = extracted disc folder): the exterior grid <c>CMAP</c> of <c>E1</c> finds its pieces in the six chunk files
/// by the group table, and neighbouring pieces meet at their edges with the orientation the city viewer uses (columns grow with x,
/// rows grow with z; the vertex x / z of a piece are relative to its middle).
/// </summary>
public class CityLayoutDiscTests
{
    private const int Edge = 16000;

    [Fact]
    public void ExteriorPiecesAreFoundAndMeetAtTheirEdges()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var e1 = File.ReadAllBytes(Path.Combine(root, "SECT1", "E1.MCD"));
        var cmap = McdArchive.ReadDirectory(e1).First(e => e.Name == WorldGrid.FileName);
        var grid = WorldGrid.Read(e1.AsSpan((int)cmap.Offset, (int)cmap.Length));

        var chunks = ChunkGroups.ExteriorFiles.Select(n => File.ReadAllBytes(Path.Combine(root, "SECT1", n))).ToArray();
        var directories = chunks.Select(c => McdArchive.ReadDirectory(c).ToDictionary(e => e.Name)).ToArray();
        var pieces = new Dictionary<int, MapPiece?>();
        MapPiece? Piece(int tileId)
        {
            if (pieces.TryGetValue(tileId, out var known))
                return known;
            var file = ChunkGroups.FileIndex(tileId >> 8);
            MapPiece? piece = null;
            if (file >= 0 && directories[file].TryGetValue(WorldGrid.PieceName(tileId), out var entry))
                piece = MapPiece.Read(chunks[file].AsSpan((int)entry.Offset, (int)entry.Length));
            return pieces[tileId] = piece;
        }

        var placed = grid.Pieces().ToList();
        var distinct = placed.Select(p => p.TileId).Distinct().ToList();
        var missing = distinct.Count(id => Piece(id) is null);
        Assert.Equal(445, distinct.Count);
        Assert.Equal(10, missing); // the research document: all but 10 distinct (group, piece) pairs find their sub file

        var lookup = placed.ToDictionary(p => (p.Column, p.Row));
        int east = 0, eastMeet = 0, south = 0, southMeet = 0;
        foreach (var a in placed)
        {
            if (Piece(a.TileId) is not { } pa)
                continue;
            if (lookup.TryGetValue((a.Column + 1, a.Row), out var e) && Piece(e.TileId) is { } pe)
            {
                var left = pa.MeshVertices.Where(v => v.X >= Edge).Select(v => (v.Y, v.Z)).ToHashSet();
                var right = pe.MeshVertices.Where(v => v.X <= -Edge).Select(v => (v.Y, v.Z)).ToHashSet();
                if (left.Count > 0 && right.Count > 0)
                {
                    east++;
                    if (left.Overlaps(right))
                        eastMeet++;
                }
            }
            if (lookup.TryGetValue((a.Column, a.Row + 1), out var s) && Piece(s.TileId) is { } ps)
            {
                var top = pa.MeshVertices.Where(v => v.Z >= Edge).Select(v => (v.Y, v.X)).ToHashSet();
                var bottom = ps.MeshVertices.Where(v => v.Z <= -Edge).Select(v => (v.Y, v.X)).ToHashSet();
                if (top.Count > 0 && bottom.Count > 0)
                {
                    south++;
                    if (top.Overlaps(bottom))
                        southMeet++;
                }
            }
        }
        // Most neighbours share an edge vertex (measured: 559 of 753 east pairs and 578 of 765 south pairs).
        Assert.True(east > 500 && eastMeet > east * 0.6, $"east: {eastMeet} of {east} neighbour pairs share an edge vertex");
        Assert.True(south > 500 && southMeet > south * 0.6, $"south: {southMeet} of {south} neighbour pairs share an edge vertex");
    }
}
