namespace OmniEurope.Mail.Tests;

public sealed class OmniMailOptionsTests
{
    [Theory]
    [InlineData(null, null, SmtpSecurity.StartTls)]
    [InlineData(null, true, SmtpSecurity.StartTls)]
    [InlineData(null, false, SmtpSecurity.None)]
    [InlineData(SmtpSecurity.SslOnConnect, false, SmtpSecurity.SslOnConnect)]
    [InlineData(SmtpSecurity.None, true, SmtpSecurity.None)]
    public void Security_wins_over_the_earlier_use_start_tls_key(SmtpSecurity? security, bool? useStartTls, SmtpSecurity expected) =>
        Assert.Equal(expected, new OmniMailOptions { Security = security, UseStartTls = useStartTls }.EffectiveSecurity);

    [Theory]
    [InlineData("smtp.example.test", "a@example.test", true)]
    [InlineData("", "a@example.test", false)]
    [InlineData("smtp.example.test", " ", false)]
    [InlineData(null, null, false)]
    public void Settings_are_configured_with_a_host_and_a_sender(string? host, string? from, bool expected) =>
        Assert.Equal(expected, new OmniMailOptions { Host = host, FromAddress = from }.IsConfigured);

    [Fact]
    public void The_defaults_are_usable()
    {
        var options = new OmniMailOptions();

        Assert.Empty(OmniMailOptionsValidator.Check(options));
        Assert.Equal((587, TimeSpan.FromSeconds(30), 2, TimeSpan.FromSeconds(2), 10L * 1024 * 1024), (options.Port, options.Timeout, options.MaxRetries, options.RetryDelay, options.MaxAttachmentBytes));
    }

    [Theory]
    [MemberData(nameof(UnusableSettings))]
    public void Unusable_settings_are_refused_with_their_reason(Action<OmniMailOptions> change, string expected)
    {
        var options = SenderFactory.Configured();
        change(options);

        Assert.Equal(expected, Assert.Single(OmniMailOptionsValidator.Check(options)));
        var result = new OmniMailOptionsValidator().Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains(expected, result.FailureMessage, StringComparison.Ordinal);
    }

    public static TheoryData<Action<OmniMailOptions>, string> UnusableSettings() => new()
    {
        { o => o.Port = 70000, "Smtp:Port must be between 1 and 65535, not 70000." },
        { o => o.Timeout = TimeSpan.Zero, "Smtp:Timeout must be positive and under 24 days, not 00:00:00." },
        { o => o.Timeout = TimeSpan.FromDays(30), "Smtp:Timeout must be positive and under 24 days, not 30.00:00:00." },
        { o => o.MaxRetries = -1, "Smtp:MaxRetries must be between 0 and 10, not -1." },
        { o => o.MaxRetries = 11, "Smtp:MaxRetries must be between 0 and 10, not 11." },
        { o => o.RetryDelay = TimeSpan.FromSeconds(-1), "Smtp:RetryDelay must be between 0 and 5 minutes, not -00:00:01." },
        { o => o.RetryDelay = TimeSpan.FromMinutes(6), "Smtp:RetryDelay must be between 0 and 5 minutes, not 00:06:00." },
        { o => o.MaxAttachmentBytes = -1, "Smtp:MaxAttachmentBytes cannot be negative, not -1." },
        { o => o.FromAddress = "not an address", "Smtp:FromAddress is not a valid address." },
        { o => o.FromName = "Example\r\nBcc: someone@example.test", "Smtp:FromName must hold a single line." },
        { o => o.FromName = "Example\nSender", "Smtp:FromName must hold a single line." },
        { o => o.TrustedCertificateFingerprints.Add("ABCD"), "Smtp:TrustedCertificateFingerprints holds an entry that is not a SHA-256 fingerprint (64 hexadecimal digits)." },
        { o => o.TrustedCertificateFingerprints.Add(new string('Z', 64)), "Smtp:TrustedCertificateFingerprints holds an entry that is not a SHA-256 fingerprint (64 hexadecimal digits)." },
    };

    [Fact]
    public void The_validator_accepts_usable_settings() =>
        Assert.True(new OmniMailOptionsValidator().Validate(null, SenderFactory.Configured()).Succeeded);

    [Fact]
    public void A_fingerprint_is_normalized_to_upper_case_hexadecimal_without_separators()
    {
        Assert.Equal("ABCDEF01", OmniMailOptionsValidator.NormalizeFingerprint("ab:cd-ef 01"));
        Assert.Equal(string.Empty, OmniMailOptionsValidator.NormalizeFingerprint(null!));
        var options = SenderFactory.Configured(o => o.TrustedCertificateFingerprints.Add(string.Join(':', Enumerable.Repeat("ab", 32))));
        Assert.Empty(OmniMailOptionsValidator.Check(options));
    }

    [Fact]
    public void Null_settings_are_refused() =>
        Assert.Throws<ArgumentNullException>(() => OmniMailOptionsValidator.Check(null!));
}
