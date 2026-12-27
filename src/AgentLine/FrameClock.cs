using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AgentLine;

/// <summary>
/// When the frame WPF is preparing now will be on screen: the next display refresh, from
/// Windows' compositor timing (DwmGetCompositionTimingInfo). Times are in ms on the
/// Stopwatch clock, which is the one Windows uses for that timing too.
/// </summary>
internal static class FrameClock
{
    private const int TimingInfoSize = 292;   // sizeof(DWM_TIMING_INFO)
    private static readonly byte[] TimingInfo = new byte[TimingInfoSize];

    // Length of one display refresh, from the last NextFrameMs call (60 Hz until then).
    public static double PeriodMs { get; private set; } = 1000.0 / 60;

    // The compositor's timing describes the main screen (on a second screen with another
    // refresh rate it would be wrong), so it's used only for windows on the main screen.
    public static bool AppliesTo(Visual visual)
    {
        if (PresentationSource.FromVisual(visual) is not HwndSource source)
            return false;
        IntPtr monitor = MonitorFromWindow(source.Handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) && (info.Flags & MonitorInfoPrimary) != 0;
    }

    public static double NextFrameMs(bool useRefresh)
    {
        long now = Stopwatch.GetTimestamp();
        if (!useRefresh)
            return now * 1000.0 / Stopwatch.Frequency;
        BitConverter.TryWriteBytes(TimingInfo.AsSpan(0, 4), (uint)TimingInfoSize);
        if (DwmGetCompositionTimingInfo(IntPtr.Zero, TimingInfo) != 0)
            return now * 1000.0 / Stopwatch.Frequency;
        long period = BitConverter.ToInt64(TimingInfo, 12);   // qpcRefreshPeriod
        long lastRefresh = BitConverter.ToInt64(TimingInfo, 28);   // qpcVBlank
        if (period <= 0)
            return now * 1000.0 / Stopwatch.Frequency;
        PeriodMs = period * 1000.0 / Stopwatch.Frequency;
        long next = lastRefresh + ((now - lastRefresh) / period + 1) * period;
        return next * 1000.0 / Stopwatch.Frequency;
    }

    private const uint MonitorDefaultToNearest = 2;
    private const int MonitorInfoPrimary = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RectInt Monitor, Work;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectInt { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, byte[] info);
}
