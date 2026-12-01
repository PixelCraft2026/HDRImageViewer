using HdrImageViewer.Models;
using Windows.Media.Core;
using Windows.Storage.Streams;

namespace HdrImageViewer.Services;

internal static class CompanionVideoPlaybackFallback
{
    public static async Task<bool> RequiresAsync(CompanionVideoProbeResult video, CancellationToken cancellationToken)
    {
        if (video.SampleEntryType is not ("hvc1" or "hev1"))
        {
            return false;
        }

        var decoders = await new CodecQuery().FindAllAsync(CodecKind.Video, CodecCategory.Decoder, "HEVC").AsTask(cancellationToken);
        return decoders.Count == 0;
    }

    public static async Task<IRandomAccessStream> CreateAsync(
        string ffmpeg, string sourcePath, IRandomAccessStream? embeddedVideo, CancellationToken cancellationToken)
    {
        var tempDirectory = Directory.CreateTempSubdirectory("hdriv-motion-");
        try
        {
            var inputPath = sourcePath;
            if (embeddedVideo is not null)
            {
                inputPath = Path.Combine(tempDirectory.FullName, "source.mp4");
                using var clone = embeddedVideo.CloneStream();
                await using var source = clone.AsStreamForRead();
                await using var destination = File.Create(inputPath);
                await source.CopyToAsync(destination, cancellationToken);
            }

            var outputPath = Path.Combine(tempDirectory.FullName, "playback.mp4");
            using var process = NativeProcessRunner.Create(ffmpeg);
            string[] arguments =
            [
                "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file",
                "-i", inputPath, "-map", "0:v:0", "-map", "0:a:0?",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "20", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-movflags", "+faststart", outputPath,
            ];
            foreach (var argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            await NativeProcessRunner.RunAsync(process, "FFmpeg HEVC playback", cancellationToken, TimeSpan.FromSeconds(30));

            var playback = new InMemoryRandomAccessStream();
            try
            {
                await using var output = File.OpenRead(outputPath);
                using var input = output.AsInputStream();
                await RandomAccessStream.CopyAsync(input, playback).AsTask(cancellationToken);
                playback.Seek(0);
                return playback;
            }
            catch
            {
                playback.Dispose();
                throw;
            }
        }
        finally
        {
            try { tempDirectory.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
