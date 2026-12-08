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
        // While the spooler is sending, its job (with the real document name) is still in the queue.
        // Ask repeatedly: right at connect the job is sometimes not visible in WMI yet.
        var nameStop = new CancellationTokenSource();   // not disposed: the poll task may still read it
        var nameTask = Task.Run(async () =>
        {
            for (var i = 0; i < 40; i++)
            {
                var d = SpoolerInfo.CurrentDocument(port);
                if (!string.IsNullOrWhiteSpace(d)) return d;
                try { await Task.Delay(250, nameStop.Token); } catch (OperationCanceledException) { return SpoolerInfo.CurrentDocument(port); }
            }
            return null;
        });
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
        if (total == 0) { nameStop.Cancel(); TryDelete(temp); return; }
        nameStop.Cancel();   // transfer done: one last look, then stop polling
        try
        {
            var doc = await nameTask.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (!string.IsNullOrWhiteSpace(doc)) await File.WriteAllTextAsync(SpoolerInfo.NameFile(temp), doc, ct);
        }
        catch { /* no name: the server falls back to the title in the file */ }
        JobCaptured?.Invoke(temp);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* ignore */ }
    }
}
