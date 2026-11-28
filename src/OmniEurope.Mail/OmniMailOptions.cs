namespace OmniEurope.Mail;

/// <summary>
/// SMTP settings, bound to the <c>Smtp</c> configuration section by
/// <see cref="OmniMailServiceCollectionExtensions.AddOmniMail(Microsoft.Extensions.DependencyInjection.IServiceCollection, Microsoft.Extensions.Configuration.IConfiguration)"/>.
/// The package never stores the password and never writes it to a log.
/// </summary>
public sealed class OmniMailOptions
{
    /// <summary>The configuration section the settings are read from.</summary>
    public const string SectionName = "Smtp";

    /// <summary>Server host name. Empty means SMTP is not configured: every send returns <see cref="EmailSendStatus.NotConfigured"/>.</summary>
    public string? Host { get; set; }

    /// <summary>Server port, 587 by default.</summary>
    public int Port { get; set; } = 587;

    /// <summary>Sender address. Empty means SMTP is not configured.</summary>
    public string? FromAddress { get; set; }

    /// <summary>Sender display name.</summary>
    public string? FromName { get; set; }

    /// <summary>User name; empty means the client does not authenticate.</summary>
    public string? UserName { get; set; }

    /// <summary>Password, from the configuration or the application's secret store.</summary>
    public string? Password { get; set; }

    /// <summary>
    /// Connection security. When it is not set, <see cref="UseStartTls"/> decides (<c>false</c> means
    /// <see cref="SmtpSecurity.None"/>), and <see cref="SmtpSecurity.StartTls"/> applies when neither is set.
    /// </summary>
    public SmtpSecurity? Security { get; set; }

    /// <summary>Earlier form of <see cref="Security"/>, kept so existing <c>Smtp:UseStartTls</c> settings keep working.</summary>
    public bool? UseStartTls { get; set; }

    /// <summary>
    /// SHA-256 fingerprints (hexadecimal, separators ignored) of server certificates accepted even when their chain
    /// does not validate, for a server with a self-signed certificate. Every other certificate must validate.
    /// </summary>
    public IList<string> TrustedCertificateFingerprints { get; } = [];

    /// <summary>Time allowed for each network operation, 30 seconds by default.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Further attempts after a transient failure (connection lost, timeout, 4xx reply), 2 by default; 0 disables them.</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>Wait before the first retry, 2 seconds by default; it doubles at each further retry.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Largest total size of the attachments of one message, 10 MiB by default.</summary>
    public long MaxAttachmentBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>True when a host and a sender address are set.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);

    /// <summary>The security that applies, once <see cref="Security"/> and <see cref="UseStartTls"/> are combined.</summary>
    public SmtpSecurity EffectiveSecurity => Security ?? (UseStartTls == false ? SmtpSecurity.None : SmtpSecurity.StartTls);
}
