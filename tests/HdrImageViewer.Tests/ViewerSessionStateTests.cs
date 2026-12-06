using HdrImageViewer.Services;
using Xunit;

namespace HdrImageViewer.Tests;

public class ViewerSessionStateTests : IDisposable
{
    private readonly ViewerSessionState _session = new();
    private readonly string _tempDirectory;

    public ViewerSessionStateTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "HdrImageViewerTests", Path.GetRandomFileName());
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void TryGetLastImage_ReturnsFalse_WhenCurrentImageMissing()
    {
        var missing = Path.Combine(_tempDirectory, "missing.jpg");
        _session.SaveImage(missing, [missing], hasExplicitNavigationPaths: false);

        Assert.False(_session.TryGetLastImage(out _, out _, out _));
    }

    [Fact]
    public void TryGetLastImage_FiltersStalePathsOnRead()
    {
        var existing = CreateFile("a.jpg");
        var stale = Path.Combine(_tempDirectory, "deleted.jpg");
        _session.SaveImage(existing, [existing, stale], hasExplicitNavigationPaths: true);

        Assert.True(_session.TryGetLastImage(out var path, out var navigationPaths, out var hasExplicit));
        Assert.Equal(existing, path);
        Assert.True(hasExplicit);
        Assert.NotNull(navigationPaths);
        Assert.Single(navigationPaths);
        Assert.Equal(existing, navigationPaths[0]);
    }

    [Fact]
    public void SaveImage_DeduplicatesPathsIgnoringCase()
    {
        var existing = CreateFile("b.jpg");
        var upperCased = existing.ToUpperInvariant();
        _session.SaveImage(existing, [existing, upperCased], hasExplicitNavigationPaths: false);

        Assert.True(_session.TryGetLastImage(out _, out var navigationPaths, out _));
        Assert.NotNull(navigationPaths);
        Assert.Single(navigationPaths);
    }

    [Fact]
    public void TryGetLastImage_SurvivesDeletionBetweenSaveAndRead()
    {
        var current = CreateFile("c.jpg");
        var doomed = CreateFile("d.jpg");
        _session.SaveImage(current, [current, doomed], hasExplicitNavigationPaths: true);

        // SaveImage must not pre-filter: deletion after save is detected at read time.
        File.Delete(doomed);

        Assert.True(_session.TryGetLastImage(out _, out var navigationPaths, out _));
        Assert.NotNull(navigationPaths);
        Assert.DoesNotContain(doomed, navigationPaths);
    }

    [Fact]
    public void Clear_RemovesCurrentImageAndNavigationState()
    {
        var existing = CreateFile("clear.jpg");
        _session.SaveImage(existing, [existing], hasExplicitNavigationPaths: true);

        _session.Clear();

        Assert.False(_session.TryGetLastImage(out _, out _, out _));
    }

    [Fact]
    public void ClearingOneWindowSessionLeavesAnotherWindowImageOpen()
    {
        var left = CreateFile("left.jpg");
        var right = CreateFile("right.jpg");
        var otherSession = new ViewerSessionState();
        _session.SaveImage(left, [left], hasExplicitNavigationPaths: true);
        otherSession.SaveImage(right, [right], hasExplicitNavigationPaths: true);

        _session.Clear();

        Assert.True(otherSession.TryGetLastImage(out var path, out _, out _));
        Assert.Equal(right, path);
    }

    private string CreateFile(string name)
    {
        var path = Path.Combine(_tempDirectory, name);
        File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF]);
        return path;
    }
}
