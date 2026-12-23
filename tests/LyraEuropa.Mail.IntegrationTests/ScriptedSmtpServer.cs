using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace LyraEuropa.Mail.IntegrationTests;

/// <summary>What the scripted server does instead of its default reply: send a line, stay silent, close the connection or reset it.</summary>
internal sealed record ScriptedReply(string? Text, bool Close = false, bool Abort = false)
{
    public static ScriptedReply Silence { get; } = new(Text: null);

    public static ScriptedReply Cut { get; } = new(Text: null, Close: true);

    public static ScriptedReply Reset { get; } = new(Text: null, Close: true, Abort: true);
}

/// <summary>
/// An SMTP server on the loopback that follows a script, for the behaviours a real server does not give on demand: an
/// EHLO without authentication, a connection reset on QUIT, a silence or a cut at a chosen step, a refusal. By default
/// it accepts every message and offers no extension. The script is asked for each command line, for
/// <see cref="Connected"/> once a client is there and for <see cref="EndOfData"/> once a whole message is received;
/// <c>null</c> means the default reply.
/// </summary>
internal sealed class ScriptedSmtpServer : IAsyncDisposable
{
    public const string Connected = "<connected>";
    public const string EndOfData = "<end of data>";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<(TcpClient Client, Task Serving)> _connections = new();
    private readonly bool _resetOnQuit;
    private readonly bool _clientSpeaksFirst;
    private readonly X509Certificate2? _certificate;
    private readonly Func<string, ScriptedReply?> _script;
    private readonly Task _accepting;
    private int _connectionCount;
    private int _messages;

    /// <param name="resetOnQuit">Answer QUIT with a TCP reset.</param>
    /// <param name="script">The replies that differ from the default ones.</param>
    /// <param name="clientSpeaksFirst">
    /// TLS from the first byte: the script is asked for <see cref="Connected"/> once the client has sent its first bytes,
    /// and only a silence or a cut can follow.
    /// </param>
    /// <param name="certificate">Speak TLS from the first byte with this certificate, then follow the script.</param>
    public ScriptedSmtpServer(bool resetOnQuit = false, Func<string, ScriptedReply?>? script = null, bool clientSpeaksFirst = false, X509Certificate2? certificate = null)
    {
        _resetOnQuit = resetOnQuit;
        _clientSpeaksFirst = clientSpeaksFirst;
        _certificate = certificate;
        _script = script ?? (static _ => null);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync(_stop.Token);
    }

    public int Port { get; }

    /// <summary>The commands the clients sent, in order.</summary>
    public ConcurrentQueue<string> Commands { get; } = new();

    /// <summary>The connections that ended abruptly, by the type of the exception that ended each one.</summary>
    public ConcurrentQueue<string> Interruptions { get; } = new();

    /// <summary>How many connections were accepted.</summary>
    public int Connections => Volatile.Read(ref _connectionCount);

    /// <summary>How many whole messages were received, up to their end-of-data line.</summary>
    public int Messages => Volatile.Read(ref _messages);

    /// <summary>Stops the server and waits for its connections to end; a second call does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_accepting.IsCompleted)
        {
            return;
        }

        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        await Task.WhenAll(_connections.Select(connection => connection.Serving));
        _stop.Dispose();
    }

    /// <summary>
    /// Resets the latest connection, whatever the client is doing, and returns once the client's side of it is gone too:
    /// from then on the client's next network operation fails.
    /// </summary>
    public async Task ResetLatestConnectionAsync(CancellationToken cancellationToken)
    {
        var (client, serving) = _connections.Last();
        var clientSide = client.Client.RemoteEndPoint!;
        Abort(client);
        await serving;
        while (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(connection =>
            connection.LocalEndPoint.Port == ((IPEndPoint)clientSide).Port && connection.RemoteEndPoint.Port == Port))
        {
            await Task.Delay(5, cancellationToken);
        }
    }

    /// <summary>Closes with a TCP reset: a zero timeout on the socket itself, since TcpClient first ends the stream politely.</summary>
    private static void Abort(TcpClient client) => client.Client.Close(0);

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The server is being disposed: there are no more clients to accept.
                return;
            }

            Interlocked.Increment(ref _connectionCount);
            _connections.Enqueue((client, ServeAsync(client, cancellationToken)));
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var _ = client;
        try
        {
            await ConverseAsync(client, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException || (exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // The client dropped the connection (a timeout or a cancellation on its side, which the tests provoke), or
            // the server is disposed while a silent connection is still open.
            Interruptions.Enqueue(exception.GetType().Name);
        }
    }

    private async Task ConverseAsync(TcpClient client, CancellationToken cancellationToken)
    {
        Stream stream = client.GetStream();
        if (_certificate is not null)
        {
            var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, cancellationToken);
            stream = tls;
        }

        if (_clientSpeaksFirst)
        {
            _ = await stream.ReadAsync(new byte[4096], cancellationToken);
            var reply = _script(Connected) ?? ScriptedReply.Cut;
            if (!reply.Close)
            {
                await stream.CopyToAsync(Stream.Null, cancellationToken);
            }

            return;
        }

        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 scripted.example.test ESMTP");
        while (await ReadLineAsync(reader, cancellationToken) is { } line)
        {
            Commands.Enqueue(line);
            var verb = line.Split(' ')[0].ToUpperInvariant();
            if (verb == "QUIT" && _resetOnQuit)
            {
                // The client never reads a 221.
                Abort(client);
                return;
            }

            var reply = _script(line) ?? Default(verb);
            if (reply.Close)
            {
                return;
            }

            if (reply.Text is null)
            {
                continue;
            }

            await writer.WriteLineAsync(reply.Text);
            if (verb == "QUIT")
            {
                return;
            }

            if (verb == "DATA" && reply.Text.StartsWith("354", StringComparison.Ordinal))
            {
                string? content;
                do
                {
                    content = await ReadLineAsync(reader, cancellationToken);
                }
                while (content is not (null or "."));

                if (content is null)
                {
                    return;
                }

                Interlocked.Increment(ref _messages);
                var answer = _script(EndOfData) ?? new ScriptedReply("250 queued");
                if (answer.Close)
                {
                    if (answer.Abort)
                    {
                        Abort(client);
                    }

                    return;
                }

                if (answer.Text is not null)
                {
                    await writer.WriteLineAsync(answer.Text);
                }
            }
        }
    }

    /// <summary>
    /// The next line, or <c>null</c> once the client is gone. A line without its line feed is not a line:
    /// <see cref="StreamReader"/> would return the first half of a doubled dot, cut there, as the end of the message.
    /// </summary>
    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        var next = new char[1];
        while (await reader.ReadAsync(next.AsMemory(), cancellationToken) == 1)
        {
            if (next[0] == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            line.Append(next[0]);
        }

        return null;
    }

    private static ScriptedReply Default(string verb) => new(verb switch
    {
        // EHLO offers no extension at all, AUTH included.
        "EHLO" or "HELO" => "250 scripted.example.test",
        "MAIL" or "RCPT" or "RSET" or "NOOP" => "250 ok",
        "DATA" => "354 end with a dot",
        "QUIT" => "221 bye",
        _ => "502 not scripted",
    });
}
