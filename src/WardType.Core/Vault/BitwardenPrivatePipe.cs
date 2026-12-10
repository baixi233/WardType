using System.ComponentModel;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace WardType.Core.Vault;

internal sealed class BitwardenPrivatePipe : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly SafeProcessHandle _process;
    private readonly SafeFileHandle _job;
    private readonly HttpClient _http;
    private int _connectionTaken;
    private int _disposed;

    private BitwardenPrivatePipe(NamedPipeClientStream pipe, SafeProcessHandle process, SafeFileHandle job)
    {
        _pipe = pipe;
        _process = process;
        _job = job;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            MaxConnectionsPerServer = 1,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            ConnectCallback = (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (Interlocked.Exchange(ref _connectionTaken, 1) != 0)
                    throw new IOException("The private Bitwarden connection has closed.");
                return ValueTask.FromResult<Stream>(_pipe);
            }
        })
        {
            // The HTTP authority is only used by the CLI Host check. ConnectCallback owns transport.
            BaseAddress = new Uri("http://localhost:8087"),
            MaxResponseContentBufferSize = 64 * 1024 * 1024
        };
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<BitwardenPrivatePipe> StartAsync(
        string executable, IDictionary<string, string?> environment, CancellationToken token)
    {
        string pipeName = $"WardType-CLI-{Guid.NewGuid():N}";
        const PipeOptions options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        using var child = new NamedPipeServerStream(pipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte, options);
        var parent = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, options);
        try
        {
            await Task.WhenAll(child.WaitForConnectionAsync(token), parent.ConnectAsync(token)).ConfigureAwait(false);
            // Only the two endpoints preconnected by WardType are allowed to carry the session.
            if (!GetNamedPipeClientProcessId(child.SafePipeHandle, out uint clientPid) ||
                !GetNamedPipeServerProcessId(parent.SafePipeHandle, out uint serverPid) ||
                clientPid != Environment.ProcessId || serverPid != Environment.ProcessId)
                throw new IOException("The private Bitwarden pipe has an unexpected peer.");

            token.ThrowIfCancellationRequested();
            var (process, job) = WindowsPipeChildProcess.Start(Path.GetFullPath(executable), environment, child.SafePipeHandle);
            return new BitwardenPrivatePipe(parent, process, job);
        }
        catch
        {
            parent.Dispose();
            throw;
        }
    }

    internal async Task<(bool Success, JsonNode? Data)> SendAsync(
        HttpMethod method, string endpoint, CancellationToken token, JsonNode? body = null)
    {
        using var request = new HttpRequestMessage(method, endpoint);
        if (body != null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
            return (false, null); // CLI application errors are reported in the one-shot command's existing UI path.
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        var result = JsonNode.Parse(text) as JsonObject;
        if (result?["success"]?.GetValue<bool>() != true)
            return (false, null);
        JsonNode? data = result["data"] is JsonObject wrapper
            ? wrapper["template"] ?? wrapper["data"] ?? wrapper
            : result["data"];
        return (true, data);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _job.Dispose();
        _http.Dispose();
        _pipe.Dispose();
        _process.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out uint processId);
}
