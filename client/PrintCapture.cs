using System.Net;
using System.Net.Sockets;

namespace Stapel.Client;

/// <summary>
/// Catches print jobs locally. The installed "LevelPrint" printer uses a Standard TCP/IP port in RAW
/// mode pointing at 127.0.0.1:&lt;ListenPort&gt;, so Windows streams the raw spool (PostScript) straight
/// to this listener — no custom/signed port monitor needed. Each job is written to the queue folder and
/// announced; the uploader takes it from there.
/// </summary>
public class PrintCapture(int port)
{
    /// <summary>Raised with the path of a freshly captured job file in the queue folder.</summary>
    public event Action<string>? JobCaptured;
    public event Action<Exception>? Failed;

    private TcpListener? _listener;

    public void Start(CancellationToken ct)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _ = AcceptLoopAsync(ct);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await _listener!.AcceptTcpClientAsync(ct);
                _ = HandleAsync(client, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Failed?.Invoke(ex); }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        Directory.CreateDirectory(Paths.Queue);
        var temp = Path.Combine(Paths.Queue, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.ps");
        long total;
        try
        {
            client.ReceiveTimeout = 120_000;
            await using var fs = File.Create(temp);
            await client.GetStream().CopyToAsync(fs, ct);
            total = fs.Length;
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            Failed?.Invoke(ex);
            return;
        }

        // Standard TCP/IP ports probe the socket (0-byte connects) to check printer status; ignore those.
        if (total == 0) { TryDelete(temp); return; }
        JobCaptured?.Invoke(temp);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* ignore */ }
    }
}
