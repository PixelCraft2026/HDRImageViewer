using System.Buffers.Binary;
using System.Numerics;
using HdrImageViewer.Rendering;
using Xunit;

namespace HdrImageViewer.Tests;

public sealed class PreviewScopesTests
{
    [Fact]
    public void WaveformUsesVisibleImageColumnsAndExcludesLetterbox()
    {
        const int width = 4;
        const int height = 3;
        var pixels = new byte[width * height * 8];
        for (var offset = 0; offset < pixels.Length; offset += 8)
        {
            WriteGray(pixels, offset, (Half)64);
        }

        WriteGray(pixels, ((1 * width) + 1) * 8, (Half)0);
        WriteGray(pixels, ((1 * width) + 2) * 8, (Half)1);
        var scopes = LuminanceSnapshot.AnalyzeScopes(
            width, height, [new AnalysisStrip(0, height, pixels)], new Vector4(0.5f, 1f / 3, 0.25f, 1f / 3),
            80, CancellationToken.None);

        Assert.Equal(2, scopes.Count);
        Assert.Equal(2, scopes.Luminance.Sum());
        Assert.Equal(1, scopes.Luminance[(PreviewScopes.WaveformHeight - 1) * PreviewScopes.WaveformWidth + 48]);
        Assert.Equal(1, scopes.Luminance[((PreviewScopes.WaveformHeight / 2) - 1) * PreviewScopes.WaveformWidth + 144]);
    }

    [Fact]
    public void HdrRedHasSameChromaAndDistinctWaveformLevel()
    {
        var scopes = new PreviewScopes(80);
        scopes.AddSample(0, Vector3.UnitX);
        scopes.AddSample(0, 8 * Vector3.UnitX);

        Assert.Equal(2, Assert.Single(scopes.Chroma, count => count > 0));
        Assert.Equal(2, scopes.Red.Count(count => count > 0));
        Assert.Equal(2, Assert.Single(scopes.Green, count => count > 0));

        var redChroma = PreviewScopes.ChromaFromSignal(Vector3.UnitX);
        Assert.True(redChroma.X < 0 && redChroma.Y > 0);
        Assert.Equal(Vector2.Zero, PreviewScopes.ChromaFromSignal(Vector3.Zero));
    }

    [Fact]
    public void SdrHistogramAndWaveformsPutWhiteAtTheEndOfTheScale()
    {
        const int width = 4;
        const float whiteNits = 240;
        var pixels = new byte[width * 8];
        WriteGray(pixels, 0, (Half)0);
        WriteGray(pixels, 8, (Half)0.54f);
        WriteGray(pixels, 16, (Half)3);
        WriteGray(pixels, 24, (Half)6);
        AnalysisStrip[] strips = [new(0, 1, pixels)];
        var layout = new Vector4(1, 1, 0, 0);

        var hdrHistogram = new LuminanceSnapshot(width, 1, strips, layout, 1, whiteNits, 0, false, CancellationToken.None);
        var sdrHistogram = new LuminanceSnapshot(width, 1, strips, layout, 2, whiteNits, 0, false, CancellationToken.None, includeHdrRange: false);
        var hdrAgain = new LuminanceSnapshot(width, 1, strips, layout, 3, whiteNits, 0, false, CancellationToken.None);
        var hdrScopes = LuminanceSnapshot.AnalyzeScopes(width, 1, strips, layout, whiteNits, CancellationToken.None);
        var sdrScopes = LuminanceSnapshot.AnalyzeScopes(width, 1, strips, layout, whiteNits, CancellationToken.None, includeHdrRange: false);

        Assert.False(sdrHistogram.IncludesHdrRange);
        Assert.False(sdrScopes.IncludesHdrRange);
        Assert.Equal(2, sdrHistogram.RedHistogram[^1]);
        Assert.Equal(1, hdrHistogram.RedHistogram[128]);
        Assert.Equal(hdrHistogram.RedHistogram, hdrAgain.RedHistogram);
        Assert.Equal(width, sdrHistogram.RedHistogram.Sum());
        Assert.Equal(2, sdrScopes.Luminance.Take(PreviewScopes.WaveformWidth).Sum());
        Assert.Equal(2, sdrScopes.Red.Take(PreviewScopes.WaveformWidth).Sum());
        Assert.Equal(2, sdrScopes.Green.Take(PreviewScopes.WaveformWidth).Sum());
        Assert.Equal(2, sdrScopes.Blue.Take(PreviewScopes.WaveformWidth).Sum());
        Assert.Equal(0, hdrScopes.Red.Take(PreviewScopes.WaveformWidth).Sum());
        Assert.Equal(hdrScopes.Chroma, sdrScopes.Chroma);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(1, 0, 1)]
    [InlineData(0, 0, 1)]
    [InlineData(0, 1, 1)]
    [InlineData(0, 1, 0)]
    [InlineData(1, 1, 0)]
    public void VectorscopeBinRecoversSampleHue(int red, int green, int blue)
    {
        var scopes = new PreviewScopes(80);
        var sample = new Vector3(red, green, blue);
        scopes.AddSample(0, sample);

        var index = Array.FindIndex(scopes.Chroma, count => count > 0);
        var chroma = PreviewScopes.ChromaFromBin(index % PreviewScopes.VectorscopeSize, index / PreviewScopes.VectorscopeSize);
        var signal = PreviewScopes.RgbOffsetsFromChroma(chroma);
        var hue = signal - new Vector3(MathF.Min(signal.X, MathF.Min(signal.Y, signal.Z)));

        Assert.True(Vector3.Distance(hue, sample) < 0.02f, $"Expected {sample}, got {hue}");
    }

    private static void WriteGray(byte[] pixels, int offset, Half value)
    {
        var encoded = BitConverter.HalfToUInt16Bits(value);
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(offset), encoded);
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(offset + 2), encoded);
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(offset + 4), encoded);
    }
}
