using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;
using Xunit;

namespace BatTools.Formats.Tests;

public class MapPieceTests
{
    private const int CellsAt = 0x84;
    private const int EnemiesAt = CellsAt + MapPiece.CellTableSize;
    private const int PickupsAt = EnemiesAt + 7 * 36;

    /// <summary>A synthetic MAP0 payload: the 0x84 byte header and the cell table right behind it.</summary>
    private static byte[] Payload(Action<Span<byte>>? fillHeader = null, Action<Span<byte>>? fillCells = null)
    {
        var payload = new byte[CellsAt + MapPiece.CellTableSize];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 0x84);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x10), CellsAt);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0x50), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0x52), 64);
        fillHeader?.Invoke(payload.AsSpan(0, CellsAt));
        fillCells?.Invoke(payload.AsSpan(CellsAt));
        return payload;
    }

    private static byte[] Form(string subType, string chunkId, byte[] payload)
    {
        var body = new List<byte>(Encoding.ASCII.GetBytes(subType));
        body.AddRange(Encoding.ASCII.GetBytes(chunkId));
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, payload.Length);
        body.AddRange(size);
        body.AddRange(payload);
        var file = new List<byte>(Encoding.ASCII.GetBytes("FORM"));
        var total = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(total, body.Count);
        file.AddRange(total);
        file.AddRange(body);
        return file.ToArray();
    }

    private static byte[] Synthetic()
    {
        var payload = Payload(
            h =>
            {
                BinaryPrimitives.WriteUInt16LittleEndian(h[0x58..], 7); // enemies
                BinaryPrimitives.WriteUInt16LittleEndian(h[0x5A..], 1); // pickups
                BinaryPrimitives.WriteUInt32LittleEndian(h[0x24..], EnemiesAt - 0x84);
                BinaryPrimitives.WriteUInt32LittleEndian(h[0x28..], PickupsAt - 0x84);
                BinaryPrimitives.WriteUInt16LittleEndian(h[0x6C..], 0x8003); // key: 4-bit, page 3
                BinaryPrimitives.WriteUInt16LittleEndian(h[0x6E..], 12);
                for (var i = 1; i < 6; i++)
                    BinaryPrimitives.WriteUInt16LittleEndian(h[(0x6C + i * 4)..], 0xFFFF);
            },
            c =>
            {
                // Cell (column 5, row 2): camera 0x40, zone 9, kind 0x20, floor 4, ceiling 8, script zone 3.
                var cell = c.Slice((2 * 64 + 5) * 8, 8);
                cell[0] = 0x40;
                cell[1] = 9;
                cell[3] = 0x20;
                cell[4] = 4;
                cell[5] = 8;
                cell[6] = 0x3F;
                cell[7] = 3;
                c[(2 * 64 + 6) * 8 + 5] = 80;
            });
        Array.Resize(ref payload, PickupsAt + 20);
        var enemy = payload.AsSpan(EnemiesAt + 6 * 36, 36);
        BinaryPrimitives.WriteInt16LittleEndian(enemy[4..], 5 * 512 + 20);
        BinaryPrimitives.WriteInt16LittleEndian(enemy[6..], 2 * 512 + 30);
        enemy[9] = 0x7F;
        enemy[0x14] = 37;
        enemy[0x16] = 4;
        enemy[0x1A] = 12;
        var pickup = payload.AsSpan(PickupsAt, 20);
        BinaryPrimitives.WriteUInt16LittleEndian(pickup[4..], 6 * 512 + 21);
        BinaryPrimitives.WriteUInt16LittleEndian(pickup[6..], 2 * 512 + 31);
        pickup[0x0A] = 0x80;
        pickup[0x0B] = 0x40;
        pickup[0x0F] = 7;
        pickup[0x10] = 101;
        pickup[0x12] = 3;
        return Form("0000", "MAP0", payload);
    }

    [Fact]
    public void ReadsCellsByColumnAndRow()
    {
        var cell = MapPiece.Read(Synthetic()).Cell(5, 2);

        Assert.Equal((0x40, 9, 0x20, 4, 8, 0x3F, 3), (cell.Camera, cell.Zone, cell.Kind, cell.Floor, cell.Ceiling, cell.Unknown6, cell.ScriptZone));
    }

    [Fact]
    public void ReadsCountsAndTextureKeys()
    {
        var piece = MapPiece.Read(Synthetic());

        Assert.Equal(7, piece.Enemies);
        Assert.Equal(new MapTextureKey(0x8003, 12), piece.TextureKeys[0]);
        Assert.True(piece.TextureKeys[0].Is4Bit);
        Assert.Equal(3, piece.TextureKeys[0].PageNumber);
        Assert.False(piece.TextureKeys[1].IsUsed);
    }

    [Fact]
    public void PlacesObjectsAtTheirSnappedCeilingAndLiftsAtTheirStartHeight()
    {
        const int objectsAt = CellsAt + MapPiece.CellTableSize;
        const int liftsAt = objectsAt + 28;
        var payload = Payload(h =>
        {
            BinaryPrimitives.WriteUInt32LittleEndian(h[0x2C..], objectsAt - MapPiece.HeaderSize);
            BinaryPrimitives.WriteUInt32LittleEndian(h[0x30..], liftsAt - MapPiece.HeaderSize);
            BinaryPrimitives.WriteUInt16LittleEndian(h[0x5C..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(h[0x60..], 1);
        }, cells => cells[8 + 5] = 80);
        Array.Resize(ref payload, liftsAt + 20);
        var item = payload.AsSpan(objectsAt, 28);
        BinaryPrimitives.WriteUInt16LittleEndian(item[4..], 530);
        BinaryPrimitives.WriteUInt16LittleEndian(item[6..], 16);
        item[8] = 0x60;
        item[9] = 0x41;
        item[17] = 7;
        item[18] = 0x28;
        item[19] = 0x80;
        var platform = payload.AsSpan(liftsAt, 20);
        BinaryPrimitives.WriteUInt16LittleEndian(platform[4..], 768);
        BinaryPrimitives.WriteUInt16LittleEndian(platform[6..], 256);
        platform[15] = 0x20;
        platform[17] = 2;
        platform[19] = 24;

        var piece = MapPiece.Read(Form("0000", "MAP0", payload));
        var mapObject = Assert.Single(piece.ObjectTable);
        var lift = Assert.Single(piece.LiftTable);
        Assert.Equal(0x1E7, mapObject.Model);
        Assert.Equal(1024, mapObject.Yaw);
        Assert.True(mapObject.InitiallyPowered);
        Assert.Equal(new ModelVertex(768 - 16384, 2560, 256 - 16384), piece.SpawnPosition(mapObject));
        Assert.Equal(0x162, lift.Model);
        Assert.True(lift.IsCeiling);
        Assert.False(lift.InitiallyPowered);
        Assert.Equal(new ModelVertex(768 - 16384, 768, 256 - 16384), piece.SpawnPosition(lift));
    }

    [Fact]
    public void ReadsSpawnProgressWindowsAndIncludesBothEnds()
    {
        var data = Synthetic();
        const int payloadAt = 20;
        var enemyRecord = data.AsSpan(payloadAt + EnemiesAt + 6 * 36, 36);
        enemyRecord[0x0B] = 10;
        BinaryPrimitives.WriteUInt16LittleEndian(enemyRecord[0x1C..], 0x100);
        var pickupRecord = data.AsSpan(payloadAt + PickupsAt, 20);
        pickupRecord[0x0D] = 5;
        pickupRecord[0x0E] = 2;
        var piece = MapPiece.Read(data);

        var enemy = piece.EnemyTable[6].ProgressWindow;
        Assert.Equal(new SpawnProgressWindow(10, 256), enemy);
        Assert.False(enemy.Contains(9));
        Assert.True(enemy.Contains(255));
        var pickup = Assert.Single(piece.PickupTable).ProgressWindow;
        Assert.False(pickup.Contains(4));
        Assert.True(pickup.Contains(5));
        Assert.True(pickup.Contains(7));
        Assert.False(pickup.Contains(8));
        Assert.False(new SpawnProgressWindow(255, 255).Contains(254));
        Assert.True(new SpawnProgressWindow(255, 255).Contains(255));
    }

    [Fact]
    public void ReadsSpawnRecordsAndPlacesThemInMeshCoordinates()
    {
        var piece = MapPiece.Read(Synthetic());
        var enemy = piece.EnemyTable[6];
        var pickup = Assert.Single(piece.PickupTable);

        Assert.Equal((6, 37, 12, true), (enemy.Index, enemy.Model, enemy.Type, enemy.Enabled));
        Assert.Equal((0, 101, 7, 3, true), (pickup.Index, pickup.Model, pickup.Kind, pickup.Amount, pickup.Enabled));
        Assert.Equal(new ModelVertex(5 * 512 + 256 - 16384, 128, 2 * 512 + 256 - 16384),
            piece.SpawnPosition(enemy));
        Assert.Equal(new ModelVertex(6 * 512 + 21 - 16384, 80 * 32 - 0x500, 2 * 512 + 31 - 16384),
            piece.SpawnPosition(pickup));
    }

    [Theory]
    [InlineData(0x24)]
    [InlineData(0x28)]
    public void RejectsSpawnTablesThatRunPastTheChunk(int offsetField)
    {
        var data = Synthetic();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20 + offsetField), uint.MaxValue);

        Assert.Throws<InvalidDataException>(() => MapPiece.Read(data));
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();

        Assert.Equal(data, MapPiece.Read(data).Write());
    }

    [Fact]
    public void EditedCellsAreWrittenBack()
    {
        var data = Synthetic();
        var piece = MapPiece.Read(data);

        piece.Cell(0, 0).Raw[3] = 0x77;
        var written = piece.Write();

        const int payloadStart = 20; // "FORM", size, "0000", "MAP0", size
        Assert.Equal(0x77, written[payloadStart + CellsAt + 3]);
        Assert.NotEqual(data, written);
    }

    [Fact]
    public void RecognisesTheForm()
    {
        Assert.True(MapPiece.IsMapForm(Synthetic()));
        Assert.False(MapPiece.IsMapForm(Form("0000", "MTP8", [0])));
        Assert.False(MapPiece.IsMapForm(Form("_GFX", "MAP0", [0])));
    }

    [Fact]
    public void RejectsABadHeader()
    {
        Assert.Throws<InvalidDataException>(() => MapPiece.Read(Form("0000", "MAP0", new byte[10])));
        Assert.Throws<InvalidDataException>(() => MapPiece.Read(Form("0000", "MAP0", Payload(h => h[0] = 0x80))));
        Assert.Throws<InvalidDataException>(() => MapPiece.Read(Form("0000", "MAP0", Payload(h => h[0x50] = 32))));
    }
}
