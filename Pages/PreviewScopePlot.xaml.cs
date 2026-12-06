using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using HdrImageViewer.Rendering;
using HdrImageViewer.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace HdrImageViewer.Pages;

public sealed partial class PreviewScopePlot : UserControl
{
    internal enum ScopeKind { Waveform, Parade, Vectorscope }

    private sealed record ScopeRaster(ElementTheme Theme, WriteableBitmap Bitmap);

    private static readonly Color[] LightScopeColors =
    [Color.FromArgb(255, 186, 63, 70), Color.FromArgb(255, 25, 130, 85), Color.FromArgb(255, 37, 100, 164)];

    private static readonly Color[] DarkScopeColors =
    [Color.FromArgb(255, 241, 107, 112), Color.FromArgb(255, 84, 186, 131), Color.FromArgb(255, 99, 164, 237)];

    private static readonly Vector2 SkinToneDirection = Vector2.Normalize(new Vector2(-0.545f, 0.839f));

    private static readonly (string Label, Vector3 Signal, Color Light, Color Dark)[] VectorscopeTargets =
    [
        ("R", new Vector3(.75f, 0, 0), LightScopeColors[0], DarkScopeColors[0]),
        ("Mg", new Vector3(.75f, 0, .75f), Color.FromArgb(255, 168, 62, 142), Color.FromArgb(255, 227, 138, 201)),
        ("B", new Vector3(0, 0, .75f), LightScopeColors[2], DarkScopeColors[2]),
        ("Cy", new Vector3(0, .75f, .75f), Color.FromArgb(255, 9, 125, 134), Color.FromArgb(255, 101, 198, 206)),
        ("G", new Vector3(0, .75f, 0), LightScopeColors[1], DarkScopeColors[1]),
        ("Yl", new Vector3(.75f, .75f, 0), Color.FromArgb(255, 130, 99, 0), Color.FromArgb(255, 230, 200, 106)),
    ];

    private ScopeKind _kind;
    private PreviewScopes? _data;
    private ScopeRaster? _raster;

    public PreviewScopePlot()
    {
        InitializeComponent();
    }

    internal void Configure(ScopeKind kind, string label, string emptyText)
    {
        if (_kind != kind)
        {
            _kind = kind;
            _raster = null;
        }

        AutomationProperties.SetName(PreviewScopeCanvas, label);
        PreviewScopeEmptyText.Text = emptyText;
        SkinToneLabel.Text = Localization.GetString("ScopeSkinTone");
        SkinToneLegend.Visibility = kind == ScopeKind.Vectorscope ? Visibility.Visible : Visibility.Collapsed;
        Draw();
    }

    internal void SetData(PreviewScopes? data)
    {
        if (_data != data)
        {
            _data = data;
            _raster = null;
        }

        Draw();
    }

    private void PreviewScope_SizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    private void PreviewScope_ActualThemeChanged(FrameworkElement sender, object args) => Draw();

    private void Draw()
    {
        if (PreviewScopeCanvas is null || PreviewScopeEmptyText is null || PreviewScopeScaleText is null || SkinToneSwatch is null)
        {
            return;
        }

        var theme = PreviewScopeCanvas.ActualTheme;
        var dark = theme == ElementTheme.Dark;
        var hasData = _data is { Count: > 0 };
        PreviewScopeEmptyText.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
        PreviewScopeScaleText.Text = _kind == ScopeKind.Vectorscope
            ? "BT.709 Cb / Cr"
            : hasData
                ? Localization.GetString("HistogramSdrWhiteFormat", $"{_data!.SdrWhiteNits:0.#}")
                : Localization.GetString("HistogramWhiteText.Text");

        PreviewScopeCanvas.Children.Clear();
        if (_kind == ScopeKind.Vectorscope)
        {
            SkinToneSwatch.Stroke = new SolidColorBrush(dark
                ? Color.FromArgb(255, 219, 164, 119)
                : Color.FromArgb(255, 161, 106, 53));
        }

        if (!hasData || PreviewScopeCanvas.ActualWidth < 110 || PreviewScopeCanvas.ActualHeight < 60)
        {
            return;
        }

        var colors = dark ? DarkScopeColors : LightScopeColors;
        if (_raster is not { } raster || raster.Theme != theme)
        {
            var trace = dark ? Color.FromArgb(255, 161, 203, 247) : Color.FromArgb(255, 28, 91, 151);
            raster = new ScopeRaster(theme, CreateScopeBitmap(_data!, _kind, trace, colors, dark));
            _raster = raster;
        }

        if (_kind == ScopeKind.Vectorscope)
        {
            DrawVectorscope(raster.Bitmap, dark);
        }
        else
        {
            DrawWaveform(raster.Bitmap, _kind == ScopeKind.Parade, _data!, colors);
        }
    }

