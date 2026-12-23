using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;

namespace LyraEuropa.Mail;

/// <summary>The MailKit implementation of <see cref="ISmtpTransport"/>.</summary>
internal sealed class MailKitSmtpTransport(ILogger<MailKitSmtpTransport> logger) : ISmtpTransport
{
    public async Task<ISmtpSession> ConnectAsync(LyraMailOptions options, CancellationToken cancellationToken)
    {
        var socket = await OpenAsync(options, cancellationToken).ConfigureAwait(false);
        var client = new MeasuredSmtpClient(new WrittenByteCounter()) { Timeout = (int)options.Timeout.TotalMilliseconds };
        if (options.TrustedCertificateFingerprints.Count > 0)
        {
            var trusted = options.TrustedCertificateFingerprints.Select(LyraMailOptionsValidator.NormalizeFingerprint).ToHashSet(StringComparer.Ordinal);
            client.ServerCertificateValidationCallback = (_, certificate, _, errors) => IsTrusted(certificate, errors, trusted);
        }

        try
        {
            await client.ConnectAsync(socket, options.Host!, options.Port, ToSocketOptions(options.EffectiveSecurity), cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(options.UserName))
            {
                await AuthenticateAsync(client, options.UserName, options.Password, cancellationToken).ConfigureAwait(false);
            }

            client.SendWithDataOnly();
            return new MailKitSmtpSession(client, socket, logger);
        }
        catch
        {
            client.Dispose();
            socket.Dispose();
            // MailKit reports a cancellation of the caller during the TLS handshake as a handshake failure.
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>
    /// Opens the connection here rather than in MailKit, which does not expose its socket: the session needs it to see
    /// that the server has closed the connection.
    /// </summary>
    private static async Task<Socket> OpenAsync(LyraMailOptions options, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(options.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        // MailKit takes the timeouts of the TLS handshake from the socket it is given.
        var milliseconds = (int)options.Timeout.TotalMilliseconds;
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { ReceiveTimeout = milliseconds, SendTimeout = milliseconds };
        try
        {
            await socket.ConnectAsync(options.Host!, options.Port, linked.Token).ConfigureAwait(false);
            return socket;
        }
        catch (Exception exception)
        {
            socket.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            if (exception is OperationCanceledException)
            {
                throw new TimeoutException($"The connection was not established within {options.Timeout}.", exception);
            }

            throw;
        }
    }

    private static async Task AuthenticateAsync(SmtpClient client, string userName, string? password, CancellationToken cancellationToken)
    {
        try
        {
            await client.AuthenticateAsync(userName, password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException exception)
        {
            // MailKit says NotSupported when the server offers no authentication on this connection (often: none
            // before STARTTLS). For the caller that is a refused authentication, not a TLS failure.
            throw new AuthenticationException("The server offers no authentication on this connection; check the security setting.", exception);
        }
    }

    internal static bool IsTrusted(X509Certificate? certificate, SslPolicyErrors errors, IReadOnlySet<string> trusted)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null)
        {
            return false;
        }

        return trusted.Contains(Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())));
    }

    internal static SecureSocketOptions ToSocketOptions(SmtpSecurity security) => security switch
    {
        SmtpSecurity.None => SecureSocketOptions.None,
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        _ => SecureSocketOptions.StartTls,
    };
}
