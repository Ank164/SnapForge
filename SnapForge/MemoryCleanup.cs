using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace SnapForge
{
    /// <summary>
    /// Gives memory back after heavy work. A tray app that sits idle never allocates, so the .NET GC never runs and
    /// memory from earlier captures stays committed, including the unmanaged memory behind WPF bitmaps, which is
    /// only freed when their finalizers run.
    /// </summary>
    public static class MemoryCleanup
    {
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

        public static void Collect(bool trimWorkingSet)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();   // releases native bitmap memory held by WPF objects
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            if (trimWorkingSet) SetProcessWorkingSetSize(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
        }
    }
}
