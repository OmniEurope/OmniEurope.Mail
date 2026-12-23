using System.Collections.Concurrent;
using MailKit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace LyraEuropa.Mail.Tests;

/// <summary>An <see cref="ISmtpTransport"/> driven by the test: each connection and each send pops the next scripted outcome.</summary>
internal sealed class FakeTransport : ISmtpTransport
{
    private readonly Queue<Exception?> _connectOutcomes = new();
    private readonly Queue<Exception?> _sendOutcomes = new();

    public int Connections { get; private set; }

    /// <summary>When true, every send writes the whole message before its scripted outcome.</summary>
    public bool WritesWholeMessage { get; init; }

    public List<MimeMessage> Sent { get; } = [];

    public List<FakeSession> Sessions { get; } = [];

    public LyraMailOptions? LastOptions { get; private set; }

    /// <summary>Makes the next connections fail with these exceptions (<c>null</c> = succeed), in order; later ones succeed.</summary>
    public FakeTransport FailConnect(params Exception?[] exceptions)
    {
        foreach (var exception in exceptions)
        {
            _connectOutcomes.Enqueue(exception);
        }

        return this;
    }

    /// <summary>Makes the next sends fail with these exceptions (<c>null</c> = succeed), in order; later ones succeed.</summary>
    public FakeTransport ScriptSends(params Exception?[] outcomes)
    {
        foreach (var outcome in outcomes)
        {
            _sendOutcomes.Enqueue(outcome);
        }

        return this;
    }

    public Task<ISmtpSession> ConnectAsync(LyraMailOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Connections++;
        LastOptions = options;
        if (_connectOutcomes.TryDequeue(out var failure) && failure is not null)
        {
            return Task.FromException<ISmtpSession>(failure);
        }

        var session = new FakeSession(this);
        Sessions.Add(session);
        return Task.FromResult<ISmtpSession>(session);
    }

    internal Task Send(FakeSession session, MimeMessage message, ITransferProgress progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (WritesWholeMessage)
        {
            progress.Report(1, 1);
        }

        if (_sendOutcomes.TryDequeue(out var failure) && failure is not null)
        {
            if (failure is IOException)
            {
                session.IsConnected = false;
            }

            return Task.FromException(failure);
        }

        Sent.Add(message);
        return Task.CompletedTask;
    }
}

/// <summary>A session of <see cref="FakeTransport"/>.</summary>
internal sealed class FakeSession(FakeTransport transport) : ISmtpSession
{
    public bool IsConnected { get; set; } = true;

    public bool Disposed { get; private set; }

    public Task SendAsync(MimeMessage message, ITransferProgress progress, CancellationToken cancellationToken) =>
        transport.Send(this, message, progress, cancellationToken);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        IsConnected = false;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Fires every timer at once and records the delays asked for, so retry waits cost no time.</summary>
internal sealed class ImmediateTimeProvider : TimeProvider
{
    public ConcurrentQueue<TimeSpan> Delays { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Delays.Enqueue(dueTime);
        ThreadPool.QueueUserWorkItem(_ => callback(state));
        return new NoTimer();
    }

    private sealed class NoTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
            // The callback was queued when the timer was created: there is nothing left to stop.
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>Builds a sender over a <see cref="FakeTransport"/>.</summary>
internal static class SenderFactory
{
    public static LyraMailOptions Configured(Action<LyraMailOptions>? configure = null)
    {
        var options = new LyraMailOptions
        {
            Host = "smtp.example.test",
            FromAddress = "noreply@example.test",
            FromName = "Example",
            UserName = "mailer",
            Password = "s3cret-Pa55word",
            RetryDelay = TimeSpan.FromSeconds(1),
        };
        configure?.Invoke(options);
        return options;
    }

    public static SmtpEmailSender Create(FakeTransport transport, LyraMailOptions options, CapturingLoggerProvider? logs = null, TimeProvider? time = null)
    {
        var factory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            if (logs is not null)
            {
                builder.AddProvider(logs);
            }
        });
        return new SmtpEmailSender(new StaticOptionsMonitor(options), transport, time ?? new ImmediateTimeProvider(), factory.CreateLogger<SmtpEmailSender>());
    }

    public static EmailMessage Message(string subject = "Hello", string to = "someone@example.test") => new()
    {
        Subject = subject,
        To = [new EmailAddress(to, "Some One")],
        TextBody = "The body of the message.",
    };

    private sealed class StaticOptionsMonitor(LyraMailOptions value) : IOptionsMonitor<LyraMailOptions>
    {
        public LyraMailOptions CurrentValue => value;

        public LyraMailOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<LyraMailOptions, string?> listener) => null;
    }
}
