using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using WardType.Core.Configuration;
using WardType.Core.Localization;

namespace WardType.App.Platform.Windows;

/// <summary>
/// Manages Windows user-level auto-start (HKCU\...\Run with --tray),
/// elevated Task Scheduler logon auto-start (/RL HIGHEST, avoiding UAC prompts at logon),
/// on-demand UAC elevation, and de-elevation back to a standard-user (Medium IL) process.
/// </summary>
public static class StartupAndElevationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WardType";
    private const string ScheduledTaskName = "WardTypeAutoStart";
    private const string TaskCacheKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\WardTypeAutoStart";

    public static bool IsSupported => OperatingSystem.IsWindows();

    public static bool IsRunningAsAdministrator
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool IsElevatedAutoStartTaskPresent()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(TaskCacheKeyPath, writable: false);
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRunKeyAutoStartEnabled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(ValueName) is not string val || string.IsNullOrWhiteSpace(val))
                return false;

            string? currentExe = ResolveExecutableLaunchPath();
            if (string.IsNullOrEmpty(currentExe))
                return true;

            // Verify the registered startup entry matches the current portable location
            string expectedPrefix = $"\"{currentExe}\"";
            return val.Trim().StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsAutoStartEnabled() =>
        IsRunKeyAutoStartEnabled() || IsElevatedAutoStartTaskPresent();

    public static bool SetAutoStartEnabled(bool enabled, bool preferElevated = false)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            if (!enabled)
            {
                DeleteRunKeyValue();
                if (IsElevatedAutoStartTaskPresent() && !DeleteElevatedAutoStartTask())
                    return false;
                return true;
            }

            string? exePath = ResolveExecutableLaunchPath();
            if (string.IsNullOrEmpty(exePath)) return false;

            if (preferElevated && IsRunningAsAdministrator)
            {
                if (CreateElevatedAutoStartTask(exePath))
                {
                    DeleteRunKeyValue();
                    return true;
                }
            }

            // Standard HKCU\...\Run entry (also used as fallback if elevated task creation fails or not yet admin)
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return false;
            key.SetValue(ValueName, $"\"{exePath}\" --tray", RegistryValueKind.String);

            // Run key and elevated task are mutually exclusive; removing the task needs admin rights,
            // so a standard user keeps it until the app next runs elevated (see SyncAutoStartRegistration).
            if (IsElevatedAutoStartTaskPresent() && IsRunningAsAdministrator)
            {
                DeleteElevatedAutoStartTask();
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Keeps Windows auto-start registration aligned with <see cref="Preferences.AlwaysRunAsAdmin"/>
    /// whenever the user toggles admin startup or launches elevated.
    /// </summary>
    public static void SyncAutoStartRegistration(bool preferElevated)
    {
        if (!OperatingSystem.IsWindows() || !IsAutoStartEnabled()) return;
        try
        {
            bool runKey = IsRunKeyAutoStartEnabled();
            bool task = IsElevatedAutoStartTaskPresent();
            bool wantsTask = preferElevated && IsRunningAsAdministrator;

            // Only touch the registrations when they actually disagree with the preference;
            // recreating the scheduled task on every launch would cost a schtasks call each boot.
            if (wantsTask ? (task && !runKey) : (runKey && !task))
                return;
            if (runKey && task && !IsRunningAsAdministrator)
                return; // Fixing this needs the elevated task removal, which requires admin.

            SetAutoStartEnabled(enabled: true, preferElevated: preferElevated);
        }
        catch
        {
            // Best-effort sync; do not interrupt launch or toggle UX.
        }
    }

    private static void DeleteRunKeyValue()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch
        {
            // Ignore missing or inaccessible key.
        }
    }

    /// <summary>
    /// Returns true only when the given Windows directory exists, is owned by a trusted system/admin SID
    /// (SYSTEM, Administrators, or TrustedInstaller), and does not grant Allow write/modify permissions
    /// to any other principal (including the current non-admin user). Fails closed when ACL inspection fails.
    /// </summary>
    public static bool IsDirectoryAdminProtected(string? directoryPath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(directoryPath))
            return false;

        return IsDirectoryAdminProtectedWindows(directoryPath);
    }

    [SupportedOSPlatform("windows")]
    private static bool IsDirectoryAdminProtectedWindows(string directoryPath)
    {
        try
        {
            string fullPath = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(fullPath))
                return false;

            // Atomic write/delete/ACL bits only: composite flags (Modify, FullControl, Write) also contain
            // Read/Execute/Synchronize bits and would false-positive on ReadAndExecute ACEs.
            const FileSystemRights unsafeRights =
                FileSystemRights.WriteData |
                FileSystemRights.AppendData |
                FileSystemRights.WriteAttributes |
                FileSystemRights.WriteExtendedAttributes |
                FileSystemRights.Delete |
                FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions |
                FileSystemRights.TakeOwnership;

            var trustedSids = new HashSet<SecurityIdentifier>
            {
                new(WellKnownSidType.LocalSystemSid, null),
                new(WellKnownSidType.BuiltinAdministratorsSid, null),
                new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464") // NT SERVICE\TrustedInstaller
            };

            var security = new DirectoryInfo(fullPath).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !trustedSids.Contains(owner))
                return false;

            foreach (AuthorizationRule rawRule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
            {
                if (rawRule is not FileSystemAccessRule rule) continue;
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if ((rule.FileSystemRights & unsafeRights) == 0) continue;
                if (rule.IdentityReference is not SecurityIdentifier sid || !trustedSids.Contains(sid))
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool CreateElevatedAutoStartTask(string exePath)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string? tempXmlPath = null;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            string userId = identity.Name;
            string workingDir = Path.GetDirectoryName(exePath) ?? Preferences.AppDirectory;
            if (!IsDirectoryAdminProtected(workingDir))
            {
                Services.DiagnosticsLog.Default.Info("startup", "Refused silent elevated auto-start task for a non-admin-protected directory.");
                return false;
            }

            string escapedUser = SecurityElement.Escape(userId) ?? userId;
            string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
            string escapedDir = SecurityElement.Escape(workingDir) ?? workingDir;

            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <Description>WardType Auto-Start (Administrator)</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                $"      <UserId>{escapedUser}</UserId>\r\n" +
                "    </LogonTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                $"      <UserId>{escapedUser}</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>false</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                $"      <Command>{escapedExe}</Command>\r\n" +
                "      <Arguments>--tray</Arguments>\r\n" +
                $"      <WorkingDirectory>{escapedDir}</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";

            tempXmlPath = Path.Combine(Path.GetTempPath(), $"wardtype-task-{Guid.NewGuid():N}.xml");
            File.WriteAllText(tempXmlPath, xml, Encoding.Unicode);

            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/Create");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(ScheduledTaskName);
            psi.ArgumentList.Add("/XML");
            psi.ArgumentList.Add(tempXmlPath);
            psi.ArgumentList.Add("/F");

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            if (!proc.WaitForExit(8000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempXmlPath))
            {
                try { File.Delete(tempXmlPath); } catch { }
            }
        }
    }

    private static bool DeleteElevatedAutoStartTask()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            ProcessStartInfo psi;
            if (IsRunningAsAdministrator)
            {
                psi = new ProcessStartInfo("schtasks.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("/Delete");
                psi.ArgumentList.Add("/TN");
                psi.ArgumentList.Add(ScheduledTaskName);
                psi.ArgumentList.Add("/F");
            }
            else
            {
                psi = new ProcessStartInfo("schtasks.exe")
                {
                    Arguments = $"/Delete /TN \"{ScheduledTaskName}\" /F",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
            }

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            if (!proc.WaitForExit(8000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return proc.ExitCode == 0 || !IsElevatedAutoStartTaskPresent();
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRestartElevated(out string? error) =>
        TryRestartElevated(out error, out _, extraArgs: null);

    public static bool TryRestartElevated(out string? error, out bool cancelled, string? extraArgs = null)
    {
        error = null;
        cancelled = false;
        if (!OperatingSystem.IsWindows())
        {
            error = I18n.Get("permissions.elevation_requires_windows");
            return false;
        }

        string? exePath = ResolveExecutableLaunchPath();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            error = I18n.Get("permissions.could_not_locate_wardtype_executable");
            return false;
        }

        try
        {
            string arguments = string.IsNullOrWhiteSpace(extraArgs)
                ? "--restarting"
                : $"--restarting {extraArgs.Trim()}";
            var psi = new ProcessStartInfo(exePath)
            {
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Preferences.AppDirectory
            };
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            cancelled = true;
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Relaunches WardType as a standard (Medium Integrity Level) user process by duplicating
    /// the Windows desktop shell (explorer.exe) token, passing "--restarting --no-elevate"
    /// so the new process does not immediately re-elevate.
    /// </summary>
    public static bool TryRestartAsStandardUser(out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = I18n.Get("permissions.deelevation_requires_windows");
            return false;
        }

        string? exePath = ResolveExecutableLaunchPath();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            error = I18n.Get("permissions.could_not_locate_wardtype_executable");
            return false;
        }

        IntPtr hShellProc = IntPtr.Zero;
        IntPtr hShellToken = IntPtr.Zero;
        IntPtr hPrimaryToken = IntPtr.Zero;
        var pi = new PROCESS_INFORMATION();

        try
        {
            EnableIncreaseQuotaPrivilege();

            uint shellPid = ResolveShellProcessId();
            if (shellPid == 0)
            {
                error = I18n.Get("permissions.could_not_locate_explorer_process");
                return false;
            }

            hShellProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, shellPid);
            if (hShellProc == IntPtr.Zero)
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }

            if (!OpenProcessToken(hShellProc, TOKEN_DUPLICATE, out hShellToken))
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }

            const uint desiredAccess =
                TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_ASSIGN_PRIMARY |
                TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID;

            if (!DuplicateTokenEx(
                    hShellToken,
                    desiredAccess,
                    IntPtr.Zero,
                    SECURITY_IMPERSONATION_LEVEL_IMPERSONATION,
                    TOKEN_TYPE_PRIMARY,
                    out hPrimaryToken))
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>()
            };
            string commandLine = $"\"{exePath}\" --restarting --no-elevate";

            if (!CreateProcessWithTokenW(
                    hPrimaryToken,
                    0,
                    exePath,
                    commandLine,
                    0,
                    IntPtr.Zero,
                    Preferences.AppDirectory,
                    ref si,
                    out pi))
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            if (hPrimaryToken != IntPtr.Zero) CloseHandle(hPrimaryToken);
            if (hShellToken != IntPtr.Zero) CloseHandle(hShellToken);
            if (hShellProc != IntPtr.Zero) CloseHandle(hShellProc);
        }
    }

    private static uint ResolveShellProcessId()
    {
        IntPtr shellWnd = GetShellWindow();
        if (shellWnd != IntPtr.Zero)
        {
            _ = GetWindowThreadProcessId(shellWnd, out uint pid);
            if (pid != 0) return pid;
        }

        try
        {
            int currentSession = Process.GetCurrentProcess().SessionId;
            foreach (var proc in Process.GetProcessesByName("explorer"))
            {
                try
                {
                    if (proc.SessionId == currentSession)
                        return (uint)proc.Id;
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration errors.
        }

        return 0;
    }

    private static void EnableIncreaseQuotaPrivilege()
    {
        IntPtr hToken = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out hToken))
                return;

            if (!LookupPrivilegeValueW(null, "SeIncreaseQuotaPrivilege", out LUID luid))
                return;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };

            AdjustTokenPrivileges(hToken, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            if (hToken != IntPtr.Zero) CloseHandle(hToken);
        }
    }

    private static string? ResolveExecutableLaunchPath() =>
        Preferences.IsRunningStandaloneExecutable ? Environment.ProcessPath : null;

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
    private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int SECURITY_IMPERSONATION_LEVEL_IMPERSONATION = 2;
    private const int TOKEN_TYPE_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(
        IntPtr hToken,
        uint dwLogonFlags,
        string? lpApplicationName,
        string? lpCommandLine,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);
}
