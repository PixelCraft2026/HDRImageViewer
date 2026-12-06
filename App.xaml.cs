using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using HdrImageViewer.Services;
using Windows.ApplicationModel.Activation;
using Windows.Storage;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace HdrImageViewer;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private readonly List<MainWindow> _viewerWindows = [];

    internal static App CurrentApp => (App)Current;

    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        Services.Localization.ApplyLanguagePreference(Services.AppSettingsService.Current.Language);

        InitializeComponent();
        HighContrastAdjustment = ApplicationHighContrastAdjustment.Auto;
        UnhandledException += App_UnhandledException;
        AppDomain.CurrentDomain.UnhandledException += AppDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
    }

    private static void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        WriteCrashLog($"XAML unhandled exception: {e.Exception}");
    }

    private static void AppDomain_UnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        WriteCrashLog($"AppDomain unhandled exception, terminating={e.IsTerminating}: {e.ExceptionObject}");
    }

    private static void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog($"Unobserved task exception: {e.Exception}");
    }

    internal static void LogUnhandledUiException(string context, Exception exception)
    {
        WriteCrashLog($"{context}: {exception}");
    }

    private static void WriteCrashLog(string message)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HdrImageViewer",
                "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(
                logPath,
                $"[{DateTimeOffset.Now:O}] {message}\n");
        }
        catch
        {
        }
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        if (Environment.GetCommandLineArgs().Skip(1).Contains(ExplorerSelectionServer.LaunchArgument, StringComparer.Ordinal))
        {
            try
            {
                ExplorerSelectionServer.ReceiveSelection(OpenViewerWindow, Exit);
            }
            catch (Exception ex)
            {
                WriteCrashLog($"Could not register the Explorer open verb: {ex}");
                Exit();
            }

            return;
        }

        AppActivationArguments? activationArgs = null;
        try
        {
            activationArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
        }
        catch (Exception ex)
        {
            WriteCrashLog($"Could not read app activation arguments: {ex}");
        }

        var paths = GetActivationFilePaths(args, activationArgs);
        if (activationArgs?.Kind == ExtendedActivationKind.File || paths.Count == 0)
        {
            OpenViewerWindow(paths);
            return;
        }

        foreach (var path in paths)
        {
            OpenViewerWindow(path);
        }
    }

    internal void OpenViewerWindow(string? filePath = null) =>
        OpenViewerWindow(filePath is null ? [] : [filePath]);

    private void OpenViewerWindow(IReadOnlyList<string> paths)
    {
        var window = new MainWindow(paths);
        _viewerWindows.Add(window);
        window.Closed += ViewerWindow_Closed;
        window.Activate();
    }

    internal string[] GetOpenImagePaths() => _viewerWindows
        .Select(window => window.CurrentOpenFilePath)
        .OfType<string>()
        .Where(File.Exists)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    internal void CloseViewerWindows()
    {
        foreach (var window in _viewerWindows.ToArray())
        {
            window.Close();
        }
    }

    private void ViewerWindow_Closed(object sender, WindowEventArgs args)
    {
        var window = (MainWindow)sender;
        window.Closed -= ViewerWindow_Closed;
        _viewerWindows.Remove(window);
    }

    private static IReadOnlyList<string> ExtractActivatedFilePaths(AppActivationArguments? appActivationArgs)
    {
        try
        {
            if (appActivationArgs?.Kind == ExtendedActivationKind.File
                && appActivationArgs.Data is IFileActivatedEventArgs fileArgs)
            {
                return fileArgs.Files
                    .OfType<StorageFile>()
                    .Select(file => file.Path)
                    .Where(IsExistingPath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (appActivationArgs?.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launchData)
            {
                var parsed = ParseCommandLinePaths(launchData.Arguments);
                if (parsed.Count > 0)
                {
                    return parsed;
                }
            }
        }
        catch (Exception ex)
        {
            WriteCrashLog($"File activation argument parsing failed: {ex}");
        }

        return [];
    }

    private static IReadOnlyList<string> GetActivationFilePaths(
        Microsoft.UI.Xaml.LaunchActivatedEventArgs launchArgs, AppActivationArguments? activationArgs)
    {
        var extracted = ExtractActivatedFilePaths(activationArgs);
        if (extracted.Count > 0)
        {
            return extracted;
        }

        var launchPaths = ParseCommandLinePaths(launchArgs.Arguments);
        if (launchPaths.Count > 0)
        {
            return launchPaths;
        }

        return Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(IsExistingPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IReadOnlyList<string> ParseCommandLinePaths(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return [];
        }

        try
        {
            return SplitCommandLine(arguments)
                .Where(IsExistingPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            WriteCrashLog($"Launch argument parsing failed: {ex}");
            return [];
        }
    }

    private static IEnumerable<string> SplitCommandLine(string arguments)
    {
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        foreach (var ch in arguments)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static bool IsExistingPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.ProcessPath)
                && string.Equals(Path.GetFullPath(path), Path.GetFullPath(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        catch
        {
        }

        var extension = Path.GetExtension(path);
        return !string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase);
    }
}
