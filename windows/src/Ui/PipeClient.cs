using System.IO.Pipes;
using System.Text;
using FamilyScreenWarden.Core;

namespace FamilyScreenWarden.Ui;

internal static class PipeClient
{
    /// <summary>Asks the service something. Null when the service isn't there.</summary>
    public static async Task<PipeReply?> Ask(PipeRequest req, int timeoutMs = 4000)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeNames.Service, PipeDirection.InOut, PipeOptions.Asynchronous);
            await c.ConnectAsync(timeoutMs);
            var bytes = Encoding.UTF8.GetBytes(Json.To(req) + "\n");
            await c.WriteAsync(bytes);
            await c.FlushAsync();
            using var r = new StreamReader(c, Encoding.UTF8);
            var line = await r.ReadLineAsync();
            return string.IsNullOrWhiteSpace(line) ? null : Json.From<PipeReply>(line);
        }
        catch { return null; }
    }
}
