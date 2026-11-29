using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OmniEurope.Mail.IntegrationTests;

/// <summary>
/// A plain-text SMTP server on the loopback that follows a fixed script, for the replies a real server does not give
/// on demand: an EHLO without authentication, a connection reset on QUIT. It serves one connection.
/// </summary>
internal sealed class ScriptedSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;

    public ScriptedSmtpServer(bool resetOnQuit)
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serving = ServeAsync(resetOnQuit, _stop.Token);
    }

    public int Port { get; }

    /// <summary>The commands the client sent, in order.</summary>
    public ConcurrentQueue<string> Commands { get; } = new();

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _serving;
        _stop.Dispose();
    }

    private async Task ServeAsync(bool resetOnQuit, CancellationToken cancellationToken)
    {
        TcpClient client;
        try
        {
            client = await _listener.AcceptTcpClientAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped before a client connected (the test failed first): there is nothing to serve.
            return;
        }

        using var _ = client;
        var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 scripted.example.test ESMTP");
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            Commands.Enqueue(line);
            var verb = line.Split(' ')[0].ToUpperInvariant();
            if (verb == "QUIT")
            {
                if (resetOnQuit)
                {
                    // A zero linger time closes with a TCP reset: the client never reads a 221.
                    client.Client.LingerState = new LingerOption(true, 0);
                    return;
                }

                await writer.WriteLineAsync("221 bye");
                return;
            }

            // EHLO offers no extension at all, AUTH included; nothing else is scripted.
            await writer.WriteLineAsync(verb is "EHLO" or "HELO" ? "250 scripted.example.test" : "502 not scripted");
        }
    }
}
