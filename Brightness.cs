using System.Management;

namespace SurfaceKeyboard;

/// <summary>Mengatur kecerahan layar internal (laptop/tablet) lewat WMI.</summary>
internal static class Brightness
{
    public static int? Get()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementBaseObject o in searcher.Get())
                return Convert.ToInt32(o["CurrentBrightness"]);
        }
        catch
        {
            // WMI tidak tersedia (mis. monitor eksternal)
        }
        return null;
    }

    public static bool Set(int percent)
    {
        try
        {
            percent = Math.Clamp(percent, 0, 100);
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject o in searcher.Get())
                o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void Change(int delta)
    {
        var current = Get();
        if (current is null) return;
        Set(current.Value + delta);
    }
}
