using HdrImageViewer.Presentation;
using HdrImageViewer.Rendering;
using HdrImageViewer.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace HdrImageViewer.Pages;

public sealed partial class HomePage
{
    private const int ViewportPresentCoalesceMilliseconds = 16;
    private const int MinimumSwapChainPixels = 2;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _viewportPresentTimer;
    private bool _viewportPresentInFlight;
    private bool _viewportPresentDirty;
    private bool _isZoomPreviewActive;
    private double? _layoutScrollX;
    private double? _layoutScrollY;

    private void EnsureViewportPresentTimer()
    {
        if (_viewportPresentTimer is not null)
        {
            return;
        }

        _viewportPresentTimer = DispatcherQueue.CreateTimer();
        _viewportPresentTimer.Interval = TimeSpan.FromMilliseconds(ViewportPresentCoalesceMilliseconds);
        _viewportPresentTimer.IsRepeating = false;
        _viewportPresentTimer.Tick += ViewportPresentTimer_Tick;
    }

    private void ViewportPresentTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_isZoomPreviewActive && !_isPanning)
        {
            _ = PresentViewportAsync(_lifetimeToken);
        }
    }

    private void ImageScroller_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (HandleNativeViewChanged(e)) return;
        if (!_isZoomPreviewActive && !_isPanning && !e.IsIntermediate)
        {
            if (HasPendingLayoutScrollMismatch())
            {
                ReapplyLayoutScrollOverride();
                return;
            }

            ClearLayoutScrollOverride();
        }

        if (_isZoomPreviewActive
            || _isPanning
            || !ViewModel.HasImage
            || HdrSwapChainHost.Visibility != Visibility.Visible)
        {
            return;
        }

        ScheduleViewportPresent();
    }

    private void ScheduleViewportPresent()
    {
        if (_isZoomPreviewActive || _isPanning)
        {
            return;
        }

        _viewportPresentDirty = true;
        if (_viewportPresentInFlight)
        {
            return;
        }

        EnsureViewportPresentTimer();
        if (!_viewportPresentTimer!.IsRunning)
        {
            _viewportPresentTimer.Start();
        }
    }

    private async Task PresentViewportAsync(CancellationToken cancellationToken = default)
    {
        var effectiveCancellationToken = cancellationToken == default
            ? _lifetimeToken
            : cancellationToken;
        if (_viewportPresentInFlight)
        {
            _viewportPresentDirty = true;
            return;
        }

        _viewportPresentInFlight = true;
        try
        {
            do
            {
                _viewportPresentDirty = false;
                if (!TryGetRenderViewport(out var viewport))
                {
                    return;
                }

                effectiveCancellationToken.ThrowIfCancellationRequested();
                await _renderer.RedrawAsync(viewport, effectiveCancellationToken);
                effectiveCancellationToken.ThrowIfCancellationRequested();
                UpdateRenderedImageClip(viewport);
                PositionComparisonDivider();
            }
            while (_viewportPresentDirty && !effectiveCancellationToken.IsCancellationRequested);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            ViewModel.UpdateRenderStatus(Localization.GetString("StatusRendererResizeFailed", ex.GetType().Name, ex.Message));
        }
        finally
        {
            _viewportPresentInFlight = false;
            if (_viewportPresentDirty && !effectiveCancellationToken.IsCancellationRequested)
            {
                ScheduleViewportPresent();
            }
        }
    }

    private bool TryGetCurrentImageSize(out double imageWidth, out double imageHeight)
    {
        imageWidth = ImageSurface.Width > 0.0 ? ImageSurface.Width * NativeZoomFactor : 0.0;
        imageHeight = ImageSurface.Height > 0.0 ? ImageSurface.Height * NativeZoomFactor : 0.0;
        if (imageWidth > 0.0 && imageHeight > 0.0)
        {
            return true;
        }

        imageWidth = PreviewSurface.ActualWidth;
        imageHeight = PreviewSurface.ActualHeight;
        return imageWidth >= MinimumSwapChainPixels && imageHeight >= MinimumSwapChainPixels;
    }

    private bool TryGetRenderViewport(out HdrRenderViewport viewport)
    {
        viewport = default;
        var width = PreviewSurface.ActualWidth;
        var height = PreviewSurface.ActualHeight;
        if (HdrSwapChainHost.Visibility != Visibility.Visible
            || !TryGetCurrentImageSize(out var imageWidth, out var imageHeight))
        {
            return false;
        }

        var (pixelWidth, pixelHeight) = ViewerViewportMath.CalculateSwapChainPixelSize(
            width, height, HdrSwapChainHost.CompositionScaleX, HdrSwapChainHost.CompositionScaleY);
        if (pixelWidth < MinimumSwapChainPixels || pixelHeight < MinimumSwapChainPixels)
        {
            return false;
        }

        var image = ViewerViewportMath.CalculateVisibleImageLayout(width, height, imageWidth, imageHeight,
            ImageViewport.Width > 0 ? Math.Max(width, ImageViewport.Width * NativeZoomFactor) : Math.Max(width, imageWidth),
            ImageViewport.Height > 0 ? Math.Max(height, ImageViewport.Height * NativeZoomFactor) : Math.Max(height, imageHeight),
            _layoutScrollX ?? ImageScroller.HorizontalOffset, _layoutScrollY ?? ImageScroller.VerticalOffset);
        viewport = new HdrRenderViewport(pixelWidth, pixelHeight, image.ScaleX, image.ScaleY, image.OffsetX, image.OffsetY);
        return viewport.IsValid;
    }

    private void UpdateRenderedImageClip(HdrRenderViewport viewport)
    {
        // The back buffer stays viewport-sized. The outer XAML clip exposes
        // the window background wherever the image does not cover the viewport.
        var layout = new ViewerVisibleImageLayout(
            viewport.ImageScaleX, viewport.ImageScaleY, viewport.ImageOffsetX, viewport.ImageOffsetY);
        var (left, top, width, height) = layout.GetVisibleBounds(PreviewSurface.ActualWidth, PreviewSurface.ActualHeight);
        var clip = new Rect(left, top, width, height);
        if (RenderedImageClip.Rect != clip)
        {
            RenderedImageClip.Rect = clip;
        }
    }

    private bool TryPresentInteractionViewport()
    {
        if (HdrSwapChainHost.Visibility != Visibility.Visible)
        {
            return true;
        }

        try
        {
            if (!TryGetRenderViewport(out var viewport) || !_renderer.TryRedrawInteractive(viewport))
            {
                return false;
            }

            UpdateRenderedImageClip(viewport);
            if (ComparisonToggle.IsChecked == true)
            {
                PositionComparisonDivider();
            }
        }
        catch (Exception ex)
        {
            ViewModel.UpdateRenderStatus(Localization.GetString("StatusRendererResizeFailed", ex.GetType().Name, ex.Message));
        }
        return true;
    }

    private void ShowHdrSwapChainHost()
    {
        EndSwapChainZoomPreview();
        HdrSwapChainHost.Visibility = Visibility.Visible;
        UpdateLuminanceHeatmapControls();
        PreviewSurface.UpdateLayout();
        HdrSwapChainHost.UpdateLayout();
    }

    private void InvalidateAnalysisForInteraction()
    {
        _analysisAutoRefreshTimer?.Stop();
        _renderer.ClearAnalysis();
    }

    private void BeginSwapChainZoomPreview()
    {
        if (!_isZoomPreviewActive)
        {
            InvalidateAnalysisForInteraction();
        }
        _isZoomPreviewActive = true;
        _zoomRenderCts?.Cancel();
    }

    private void EndSwapChainZoomPreview() => _isZoomPreviewActive = false;

    private void SetLayoutScrollOverride(double scrollX, double scrollY)
    {
        _layoutScrollX = scrollX;
        _layoutScrollY = scrollY;
    }

    private void ClearLayoutScrollOverride()
    {
        _layoutScrollX = null;
        _layoutScrollY = null;
    }

    private bool HasPendingLayoutScrollMismatch()
    {
        if (_layoutScrollX is not double scrollX || _layoutScrollY is not double scrollY || ImageScroller is null)
        {
            return false;
        }

        return Math.Abs(ImageScroller.HorizontalOffset - scrollX) > 1.0
            || Math.Abs(ImageScroller.VerticalOffset - scrollY) > 1.0;
    }

    private void ReapplyLayoutScrollOverride()
    {
        if (_layoutScrollX is not double scrollX || _layoutScrollY is not double scrollY || ImageScroller is null)
        {
            return;
        }

        ImageScroller.ChangeView(scrollX, scrollY, null, disableAnimation: true);
    }
}
