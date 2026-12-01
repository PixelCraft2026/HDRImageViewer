using HdrImageViewer.Models;
using Windows.Graphics.Imaging;

namespace HdrImageViewer.Services;

internal static class TiffGainMapDecoder
{
    public static async Task<GainMapBaseThumbnailInput> DecodeBaseForThumbnailAsync(
        HdrImageDocument document, int maxPixelSize, CancellationToken cancellationToken)
    {
        await using var file = OpenFile(document.Path);
        var directory = TiffGainMapReader.TryRead(file, cancellationToken)
            ?? throw new InvalidDataException("The TIFF ISO gain map is unavailable.");
        var gamut = GetBaseGamut(document);
        var primary = await DecodeBaseAsync(document, gamut, maxPixelSize, cancellationToken);
        return new GainMapBaseThumbnailInput(primary, directory.Metadata.CreateConstants(gamut, orientation: directory.Orientation));
    }

    public static async Task<GainMapRenderInputs> DecodeRenderInputsAsync(
        HdrImageDocument document, int? maxPixelSize, CancellationToken cancellationToken)
    {
        await using var file = OpenFile(document.Path);
        var directory = TiffGainMapReader.TryRead(file, cancellationToken)
            ?? throw new InvalidDataException("The TIFF ISO gain map is unavailable.");
        var gamut = GetBaseGamut(document);
        var primary = await DecodeBaseAsync(document, gamut, maxPixelSize, cancellationToken);
        using var view = directory.OpenAuxiliaryView(file);
        using var stream = view.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.TiffDecoderId, stream);
        var gainMap = await BitmapDecodeService.DecodeFromBitmapDecoderAsync(
            decoder, colorManageToSrgb: false, respectExifOrientation: false,
            BitmapPixelFormat.Rgba16, DecodedBitmapTransfer.Sdr, usesBt2020Primaries: false,
            "WIC TIFF ISO gain map", maxPixelSize, cancellationToken: cancellationToken);
        return new GainMapRenderInputs(primary, gainMap,
            directory.Metadata.CreateConstants(gamut, orientation: directory.Orientation));
    }

    private static FileStream OpenFile(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);

    private static GainMapColorGamut GetBaseGamut(HdrImageDocument document) =>
        document.WicImageProbe?.ResolvedColorGamut is { } gamut && gamut != GainMapColorGamut.Unknown
            ? gamut
            : GainMapColorGamut.Bt709;

    private static async Task<DecodedBitmap> DecodeBaseAsync(
        HdrImageDocument document, GainMapColorGamut gamut, int? maxPixelSize, CancellationToken cancellationToken)
    {
        var bitmap = await BitmapDecodeService.DecodeFileRawRgba16Async(
            document.Path, "WIC TIFF RGB base", maxPixelSize, cancellationToken);
        return bitmap with { ColorGamut = gamut, UsesBt2020Primaries = gamut == GainMapColorGamut.Bt2100 };
    }
}
