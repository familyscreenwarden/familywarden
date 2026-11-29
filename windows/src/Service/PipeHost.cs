using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Service;

/// <summary>How the lock screen program talks to the service (one JSON line each way). Each request comes with the
/// Windows session it came from (asked from Windows, not from the request), so it goes to that kid's rules.</summary>
internal sealed class PipeHost
{
    public const string Name = PipeNames.Service;
    private readonly Func<PipeRequest, int, Task<PipeReply>> _handler;

    public PipeHost(Func<PipeRequest, int, Task<PipeReply>> handler) { _handler = handler; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);

    private static PipeSecurity Security()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return sec;
    }

    public async Task Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, Security());
                await server.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Log.Write("Pipe: " + e.Message); await Task.Delay(1000, CancellationToken.None); continue; }
            _ = Task.Run(() => Serve(server, ct), ct);
        }
    }

    private async Task Serve(NamedPipeServerStream server, CancellationToken ct)
    {
        using (server)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(30));
                var reader = new StreamReader(server, Encoding.UTF8, false, 4096, true);
                var line = await reader.ReadLineAsync(cts.Token);
                if (string.IsNullOrWhiteSpace(line)) return;
                var req = Json.From<PipeRequest>(line) ?? new PipeRequest();
                var session = GetNamedPipeClientSessionId(server.SafePipeHandle, out var sid) ? (int)sid : -1;
                var reply = await _handler(req, session);
                var bytes = Encoding.UTF8.GetBytes(Json.To(reply) + "\n");
                await server.WriteAsync(bytes, cts.Token);
                await server.FlushAsync(cts.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            catch (Exception e) { Log.Write("Pipe request: " + e.Message); }
        }
    }
}
