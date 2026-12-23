using System.Net.Security;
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
        var client = new SmtpClient { Timeout = (int)options.Timeout.TotalMilliseconds };
        if (options.TrustedCertificateFingerprints.Count > 0)
        {
            var trusted = options.TrustedCertificateFingerprints.Select(LyraMailOptionsValidator.NormalizeFingerprint).ToHashSet(StringComparer.Ordinal);
            client.ServerCertificateValidationCallback = (_, certificate, _, errors) => IsTrusted(certificate, errors, trusted);
        }

        try
        {
            await client.ConnectAsync(options.Host!, options.Port, ToSocketOptions(options.EffectiveSecurity), cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(options.UserName))
            {
                await AuthenticateAsync(client, options.UserName, options.Password, cancellationToken).ConfigureAwait(false);
            }

            return new MailKitSmtpSession(client, logger);
        }
        catch
        {
            client.Dispose();
            // MailKit reports a cancellation of the caller during the TLS handshake as a handshake failure.
            cancellationToken.ThrowIfCancellationRequested();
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
