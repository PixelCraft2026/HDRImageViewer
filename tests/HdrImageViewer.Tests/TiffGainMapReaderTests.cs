using System.Buffers.Binary;
using HdrImageViewer.Services;
using Xunit;

namespace HdrImageViewer.Tests;

public sealed class TiffGainMapReaderTests
{
    private const int AuxiliaryOffset = 64;
    private const int MetadataOffset = 128;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ReadsGainMapAndExposesConventionalTiffWithoutChangingOriginal(bool littleEndian, bool grayscale)
    {
        var original = CreateTiff(littleEndian, grayscale);
        using var source = new MemoryStream(original, writable: false);
        var gainMap = Assert.IsType<TiffGainMapDirectory>(TiffGainMapReader.TryRead(source, default));
        Assert.Equal(6, gainMap.Orientation);
        Assert.Equal(grayscale, gainMap.IsGrayscale);
        Assert.Equal(1.0f, gainMap.Metadata.AlternateHdrHeadroom);
        Assert.Equal(grayscale ? 1.0f : 3.0f, gainMap.Metadata.GainMapMax.Z);

        using var view = gainMap.OpenAuxiliaryView(source);
        var header = new byte[8];
        await view.ReadExactlyAsync(header);
        Assert.Equal((uint)AuxiliaryOffset, ReadUInt32(header.AsSpan(4), littleEndian));

        var tagValue = new byte[4];
        view.Position = gainMap.SubfileTypePosition;
        view.ReadExactly(tagValue);
        Assert.Equal(0u, ReadUInt32(tagValue, littleEndian));

        view.Position = gainMap.PhotometricPosition;
        await view.ReadExactlyAsync(tagValue.AsMemory(0, 1));
        await view.ReadExactlyAsync(tagValue.AsMemory(1, 1));
        var photometric = littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(tagValue)
            : BinaryPrimitives.ReadUInt16BigEndian(tagValue);
        Assert.Equal(grayscale ? 1 : 2, photometric);

        view.Position = gainMap.NextIfdPosition;
        view.ReadExactly(tagValue);
        Assert.Equal(0u, ReadUInt32(tagValue, littleEndian));
        Assert.Equal(8u, ReadUInt32(original.AsSpan(4), littleEndian));
        Assert.Equal(512u, ReadUInt32(original.AsSpan((int)gainMap.NextIfdPosition), littleEndian));
    }

    [Fact]
    public void IgnoresOrdinaryTiffOrUnsupportedGainMapMetadata()
    {
        var bytes = CreateTiff(littleEndian: true, grayscale: false);
        using var file = new MemoryStream(bytes, writable: false);
        bytes[MetadataOffset] = 1;
        Assert.Null(TiffGainMapReader.TryRead(file, default));

        bytes[MetadataOffset] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 1);
        Assert.Null(TiffGainMapReader.TryRead(file, default));
    }

    private static byte[] CreateTiff(bool littleEndian, bool grayscale)
    {
        var metadataLength = grayscale ? 65 : 145;
        var bytes = new byte[MetadataOffset + metadataLength];
        bytes[0] = bytes[1] = (byte)(littleEndian ? 'I' : 'M');
        WriteUInt16(2, 42);
        WriteUInt32(4, 8);
        WriteUInt16(8, 2);
        WriteEntry(10, 274, 3, 1, 6);
        WriteEntry(22, 330, 13, 1, AuxiliaryOffset);

        WriteUInt16(AuxiliaryOffset, 4);
        WriteEntry(AuxiliaryOffset + 2, 254, 4, 1, 32);
        WriteEntry(AuxiliaryOffset + 14, 262, 3, 1, 52553);
        WriteEntry(AuxiliaryOffset + 26, 277, 3, 1, grayscale ? 1u : 3u);
        WriteEntry(AuxiliaryOffset + 38, 52557, 7, (uint)metadataLength, MetadataOffset);
        WriteUInt32(AuxiliaryOffset + 50, 512);

        bytes[MetadataOffset + 8] = grayscale ? (byte)0x40 : (byte)0xC0;
        uint[] numerators = grayscale
            ? [0, 1, 0, 1, 1, 0, 0]
            : [0, 1, 0, 1, 1, 0, 0, 0, 2, 1, 0, 0, 0, 3, 1, 0, 0];
        for (var i = 0; i < numerators.Length; i++)
        {
            var fraction = bytes.AsSpan(MetadataOffset + 9 + i * 8, 8);
            BinaryPrimitives.WriteUInt32BigEndian(fraction, numerators[i]);
            BinaryPrimitives.WriteUInt32BigEndian(fraction[4..], 1);
        }

        return bytes;

        void WriteEntry(int offset, ushort tag, ushort type, uint count, uint value)
        {
            WriteUInt16(offset, tag);
            WriteUInt16(offset + 2, type);
            WriteUInt32(offset + 4, count);
            if (type == 3)
            {
                WriteUInt16(offset + 8, (ushort)value);
            }
            else
            {
                WriteUInt32(offset + 8, value);
            }
        }

        void WriteUInt16(int offset, ushort value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset), value);
            }
        }

        void WriteUInt32(int offset, uint value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
            }
        }
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
