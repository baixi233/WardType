using System.ComponentModel;
using System.Diagnostics;
using WardType.Core.Localization;
using WardType.Core.Models;

namespace WardType.Core.Vault;

internal static class MacTerminalLogin
{
    private const string WaitForLoginScript = """
        on run args
            set commandText to item 1 of args
            set statusFile to POSIX file (item 2 of args)
            tell application id "com.apple.Terminal"
                set loginTab to do script commandText
                activate
            end tell

            repeat
                try
                    return (read statusFile)
                on error number -43
                    -- The terminal publishes the status file when the CLI finishes.
                end try

                try
                    if application id "com.apple.Terminal" is not running then error number -1728
                    tell application id "com.apple.Terminal" to get tty of loginTab
                on error number -1728
                    -- The tab may have closed just after the CLI recorded its status.
                    try
                        return (read statusFile)
                    on error number -43
                        return "closed"
                    end try
                end try
                delay 0.25
            end repeat
        end run
        """;

    internal static async Task RunAsync(string cliPath, string profileDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var temp = Directory.CreateTempSubdirectory("wardtype-cli-login-");
        try
        {
            string statusPath = Path.Combine(temp.FullName, "exit-status");
            var startInfo = new ProcessStartInfo("/usr/bin/osascript")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-e");
            startInfo.ArgumentList.Add(WaitForLoginScript);
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add(BuildCommand(cliPath, profileDirectory, statusPath));
            startInfo.ArgumentList.Add(statusPath);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(15));
            using var process = Process.Start(startInfo)
                ?? throw new VaultException(I18n.Get("cli.unable_to_launch_macos_terminal"));
            string result;
            try
            {
                result = await process.StandardOutput.ReadToEndAsync(deadline.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Only stop the AppleScript waiter. Terminal owns the interactive CLI.
                try { process.Kill(); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                token.ThrowIfCancellationRequested();
                throw new VaultException(I18n.Get("cli.terminal_login_wait_timed_out"));
            }

            if (process.ExitCode != 0)
                throw new VaultException(I18n.Get("cli.unable_to_launch_macos_terminal"));
            if (result.Trim() != "0")
                throw new VaultException(I18n.Get("vault.sign_in_was_not_completed"));
        }
        finally
        {
            try { temp.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static string BuildCommand(string cliPath, string profileDirectory, string statusPath)
    {
        const string script =
            "unset BW_SESSION BW_CLIENTID BW_CLIENTSECRET BITWARDENCLI_DEBUG WARDTYPE_UNLOCK_PASSWORD WARDTYPE_LOGIN_PASSWORD; " +
            "export BITWARDENCLI_APPDATA_DIR=\"$1\"; \"$2\" login; result=$?; " +
            "printf '%s\\n' \"$result\" > \"$3.tmp\" && /bin/mv -f \"$3.tmp\" \"$3\"";
        return $"/bin/sh -c {Quote(script)} wardtype-login {Quote(profileDirectory)} {Quote(cliPath)} {Quote(statusPath)}";
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
