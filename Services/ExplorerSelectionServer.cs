using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.UI.Dispatching;

namespace HdrImageViewer.Services;

// The portable app's Open verb hands the complete Explorer selection to a local COM server.
internal static class ExplorerSelectionServer
{
    internal const string LaunchArgument = "--explorer-open";
    private static readonly Guid ClassId = new("B692C483-8107-498A-95A2-DB11D6711D6B");
    private const uint LocalServer = 4;
    private const uint SingleUse = 0;
    private const short FileDropFormat = 15; // CF_HDROP

    internal static void ReceiveSelection(Action<IReadOnlyList<string>> open, Action exit)
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(45);
        timer.IsRepeating = false;
        uint registration = 0;

        void Complete()
        {
            timer.Stop();
            _ = CoRevokeClassObject(registration);
        }

        var factory = new ClassFactory(paths => dispatcher.TryEnqueue(() =>
        {
            Complete();
            open(paths);
        }));

        Marshal.ThrowExceptionForHR(CoRegisterClassObject(ClassId, factory, LocalServer, SingleUse, out registration));
        timer.Tick += (_, _) =>
        {
            Complete();
            exit();
        };
        timer.Start();
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoRegisterClassObject(in Guid classId, IExplorerClassFactory factory,
        uint classContext, uint flags, out uint registration);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoRevokeClassObject(uint registration);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr drop, uint index, StringBuilder? path, uint capacity);

    private static List<string> ReadPaths(IDataObject data)
    {
        var format = new FORMATETC
        {
            cfFormat = FileDropFormat,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = TYMED.TYMED_HGLOBAL,
        };
        data.GetData(ref format, out var medium);
        try
        {
            var paths = new List<string>();
            var drop = medium.unionmember;
            var count = DragQueryFileW(drop, uint.MaxValue, null, 0);
            var path = new StringBuilder();
            for (uint index = 0; index < count; index++)
            {
                var length = DragQueryFileW(drop, index, null, 0);
                path.EnsureCapacity(checked((int)length + 1));
                if (DragQueryFileW(drop, index, path, (uint)path.Capacity) > 0)
                {
                    paths.Add(path.ToString());
                }
            }

            return paths;
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class ClassFactory(Func<IReadOnlyList<string>, bool> open) : IExplorerClassFactory
    {
        int IExplorerClassFactory.CreateInstance(IntPtr outer, in Guid requestedInterface, out IntPtr instance)
        {
            instance = IntPtr.Zero;
            if (outer != IntPtr.Zero)
            {
                return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
            }

            var unknown = Marshal.GetIUnknownForObject(new DropTarget(open));
            try
            {
                return Marshal.QueryInterface(unknown, requestedInterface, out instance);
            }
            finally
            {
                _ = Marshal.Release(unknown);
            }
        }

        int IExplorerClassFactory.LockServer(bool shouldLock) => 0;
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class DropTarget(Func<IReadOnlyList<string>, bool> open) : IExplorerDropTarget
    {
        int IExplorerDropTarget.DragEnter(IDataObject data, uint keyState, ExplorerPoint point, ref uint effect) => 0;

        int IExplorerDropTarget.DragOver(uint keyState, ExplorerPoint point, ref uint effect) => 0;

        int IExplorerDropTarget.DragLeave() => 0;

        int IExplorerDropTarget.Drop(IDataObject data, uint keyState, ExplorerPoint point, ref uint effect)
        {
            effect = 0;
            try
            {
                var paths = ReadPaths(data);
                return paths.Count > 0 && open(paths) ? 0 : unchecked((int)0x80004005); // E_FAIL
            }
            catch (COMException ex)
            {
                return ex.HResult;
            }
        }
    }
}

[ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IExplorerClassFactory
{
    [PreserveSig]
    int CreateInstance(IntPtr outer, in Guid requestedInterface, out IntPtr instance);

    [PreserveSig]
    int LockServer([MarshalAs(UnmanagedType.Bool)] bool shouldLock);
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct ExplorerPoint(int X, int Y);

[ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IExplorerDropTarget
{
    [PreserveSig]
    int DragEnter(IDataObject data, uint keyState, ExplorerPoint point, ref uint effect);

    [PreserveSig]
    int DragOver(uint keyState, ExplorerPoint point, ref uint effect);

    [PreserveSig]
    int DragLeave();

    [PreserveSig]
    int Drop(IDataObject data, uint keyState, ExplorerPoint point, ref uint effect);
}
