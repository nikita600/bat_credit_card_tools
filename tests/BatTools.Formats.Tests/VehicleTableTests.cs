using System.Buffers.Binary;
using BatTools.Formats.Vehicles;
using Xunit;

namespace BatTools.Formats.Tests;

public class VehicleTableTests
{
    private static byte[] Synthetic()
    {
        var data = new byte[2048];
        for (var i = 0; i < VehicleTable.RecordCount; i++)
        {
            var record = data.AsSpan(i * VehicleTable.RecordSize, VehicleTable.RecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(record, 0x12000);
            BinaryPrimitives.WriteUInt16LittleEndian(record[0x0E..], (ushort)(0x1E + i));
            BinaryPrimitives.WriteInt16LittleEndian(record[0x10..], (short)(-i));
            BinaryPrimitives.WriteInt16LittleEndian(record[0x12..], (short)(100 + i));
        }
        return data;
    }

    [Fact]
    public void ReadsNamedFields()
    {
        var table = VehicleTable.Read(Synthetic());

        Assert.Equal(VehicleTable.RecordCount, table.Records.Count);
        Assert.Equal(0x12000u, table.Records[3].F00);
        Assert.Equal(0x21, table.Records[3].Model);
        Assert.Equal(-3, table.Records[3].SpeedA);
        Assert.Equal(119, table.Records[19].SpeedB);
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();
        data[0x290] = 0x5A; // tail is kept as well

        Assert.Equal(data, VehicleTable.Read(data).Write());
    }

    [Fact]
    public void RejectsAShortFile()
    {
        Assert.Throws<InvalidDataException>(() => VehicleTable.Read(new byte[VehicleTable.MinimumSize - 1]));
    }

    [Theory]
    [InlineData("VCFG", true)]
    [InlineData("vcfg", true)]
    [InlineData("NMES", false)]
    public void RecognisesTheName(string name, bool expected) =>
        Assert.Equal(expected, VehicleTable.IsVehicleTableName(name));
}
