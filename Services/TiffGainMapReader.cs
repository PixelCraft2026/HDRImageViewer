using System.Buffers.Binary;

namespace HdrImageViewer.Services;

internal static class TiffGainMapReader
{
    private const ushort SubIfds = 330;
    private const ushort NewSubfileType = 254;
    private const ushort PhotometricInterpretation = 262;
    private const ushort IsoGainMapTag = 52557;
    private const ushort GainMapPhotometric = 52553;

    public static TiffGainMapDirectory? TryRead(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            Span<byte> header = stackalloc byte[8];
            stream.Position = 0;
            stream.ReadExactly(header);
            var littleEndian = header[..2].SequenceEqual("II"u8);
            if ((!littleEndian && !header[..2].SequenceEqual("MM"u8))
                || ReadUInt16(header[2..], littleEndian) != 42)
            {
                return null;
            }

            var primaryOffset = ReadUInt32(header[4..], littleEndian);
            var primary = ReadDirectory(stream, primaryOffset, littleEndian, out _);
            if (!primary.TryGetValue(SubIfds, out var subIfds)
                || subIfds.Type is not (4 or 13) || subIfds.Count is 0 or > 64)
            {
                return null;
            }

            var orientation = primary.TryGetValue(274, out var entry) ? entry.InlineValue(littleEndian) : 1u;
            orientation = orientation is >= 1 and <= 8 ? orientation : 1u;
            var offsets = ReadEntryBytes(stream, subIfds, 4 * subIfds.Count);
            for (var i = 0; i < offsets.Length; i += 4)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var offset = ReadUInt32(offsets.AsSpan(i), littleEndian);
                if (offset == primaryOffset)
                {
                    continue;
                }

                var auxiliary = ReadDirectory(stream, offset, littleEndian, out var nextIfdPosition);
                if (auxiliary.TryGetValue(NewSubfileType, out var subfile)
                    && subfile.InlineValue(littleEndian) is 32 or 33
                    && auxiliary.TryGetValue(PhotometricInterpretation, out var photometric)
                    && photometric.Type == 3 && photometric.InlineValue(littleEndian) == GainMapPhotometric
                    && auxiliary.TryGetValue(277, out var samples) && samples.InlineValue(littleEndian) is 1 or 3
                    && auxiliary.TryGetValue(IsoGainMapTag, out var metadata) && metadata.Type == 7
                    && metadata.Count is 65 or 145)
                {
                    var gainMap = TryReadMetadata(stream, metadata);
                    // This TIFF path supports an SDR base in the gain map's color space.
                    if (gainMap is { UseBaseColorSpace: true, BaseHdrHeadroom: 0, AlternateHdrHeadroom: > 0 }
                        && gainMap.Gamma.X > 0 && gainMap.Gamma.Y > 0 && gainMap.Gamma.Z > 0)
                    {
                        return new TiffGainMapDirectory(
                            gainMap, (int)orientation, offset, nextIfdPosition, subfile.ValuePosition,
                            photometric.ValuePosition, samples.InlineValue(littleEndian) == 1, littleEndian);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // A malformed or unsupported optional image leaves the primary TIFF usable.
        }

        return null;
    }

    private static IsoGainMapMetadata? TryReadMetadata(Stream stream, Entry metadata)
    {
        try
        {
            var payload = ReadEntryBytes(stream, metadata, metadata.Count);
            return IsoGainMapMetadataParser.Parse(payload, IsoGainMapMetadataPayloadKind.Tiff);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Dictionary<ushort, Entry> ReadDirectory(
        Stream stream, uint offset, bool littleEndian, out long nextIfdPosition)
    {
        nextIfdPosition = 0;
        var entries = new Dictionary<ushort, Entry>();
        if (offset < 8 || offset > stream.Length - 6)
        {
            return entries;
        }

        stream.Position = offset;
        Span<byte> bytes = stackalloc byte[12];
        stream.ReadExactly(bytes[..2]);
        var count = ReadUInt16(bytes, littleEndian);
        nextIfdPosition = offset + 2L + count * 12L;
        if (count > 4096 || nextIfdPosition > stream.Length - 4)
        {
            return entries;
        }

        for (var i = 0; i < count; i++)
        {
            var valuePosition = stream.Position + 8;
            stream.ReadExactly(bytes);
            var tag = ReadUInt16(bytes, littleEndian);
            entries.TryAdd(tag, new Entry(ReadUInt16(bytes[2..], littleEndian),
                ReadUInt32(bytes[4..], littleEndian), ReadUInt32(bytes[8..], littleEndian), valuePosition));
        }

        return entries;
    }

    private static byte[] ReadEntryBytes(Stream stream, Entry entry, uint length)
    {
        var offset = length <= 4 ? entry.ValuePosition : entry.Value;
        if (offset < 8 || offset > stream.Length - length)
        {
            throw new InvalidDataException("TIFF gain-map tag is outside the file.");
        }

        stream.Position = offset;
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);

    private readonly record struct Entry(ushort Type, uint Count, uint Value, long ValuePosition)
    {
        public uint InlineValue(bool littleEndian) => (Type, Count) switch
        {
            (3, 1) => littleEndian ? Value & 0xFFFF : Value >> 16,
            (4, 1) => Value,
            _ => 0,
        };
    }
}

internal sealed record TiffGainMapDirectory(
    IsoGainMapMetadata Metadata,
    int Orientation,
    uint Offset,
    long NextIfdPosition,
    long SubfileTypePosition,
    long PhotometricPosition,
    bool IsGrayscale,
    bool IsLittleEndian)
{
    public Stream OpenAuxiliaryView(Stream file)
    {
        // Present the SubIFD to WIC as the only image in a conventional TIFF.
        // Pixel data and its offsets stay in place and the original file is read-only.
        var directory = new byte[4];
        var photometric = new byte[2];
        var tagValue = (ushort)(IsGrayscale ? 1 : 2);
        if (IsLittleEndian)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(directory, Offset);
            BinaryPrimitives.WriteUInt16LittleEndian(photometric, tagValue);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(directory, Offset);
            BinaryPrimitives.WriteUInt16BigEndian(photometric, tagValue);
        }

        file.Position = 0;
        return new AuxiliaryTiffStream(file,
            [(4, directory), (NextIfdPosition, new byte[4]), (SubfileTypePosition, new byte[4]), (PhotometricPosition, photometric)]);
    }

    private sealed class AuxiliaryTiffStream(Stream file, (long Offset, byte[] Data)[] patches) : Stream
    {
        public override bool CanRead => file.CanRead;
        public override bool CanSeek => file.CanSeek;
        public override bool CanWrite => false;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => file.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var position = file.Position;
            var read = file.Read(buffer);
            ApplyPatches(buffer[..read], position);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var position = file.Position;
            var read = await file.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            ApplyPatches(buffer.Span[..read], position);
            return read;
        }

        private void ApplyPatches(Span<byte> data, long position)
        {
            foreach (var (offset, bytes) in patches)
            {
                var start = Math.Max(position, offset);
                var end = Math.Min(position + data.Length, offset + bytes.Length);
                if (start < end)
                {
                    bytes.AsSpan((int)(start - offset), (int)(end - start)).CopyTo(data[(int)(start - position)..]);
                }
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
