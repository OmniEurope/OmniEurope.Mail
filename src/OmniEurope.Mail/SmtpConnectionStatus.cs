namespace OmniEurope.Mail;

/// <summary>The outcome of a connection test.</summary>
public enum SmtpConnectionStatus
{
    /// <summary>The server answered, the connection is secured as configured and the credentials were accepted.</summary>
    Succeeded,

    /// <summary>The settings themselves are unusable (port out of range, malformed sender address...): nothing was attempted.</summary>
    InvalidSettings,

    /// <summary>No host or sender address is configured.</summary>
    NotConfigured,

    /// <summary>The server could not be reached.</summary>
    ConnectionFailed,

    /// <summary>The server did not answer within <see cref="OmniMailOptions.Timeout"/>.</summary>
    TimedOut,

    /// <summary>The TLS negotiation failed.</summary>
    TlsFailed,

    /// <summary>The server refused the user name or the password.</summary>
    AuthenticationFailed,
}
