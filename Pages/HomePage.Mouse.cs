using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace HdrImageViewer.Pages;

public sealed partial class HomePage
{
    private const double MouseDragThreshold = 3;
    private const double SideNavigationHoverPadding = 32;

    private Point? _previewMousePosition;
    private double _wheelNavigateAccumulator;
    private uint? _imageMousePointerId;
    private Point _imageMouseDownPosition;
    private bool _imageMouseMoved;
    private bool _isPanning;
    private bool _panFramePending;
    private double _panStartScrollOffsetX;
    private double _panStartScrollOffsetY;

    private async void PreviewSurface_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            if (!ViewModel.HasImage)
            {
                return;
            }

            var point = e.GetCurrentPoint(PreviewSurface);
            var delta = point.Properties.MouseWheelDelta;
            if (delta == 0 || point.Properties.IsHorizontalMouseWheel)
            {
                return;
            }

            // Consume the wheel before ScrollViewer applies its own scroll or zoom.
            e.Handled = true;
            if (_isPanning)
            {
                return;
            }

            CancelMouseImageGesture();
            if (IsKeyDown(VirtualKey.Control) || _settings.MouseWheelBehavior == Services.MouseWheelBehavior.ZoomImage)
            {
                SetPendingZoomAnchor(point.Position);
                await ZoomByFactorAsync(Math.Pow(1.06, delta / 120.0), deferRender: true);
            }
            else
            {
                _wheelNavigateAccumulator += delta;
                if (Math.Abs(_wheelNavigateAccumulator) >= 120)
                {
                    var direction = _wheelNavigateAccumulator < 0 ? 1 : -1;
                    _wheelNavigateAccumulator = 0;
                    await NavigateFolderImageAsync(direction);
                }
            }
        }
        catch (Exception ex)
        {
            HandleUnexpectedUiException(ex);
        }
    }

    private void PreviewSurface_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        UpdateSideNavigationPointer(e);

    private void PreviewSurface_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            _previewMousePosition = null;
            UpdateSideNavigationVisibility();
        }
    }

    private void PreviewSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        UpdateSideNavigationPointer(e);
        if (!e.Handled)
        {
            UpdatePixelSample(e);
            ShowViewerChromeTemporarily();
        }
    }

    private void UpdateSideNavigationPointer(PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            _previewMousePosition = e.GetCurrentPoint(PreviewSurface).Position;
            UpdateSideNavigationVisibility();
        }
    }

    private void UpdateSideNavigationVisibility()
    {
        var width = PreviewSurface.ActualWidth;
        var height = PreviewSurface.ActualHeight;
        var position = _previewMousePosition.GetValueOrDefault();
        var canShow = _previewMousePosition.HasValue && _imageMousePointerId is null
            && position.X >= 0 && position.X < width && position.Y >= 0 && position.Y < height;
        var distanceFromCenter = Math.Abs(position.Y - height / 2);

        SidePreviousImageButton.Visibility = BoolToVisibility(canShow && SidePreviousImageButton.IsEnabled
            && position.X <= SidePreviousImageButton.Margin.Left + SidePreviousImageButton.Width + SideNavigationHoverPadding
            && distanceFromCenter <= SidePreviousImageButton.Height / 2 + SideNavigationHoverPadding);
        SideNextImageButton.Visibility = BoolToVisibility(canShow && SideNextImageButton.IsEnabled
            && width - position.X <= SideNextImageButton.Margin.Right + SideNextImageButton.Width + SideNavigationHoverPadding
            && distanceFromCenter <= SideNextImageButton.Height / 2 + SideNavigationHoverPadding);
    }

    private void ImageSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!ViewModel.HasImage || _isCropModeEnabled || _imageMousePointerId is not null)
        {
            return;
        }

        var point = e.GetCurrentPoint(PreviewSurface);
        // Native touch and pen gestures continue through ScrollViewer.
        if (point.PointerDeviceType != PointerDeviceType.Mouse
            || point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || !ImageSurface.CapturePointer(e.Pointer))
        {
            return;
        }

        _imageMousePointerId = e.Pointer.PointerId;
        _imageMouseDownPosition = point.Position;
        _imageMouseMoved = false;
        UpdateSideNavigationVisibility();
        e.Handled = true;
    }

    private void ImageSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _imageMousePointerId)
        {
            return;
        }

        e.Handled = true;

        var position = e.GetCurrentPoint(PreviewSurface).Position;
        var dx = _imageMouseDownPosition.X - position.X;
        var dy = _imageMouseDownPosition.Y - position.Y;
        if (!_imageMouseMoved)
        {
            if (Math.Abs(dx) < MouseDragThreshold && Math.Abs(dy) < MouseDragThreshold)
            {
                return;
            }

            _imageMouseMoved = true;
            CommitNativeZoom();
            if (ImageViewport.Width - PreviewSurface.ActualWidth <= 1
                && ImageViewport.Height - PreviewSurface.ActualHeight <= 1)
            {
                return;
            }

            _actualSizeCts?.Cancel();
            _targetZoomScale = _zoomScale;
            StopZoomAnimation();
            _zoomRenderCts?.Cancel();
            EndSwapChainZoomPreview();
            _panStartScrollOffsetX = _layoutScrollX ?? ImageScroller.HorizontalOffset;
            _panStartScrollOffsetY = _layoutScrollY ?? ImageScroller.VerticalOffset;
            _isPanning = true;
            InvalidateAnalysisForInteraction();
            ShowViewerChromeTemporarily();
            CompositionTarget.Rendering += MousePan_Rendering;
        }

        if (!_isPanning)
        {
            return;
        }

        SetMousePanOffsets(dx, dy);
    }

    private void SetMousePanOffsets(double dx, double dy)
    {
        var x = Math.Clamp(_panStartScrollOffsetX + dx, 0, Math.Max(0, ImageViewport.Width - PreviewSurface.ActualWidth));
        var y = Math.Clamp(_panStartScrollOffsetY + dy, 0, Math.Max(0, ImageViewport.Height - PreviewSurface.ActualHeight));
        if (_layoutScrollX != x || _layoutScrollY != y)
        {
            SetLayoutScrollOverride(x, y);
            _panFramePending = true;
        }
    }

    private void MousePan_Rendering(object? sender, object args)
    {
        if (!_panFramePending)
        {
            return;
        }

        // The GPU uses the latest offset directly. Native scrolling is needed
        // during the gesture only when XAML itself is displaying the image.
        if (FallbackImage.Visibility == Visibility.Visible || _isCompanionMediaPlaybackActive)
        {
            ReapplyLayoutScrollOverride();
        }

        _panFramePending = !TryPresentInteractionViewport();
    }

    private async void ImageSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _imageMousePointerId)
        {
            return;
        }

        var point = e.GetCurrentPoint(PreviewSurface);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        if (_isPanning)
        {
            SetMousePanOffsets(_imageMouseDownPosition.X - point.Position.X,
                _imageMouseDownPosition.Y - point.Position.Y);
        }

        var clicked = !_imageMouseMoved
            && Math.Abs(point.Position.X - _imageMouseDownPosition.X) < MouseDragThreshold
            && Math.Abs(point.Position.Y - _imageMouseDownPosition.Y) < MouseDragThreshold;
        FinishMouseImageGesture(e);
        UpdateSideNavigationPointer(e);
        if (!clicked || !ViewModel.HasImage || _isCropModeEnabled)
        {
            return;
        }

        try
        {
            CommitNativeZoom();
            if ((_isFitZoom || _zoomTargetFit) && _actualSizeCts is null)
            {
                await ApplyActualSizeAsync(point.Position);
            }
            else
            {
                AnimateZoomToMode(fill: false);
            }
        }
        catch (Exception ex)
        {
            HandleUnexpectedUiException(ex);
        }
    }

    private void ImageSurface_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId == _imageMousePointerId)
        {
            FinishMouseImageGesture(e);
        }
    }

    private void FinishMouseImageGesture(PointerRoutedEventArgs e)
    {
        var wasPanning = _isPanning;
        e.Handled = true;
        CancelMouseImageGesture();
        if (wasPanning)
        {
            _ = FinishPanAsync();
        }
    }

    private async Task FinishPanAsync()
    {
        await PresentViewportAsync(_lifetimeToken);
        QueueFullResolutionUpgradeIfNeeded();
        ScheduleAnalysisAutoRefresh();
    }

    private void CancelMouseImageGesture()
    {
        if (_imageMousePointerId is null)
        {
            return;
        }

        _imageMousePointerId = null;
        if (_isPanning)
        {
            CompositionTarget.Rendering -= MousePan_Rendering;
            _panFramePending = false;
            _isPanning = false;
            ReapplyLayoutScrollOverride();
        }
        ImageSurface.ReleasePointerCaptures();
    }
}
