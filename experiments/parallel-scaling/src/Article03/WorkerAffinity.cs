using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class WorkerAffinity
{
    public static int[] GetProcessors(int? workers = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Worker pinning requires Windows.");
        if (GetActiveProcessorGroupCount() != 1)
            throw new PlatformNotSupportedException("Worker pinning requires one processor group.");
        if (!GetProcessAffinityMask(GetCurrentProcess(), out nuint mask, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        int[] processors = Enumerable.Range(0, IntPtr.Size * 8).Where(cpu => (mask & ((nuint)1 << cpu)) != 0).ToArray();
        if (workers is not null && processors.Length != workers)
            throw new ArgumentException("Pinned worker count must match the eligible logical processor count.");
        return processors;
    }

    public static void RunPinned(int processor, Action work)
    {
        nint thread = GetCurrentThread();
        nuint mask = (nuint)1 << processor;
        nuint previous = SetThreadAffinityMask(thread, mask);
        if (previous == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            VerifyProcessor(processor);
            work();
            VerifyProcessor(processor);
        }
        finally
        {
            if (SetThreadAffinityMask(thread, previous) == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public static int CurrentProcessor() => OperatingSystem.IsWindows() ? checked((int)GetCurrentProcessorNumber()) : -1;

    private static void VerifyProcessor(int processor)
    {
        if (CurrentProcessor() != processor)
            throw new InvalidOperationException("The worker did not run on its assigned logical processor.");
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessAffinityMask(nint process, out nuint processMask, out nuint systemMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint SetThreadAffinityMask(nint thread, nuint mask);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessorNumber();
}