    private void DrawWaveform(WriteableBitmap bitmap, bool parade, PreviewScopes data, Color[] colors)
    {
        const double left = 43;
        const double top = 9;
        var right = PreviewScopeCanvas.ActualWidth - 4;
        var bottom = PreviewScopeCanvas.ActualHeight - (parade ? 24 : 10);
        var width = right - left;
        var height = bottom - top;
        var grid = PreviewScopeSurface.BorderBrush;
        var text = PreviewScopeScaleText.Foreground;
        var whiteNits = data.SdrWhiteNits;

        void DrawLevel(double position, string label, bool isWhite = false, bool dashed = false)
        {
            var y = bottom - (height * position);
            AddScopeLine(left, y, right, y, isWhite ? text : grid, dashed);
            AddScopeLabel(label, left - 5, y, text, rightAligned: true);
        }

        DrawLevel(0, "0");
        if (data.IncludesHdrRange)
        {
            DrawLevel(0.5, $"{whiteNits:0.#}", isWhite: true);
            for (var stop = 2; stop <= 6; stop += 2)
            {
                DrawLevel(0.5 + stop / 12.0, $"+{stop} EV", dashed: stop < 6);
            }
        }
        else
        {
            var halfWhite = whiteNits * 0.5f;
            DrawLevel(LuminanceSnapshot.ChannelPosition(halfWhite, whiteNits, includeHdrRange: false), $"{halfWhite:0.#}");
            DrawLevel(1, $"{whiteNits:0.#}", isWhite: true);
        }

        var divisions = parade ? 3 : 4;
        for (var index = 0; index <= divisions; index++)
        {
            var x = left + (width * index / divisions);
            AddScopeLine(x, top, x, bottom, grid);
        }

        AddScopeImage(bitmap, left, top, width, height);
        if (parade)
        {
            string[] labels = ["R", "G", "B"];
            for (var index = 0; index < labels.Length; index++)
            {
                AddScopeLabel(labels[index], left + width * (index + 0.5) / labels.Length, bottom + 13,
                    new SolidColorBrush(colors[index]));
            }
        }
    }

    private void DrawVectorscope(WriteableBitmap bitmap, bool dark)
    {
        var x = PreviewScopeCanvas.ActualWidth / 2;
        var y = PreviewScopeCanvas.ActualHeight / 2;
        var radius = Math.Min(x, y) - 13;
        var labelRadius = radius + 7;
        var grid = PreviewScopeSurface.BorderBrush;

        AddScopeCircle(x, y, radius, grid);
        AddScopeCircle(x, y, radius / 2, grid);
        AddScopeLine(x - radius, y, x + radius, y, grid);
        AddScopeLine(x, y - radius, x, y + radius, grid);
        AddScopeImage(bitmap, x - radius, y - radius, radius * 2, radius * 2);
        AddScopeLine(x, y, x + SkinToneDirection.X * radius, y - SkinToneDirection.Y * radius,
            SkinToneSwatch.Stroke, dashed: true, thickness: SkinToneSwatch.StrokeThickness);

        foreach (var (label, signal, lightColor, darkColor) in VectorscopeTargets)
        {
            var chroma = PreviewScopes.ChromaFromSignal(signal);
            var px = x + chroma.X * radius / PreviewScopes.ChromaExtent;
            var py = y - chroma.Y * radius / PreviewScopes.ChromaExtent;
            var direction = Vector2.Normalize(new Vector2(chroma.X, -chroma.Y));
            var brush = new SolidColorBrush(dark ? darkColor : lightColor);
            var target = new Rectangle { Width = 6, Height = 6, Stroke = brush };
            Canvas.SetLeft(target, px - 3);
            Canvas.SetTop(target, py - 3);
            PreviewScopeCanvas.Children.Add(target);
            AddScopeLabel(label, x + direction.X * labelRadius, y + direction.Y * labelRadius, brush);
        }
    }

