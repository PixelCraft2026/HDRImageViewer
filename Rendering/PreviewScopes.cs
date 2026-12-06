using System.Numerics;

namespace HdrImageViewer.Rendering;

internal sealed class PreviewScopes(float sdrWhiteNits, bool includeHdrRange = true)
{
    public const int WaveformWidth = 192;
    public const int WaveformHeight = 160;
    public const int VectorscopeSize = 192;
    public const float ChromaExtent = 0.6f;

    private static readonly Vector3 LumaWeights = new(0.2126f, 0.7152f, 0.0722f);
    public int[] Luminance { get; } = new int[WaveformWidth * WaveformHeight];
    public int[] Red { get; } = new int[WaveformWidth * WaveformHeight];
    public int[] Green { get; } = new int[WaveformWidth * WaveformHeight];
    public int[] Blue { get; } = new int[WaveformWidth * WaveformHeight];
    public int[] Chroma { get; } = new int[VectorscopeSize * VectorscopeSize];
    public int Count { get; private set; }
    public bool IncludesHdrRange { get; } = includeHdrRange;
    public float SdrWhiteNits { get; } = float.IsFinite(sdrWhiteNits) && sdrWhiteNits > 0
        ? sdrWhiteNits
        : HdrColorMath.ReferenceWhiteNits;

    public void AddSample(int column, Vector3 rgb)
    {
        Luminance[WaveformIndex(column, LuminanceSnapshot.ToNits(rgb))]++;
        Red[WaveformIndex(column, rgb.X * HdrColorMath.ReferenceWhiteNits)]++;
        Green[WaveformIndex(column, rgb.Y * HdrColorMath.ReferenceWhiteNits)]++;
        Blue[WaveformIndex(column, rgb.Z * HdrColorMath.ReferenceWhiteNits)]++;

        // Keep the relative channels of highlights above SDR white. Clipping
        // each channel at white would push bright saturated colors toward gray.
        var positive = Vector3.Max(rgb, Vector3.Zero);
        var scale = Math.Max(SdrWhiteNits / HdrColorMath.ReferenceWhiteNits,
            Math.Max(positive.X, Math.Max(positive.Y, positive.Z)));
        var signal = positive / scale;
        var chroma = ChromaFromSignal(new Vector3(EncodeRec709(signal.X), EncodeRec709(signal.Y), EncodeRec709(signal.Z)));
        var x = ChromaBin(chroma.X);
        var y = ChromaBin(-chroma.Y);
        Chroma[y * VectorscopeSize + x]++;
        Count++;
    }

    public static Vector2 ChromaFromSignal(Vector3 signal)
    {
        var luma = Vector3.Dot(signal, LumaWeights);
        return new Vector2((signal.Z - luma) / 1.8556f, (signal.X - luma) / 1.5748f);
    }

    public static Vector2 ChromaFromBin(int x, int y)
    {
        var step = 2 * ChromaExtent / VectorscopeSize;
        return new Vector2((x + 0.5f) * step - ChromaExtent, ChromaExtent - (y + 0.5f) * step);
    }

    public static Vector3 RgbOffsetsFromChroma(Vector2 chroma)
    {
        // These are the RGB channel offsets from luma. Adding the same luma
        // to all three channels leaves the recovered hue unchanged.
        var r = 1.5748f * chroma.Y;
        var b = 1.8556f * chroma.X;
        var g = -(LumaWeights.X * r + LumaWeights.Z * b) / LumaWeights.Y;
        return new Vector3(r, g, b);
    }

    private int WaveformIndex(int column, float nits)
    {
        var position = LuminanceSnapshot.ChannelPosition(nits, SdrWhiteNits, IncludesHdrRange);
        var level = Math.Min((int)(position * WaveformHeight), WaveformHeight - 1);
        return ((WaveformHeight - 1 - level) * WaveformWidth) + column;
    }

    private static int ChromaBin(float value) =>
        Math.Clamp((int)((0.5f + value / (2 * ChromaExtent)) * VectorscopeSize), 0, VectorscopeSize - 1);

    private static float EncodeRec709(float linear) => linear < 0.018f
        ? 4.5f * linear
        : (1.099f * MathF.Pow(linear, 0.45f)) - 0.099f;
}
