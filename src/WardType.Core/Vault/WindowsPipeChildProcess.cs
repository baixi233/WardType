using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WardType.Core.Vault;

[SupportedOSPlatform("windows")]
internal static class WindowsPipeChildProcess
{
    private const uint NoWindow = 0x08000000;
    private const uint Suspended = 0x00000004;
    private const uint UnicodeEnvironment = 0x00000400;
    private const uint ExtendedStartupInfo = 0x00080000;
    private const uint UseStandardHandles = 0x100;
    private const uint DuplicateSameAccess = 2;
    private const int ParentProcessAttribute = 0x00020000;
    private const int HandleListAttribute = 0x00020002;

    internal static (SafeProcessHandle Process, SafeFileHandle Job) Start(
        string path, IDictionary<string, string?> environment, SafePipeHandle childPipe)
    {
        // The suspended helper is a handle table only. Inheritable pipe handles never
        // enter WardType's handle table where unrelated launches might inherit them.
        var basic = new StartupInfoEx { Info = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() } };
        if (!CreateProcessW(path, null, 0, 0, false, NoWindow | Suspended, 0, null, ref basic, out var helperInfo))
            throw new Win32Exception();

        using var helper = new SafeProcessHandle(helperInfo.Process, ownsHandle: true);
        using var helperThread = new SafeWaitHandle(helperInfo.Thread, ownsHandle: true);
        SafeFileHandle? job = null;
        try
        {
            job = WindowsChildProcessJob.CreateWorkerJob();
            if (!WindowsChildProcessJob.TryAttach(job, helper))
                throw new Win32Exception();

            using var nul = CreateFileW("NUL", 0x40000000, 3, 0, 3, 0, 0);
            if (nul.IsInvalid) throw new Win32Exception();
            nint inheritedPipe = DuplicateInto(helper, childPipe);
            nint inheritedNul = DuplicateInto(helper, nul);
            return (Launch(path, environment, helper.DangerousGetHandle(), inheritedPipe, inheritedNul), job);
        }
        catch
        {
            job?.Dispose();
            throw;
        }
        finally
        {
            TerminateProcess(helper, 0);
        }
    }

    private static nint DuplicateInto(SafeProcessHandle helper, SafeHandle handle)
    {
        if (!DuplicateHandle(GetCurrentProcess(), handle, helper, out nint target, 0, true, DuplicateSameAccess))
            throw new Win32Exception();
        return target;
    }

    private static SafeProcessHandle Launch(
        string path, IDictionary<string, string?> environment, nint helper, nint pipe, nint nul)
    {
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref size);
        if (size == 0) throw new Win32Exception();
        nint attributes = 0;
        nint values = 0;
        nint env = 0;
        bool initialized = false;
        char[] block = CreateEnvironment(environment);
        try
        {
            attributes = Marshal.AllocHGlobal(checked((nint)size));
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size))
                throw new Win32Exception();
            initialized = true;
            values = Marshal.AllocHGlobal(3 * nint.Size);
            Marshal.WriteIntPtr(values, helper);
            Marshal.WriteIntPtr(values, nint.Size, pipe);
            Marshal.WriteIntPtr(values, 2 * nint.Size, nul);
            if (!UpdateProcThreadAttribute(attributes, 0, ParentProcessAttribute, values, (nuint)nint.Size, 0, 0) ||
                !UpdateProcThreadAttribute(attributes, 0, HandleListAttribute, values + nint.Size, (nuint)(2 * nint.Size), 0, 0))
                throw new Win32Exception();

            env = Marshal.AllocHGlobal(checked(block.Length * sizeof(char)));
            Marshal.Copy(block, 0, env, block.Length);
            var startup = new StartupInfoEx
            {
                Attributes = attributes,
                Info = new StartupInfo
                {
                    Size = Marshal.SizeOf<StartupInfoEx>(),
                    Flags = UseStandardHandles,
                    StandardInput = pipe,
                    StandardOutput = nul,
                    StandardError = nul
                }
            };
            var command = new StringBuilder($"\"{path}\" serve --hostname fd+connected://0 --nointeraction");
            if (!CreateProcessW(path, command, 0, 0, true, NoWindow | UnicodeEnvironment | ExtendedStartupInfo,
                    env, null, ref startup, out var childInfo))
                throw new Win32Exception();

            using var thread = new SafeWaitHandle(childInfo.Thread, ownsHandle: true);
            return new SafeProcessHandle(childInfo.Process, ownsHandle: true);
        }
        finally
        {
            Array.Clear(block);
            if (env != 0)
            {
                Marshal.Copy(block, 0, env, block.Length);
                Marshal.FreeHGlobal(env);
            }
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(values);
            Marshal.FreeHGlobal(attributes);
        }
    }

    private static char[] CreateEnvironment(IDictionary<string, string?> environment)
    {
        var entries = environment.Where(pair => pair.Value != null)
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var block = new char[Math.Max(2, entries.Sum(pair => pair.Key.Length + pair.Value!.Length + 2) + 1)];
        int offset = 0;
        foreach (var (name, value) in entries)
        {
            name.AsSpan().CopyTo(block.AsSpan(offset));
            offset += name.Length;
            block[offset++] = '=';
            value.AsSpan().CopyTo(block.AsSpan(offset));
            offset += value!.Length + 1;
        }
        return block;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal int Size;
        internal nint Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, XChars, YChars, FillAttribute, Flags;
        internal ushort ShowWindow, ReservedSize;
        internal nint ReservedData, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        internal StartupInfo Info;
        internal nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        internal nint Process, Thread;
        internal uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder? command, nint processAttributes,
        nint threadAttributes, bool inherit, uint flags, nint environment, string? directory,
        ref StartupInfoEx startup, out ProcessInformation process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(nint source, SafeHandle handle, SafeProcessHandle target,
        out nint targetHandle, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value,
        nuint size, nint previousValue, nint returnedSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool TerminateProcess(SafeProcessHandle process, uint code);
}
