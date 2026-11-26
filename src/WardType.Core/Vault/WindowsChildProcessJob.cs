using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WardType.Core.Vault;

/// <summary>
/// Process-wide Windows Job Object configured with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>.
/// Every child <c>bw.exe</c> process assigned to this job is guaranteed by the Windows kernel
/// to terminate immediately whenever WardType exits—whether via normal quit, crash, or Task Manager kill.
/// No-op on non-Windows platforms.
/// </summary>
internal static class WindowsChildProcessJob
{
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectExtendedLimitInformationClass = 9;

    private static readonly nint JobHandle = CreateKillOnCloseJob();

    public static void Attach(Process process)
    {
        if (!OperatingSystem.IsWindows() || JobHandle == nint.Zero)
            return;

        try
        {
            if (!process.HasExited)
            {
                AssignProcessToJobObject(JobHandle, process.Handle);
            }
        }
        catch
        {
            // Process may already have exited or host environment restricts nested jobs.
        }
    }

    internal static SafeFileHandle CreateWorkerJob() => new(CreateKillOnCloseJob(), ownsHandle: true);

    internal static bool TryAttach(SafeFileHandle job, SafeProcessHandle process) =>
        !job.IsInvalid && AssignProcessToJobObject(job.DangerousGetHandle(), process.DangerousGetHandle());

    private static nint CreateKillOnCloseJob()
    {
        if (!OperatingSystem.IsWindows())
            return nint.Zero;

        nint handle = CreateJobObjectW(nint.Zero, null);
        if (handle == nint.Zero)
            return nint.Zero;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        nint ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformationClass, ptr, (uint)size))
            {
                CloseHandle(handle);
                return nint.Zero;
            }
            return handle;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        nint hJob,
        int jobObjectInformationClass,
        nint lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint hJob, nint hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);
}
