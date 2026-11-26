using System;
using System.Runtime;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

/// <summary>
/// Compacts the managed heap and asks Windows to release unused working-set pages
/// when the app settles into the system tray or finishes a showcase session.
/// </summary>
public static class MemoryTrimmer
{
    public static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            Native.SetProcessWorkingSetSizeEx(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        }
        catch { }
    }
}
