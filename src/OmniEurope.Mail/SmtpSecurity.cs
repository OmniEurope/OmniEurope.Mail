namespace OmniEurope.Mail;

/// <summary>How the connection to the SMTP server is secured.</summary>
public enum SmtpSecurity
{
    /// <summary>Plain connection, never upgraded. Only for a server on a trusted network.</summary>
    None,

    /// <summary>Plain connection upgraded with STARTTLS; refused when the server does not offer it (usually port 587).</summary>
    StartTls,

    /// <summary>TLS from the first byte (usually port 465).</summary>
    SslOnConnect,
}