    private void AddScopeCircle(double x, double y, double radius, Brush stroke)
    {
        var circle = new Ellipse { Width = radius * 2, Height = radius * 2, Stroke = stroke };
        Canvas.SetLeft(circle, x - radius);
        Canvas.SetTop(circle, y - radius);
        PreviewScopeCanvas.Children.Add(circle);
    }

    private void AddScopeLine(double x1, double y1, double x2, double y2, Brush stroke, bool dashed = false, double thickness = 1)
    {
        var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = stroke, StrokeThickness = thickness };
        if (dashed)
        {
            line.StrokeDashArray = new DoubleCollection { 3, 3 };
        }
        PreviewScopeCanvas.Children.Add(line);
    }

    private void AddScopeLabel(string text, double x, double y, Brush brush, bool rightAligned = false)
    {
        var label = new TextBlock { Text = text, Foreground = brush, FontSize = 11 };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(label, x - label.DesiredSize.Width * (rightAligned ? 1 : 0.5));
        Canvas.SetTop(label, y - label.DesiredSize.Height / 2);
        PreviewScopeCanvas.Children.Add(label);
    }

    private void AddScopeImage(WriteableBitmap bitmap, double x, double y, double width, double height)
    {
        var trace = new Image { Source = bitmap, Width = width, Height = height, Stretch = Stretch.Fill };
        Canvas.SetLeft(trace, x);
        Canvas.SetTop(trace, y);
        PreviewScopeCanvas.Children.Add(trace);
    }

    private static WriteableBitmap CreateScopeBitmap(PreviewScopes data, ScopeKind kind, Color trace, Color[] colors, bool dark)
    {
        var vectorscope = kind == ScopeKind.Vectorscope;
        var planeWidth = vectorscope ? PreviewScopes.VectorscopeSize : PreviewScopes.WaveformWidth;
        var height = vectorscope ? PreviewScopes.VectorscopeSize : PreviewScopes.WaveformHeight;
        int[][] planes = kind switch
        {
            ScopeKind.Parade => [data.Red, data.Green, data.Blue],
            ScopeKind.Vectorscope => [data.Chroma],
            _ => [data.Luminance],
        };
        var width = planeWidth * planes.Length;
        var pixels = new byte[width * height * 4];
        var peak = Math.Max(1, planes.Max(plane => plane.Max()));
        var minimumAlpha = vectorscope ? 96 : 56;
        for (var channel = 0; channel < planes.Length; channel++)
        {
            var channelColor = planes.Length == 3 ? colors[channel] : trace;
            var plane = planes[channel];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < planeWidth; x++)
                {
                    var count = plane[y * planeWidth + x];
                    if (count == 0)
                    {
                        continue;
                    }

                    var color = vectorscope ? VectorscopeTraceColor(x, y, dark) : channelColor;
                    var alpha = (int)(minimumAlpha + (255 - minimumAlpha) * Math.Sqrt(count / (double)peak));
                    var index = 4 * (y * width + channel * planeWidth + x);
                    pixels[index] = (byte)(color.B * alpha / 255);
                    pixels[index + 1] = (byte)(color.G * alpha / 255);
                    pixels[index + 2] = (byte)(color.R * alpha / 255);
                    pixels[index + 3] = (byte)alpha;
                }
            }
        }

        var bitmap = new WriteableBitmap(width, height);
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(pixels);
        bitmap.Invalidate();
        return bitmap;
    }

    private static Color VectorscopeTraceColor(int x, int y, bool dark)
    {
        // Chroma determines hue independently of luma. Map that hue onto a
        // readable range for each theme while leaving the center neutral.
        var signal = PreviewScopes.RgbOffsetsFromChroma(PreviewScopes.ChromaFromBin(x, y));
        var minimum = MathF.Min(signal.X, MathF.Min(signal.Y, signal.Z));
        var maximum = MathF.Max(signal.X, MathF.Max(signal.Y, signal.Z));
        var range = maximum - minimum;
        var hue = (signal - new Vector3(minimum)) / MathF.Max(range, 0.0001f);
        var neutral = new Vector3(dark ? 0.8f : 0.32f);
        var saturated = dark ? new Vector3(0.3f) + 0.7f * hue : 0.72f * hue;
        var rgb = Vector3.Lerp(neutral, saturated, Math.Clamp(2.5f * range, 0, 1)) * 255;
        return Color.FromArgb(255, (byte)rgb.X, (byte)rgb.Y, (byte)rgb.Z);
    }
}
