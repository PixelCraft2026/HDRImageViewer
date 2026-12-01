using System.Runtime.InteropServices;
using HdrImageViewer.Rendering;

namespace HdrImageViewer.Services;

internal static class WindowsDisplaySdrWhiteLevel
{
    private const uint OnlyActivePaths = 2;
    private const int ErrorInsufficientBuffer = 122;
    private const uint GetSourceName = 1;
    private const uint GetSdrWhiteLevel = 11;

    public static double? TryReadNits(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        // Display topology can change between sizing and reading the buffers.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(OnlyActivePaths, out var pathCount, out var modeCount) != 0
                || pathCount == 0 || modeCount == 0)
            {
                return null;
            }

            var paths = new DisplayPath[pathCount];
            var modes = new DisplayMode[modeCount];
            var result = QueryDisplayConfig(OnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == ErrorInsufficientBuffer)
            {
                continue;
            }

            if (result != 0)
            {
                return null;
            }

            for (var index = 0; index < pathCount; index++)
            {
                var path = paths[index];
                var source = new SourceDeviceName
                {
                    Header = new DeviceInfoHeader(GetSourceName, Marshal.SizeOf<SourceDeviceName>(), path.Source.AdapterId, path.Source.Id),
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0
                    || !string.Equals(source.GdiDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var white = new SdrWhiteLevel
                {
                    Header = new DeviceInfoHeader(GetSdrWhiteLevel, Marshal.SizeOf<SdrWhiteLevel>(), path.Target.AdapterId, path.Target.Id),
                };
                if (DisplayConfigGetDeviceInfo(ref white) == 0 && white.Level != 0)
                {
                    // The CCD value is in thousandths of the nominal 80-nit reference.
                    return white.Level * (HdrColorMath.ReferenceWhiteNits / 1000.0);
                }
            }

            return null;
        }

        return null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DisplayPath[] paths,
        ref uint modeCount, [Out] DisplayMode[] modes, IntPtr topologyId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName request);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int DisplayConfigGetDeviceInfo(ref SdrWhiteLevel request);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourcePath
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeIndex;
        public uint Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TargetPath
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeIndex;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshRateNumerator;
        public uint RefreshRateDenominator;
        public uint ScanLineOrdering;
        public int Available;
        public uint Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayPath
    {
        public SourcePath Source;
        public TargetPath Target;
        public uint Flags;
    }

    // DISPLAYCONFIG_MODE_INFO is 64 bytes on Windows x64. Only path data is inspected.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DisplayMode { }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader(uint type, int size, Luid adapterId, uint id)
    {
        public uint Type = type;
        public int Size = size;
        public Luid AdapterId = adapterId;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceDeviceName
    {
        public DeviceInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string? GdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdrWhiteLevel
    {
        public DeviceInfoHeader Header;
        public uint Level;
    }
}
