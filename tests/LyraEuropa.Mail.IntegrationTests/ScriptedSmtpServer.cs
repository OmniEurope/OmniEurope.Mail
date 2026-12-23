using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LyraEuropa.Mail.IntegrationTests;

/// <summary>What the scripted server does instead of its default reply: send a line, stay silent or cut the connection.</summary>
internal sealed record ScriptedReply(string? Text, bool Close = false)
{
    public static ScriptedReply Silence { get; } = new(Text: null);

    public static ScriptedReply Cut { get; } = new(Text: null, Close: true);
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
    private readonly ConcurrentBag<Task> _connections = [];
    private readonly bool _resetOnQuit;
    private readonly bool _clientSpeaksFirst;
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
    public ScriptedSmtpServer(bool resetOnQuit = false, Func<string, ScriptedReply?>? script = null, bool clientSpeaksFirst = false)
    {
        _resetOnQuit = resetOnQuit;
        _clientSpeaksFirst = clientSpeaksFirst;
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

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        await Task.WhenAll(_connections);
        _stop.Dispose();
    }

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
            _connections.Add(ServeAsync(client, cancellationToken));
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
        var stream = client.GetStream();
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
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            Commands.Enqueue(line);
            var verb = line.Split(' ')[0].ToUpperInvariant();
            if (verb == "QUIT" && _resetOnQuit)
            {
                // A zero linger time closes with a TCP reset: the client never reads a 221.
                client.Client.LingerState = new LingerOption(true, 0);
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
                    content = await reader.ReadLineAsync(cancellationToken);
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
                    return;
                }

                if (answer.Text is not null)
                {
                    await writer.WriteLineAsync(answer.Text);
                }
            }
        }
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
