using HdrImageViewer.Rendering;
using HdrImageViewer.Services;
using Microsoft.UI.Xaml.Controls;

namespace HdrImageViewer.Pages;

public sealed partial class HomePage
{
    private void LocalizePreviewScopes()
    {
        var emptyText = Localization.GetString("HistogramEmptyText.Text");
        var waveform = Localization.GetString("ScopeWaveform");
        var parade = Localization.GetString("ScopeRgbParade");
        var vectorscope = Localization.GetString("ScopeVectorscope");

        HistogramScopeExpander.Header = Localization.GetString("HistogramTitle.Text");
        WaveformScopeExpander.Header = waveform;
        ParadeScopeExpander.Header = parade;
        VectorscopeExpander.Header = vectorscope;

        WaveformPlot.Configure(PreviewScopePlot.ScopeKind.Waveform, waveform, emptyText);
        ParadePlot.Configure(PreviewScopePlot.ScopeKind.Parade, parade, emptyText);
        VectorscopePlot.Configure(PreviewScopePlot.ScopeKind.Vectorscope, vectorscope, emptyText);
    }

    private LuminanceSnapshot? GetCurrentAnalysisSnapshot()
    {
        var snapshot = _renderer.AnalysisSnapshot;
        return snapshot is not null && snapshot.Version == _renderer.PreviewVersion ? snapshot : null;
    }

    private void PreviewScope_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (sender.Content is PreviewScopePlot plot)
        {
            plot.SetData(GetCurrentAnalysisSnapshot()?.Scopes);
        }
    }

    private void DrawPreviewScopes()
    {
        var data = GetCurrentAnalysisSnapshot()?.Scopes;
        if (WaveformScopeExpander.IsExpanded)
        {
            WaveformPlot.SetData(data);
        }

        if (ParadeScopeExpander.IsExpanded)
        {
            ParadePlot.SetData(data);
        }

        if (VectorscopeExpander.IsExpanded)
        {
            VectorscopePlot.SetData(data);
        }
    }
}
