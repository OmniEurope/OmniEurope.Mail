using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace OmniEurope.Mail.Tests;

public sealed class RegistrationTests
{
    [Fact]
    public void The_smtp_section_is_bound_with_the_keys_already_in_use()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Host"] = "smtp.example.test",
            ["Smtp:Port"] = "2525",
            ["Smtp:FromAddress"] = "noreply@example.test",
            ["Smtp:FromName"] = "Example",
            ["Smtp:UserName"] = "mailer",
            ["Smtp:Password"] = "secret",
            ["Smtp:UseStartTls"] = "false",
            ["Smtp:Timeout"] = "00:00:05",
            ["Smtp:TrustedCertificateFingerprints:0"] = new string('a', 64),
        }).Build();

        using var provider = new ServiceCollection().AddLogging().AddOmniMail(configuration).BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<OmniMailOptions>>().Value;

        Assert.Equal(("smtp.example.test", 2525, "noreply@example.test", "Example", "mailer", "secret"), (options.Host, options.Port, options.FromAddress, options.FromName, options.UserName, options.Password));
        Assert.Equal(SmtpSecurity.None, options.EffectiveSecurity);
        Assert.Equal(TimeSpan.FromSeconds(5), options.Timeout);
        Assert.Equal(new string('a', 64), Assert.Single(options.TrustedCertificateFingerprints));
    }

    [Fact]
    public void The_sender_and_the_tester_are_one_singleton()
    {
        using var provider = new ServiceCollection().AddLogging().AddOmniMail(new ConfigurationBuilder().Build()).BuildServiceProvider();

        var sender = provider.GetRequiredService<IEmailSender>();
        Assert.Same(sender, provider.GetRequiredService<ISmtpConnectionTester>());
        Assert.Same(sender, provider.GetRequiredService<IEmailSender>());
        Assert.IsType<MailKitSmtpTransport>(provider.GetRequiredService<ISmtpTransport>());
    }

    [Fact]
    public void Code_settings_have_the_last_word()
    {
        var section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Host"] = "from-config" }).Build();

        using var provider = new ServiceCollection().AddLogging().AddOmniMail(section, o => o.Host = "from-code").BuildServiceProvider();

        Assert.Equal("from-code", provider.GetRequiredService<IOptions<OmniMailOptions>>().Value.Host);
    }

    [Fact]
    public void Settings_from_code_alone_are_enough()
    {
        using var provider = new ServiceCollection().AddLogging().AddOmniMail(section: null, o => o.Port = 465).BuildServiceProvider();

        Assert.Equal(465, provider.GetRequiredService<IOptions<OmniMailOptions>>().Value.Port);
    }

    [Fact]
    public void Unusable_settings_are_refused_when_read()
    {
        using var provider = new ServiceCollection().AddLogging().AddOmniMail(section: null, o => o.Port = 0).BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<OmniMailOptions>>().Value);
        Assert.Contains("Smtp:Port must be between 1 and 65535, not 0.", exception.Failures);
    }

    [Fact]
    public async Task Unusable_settings_stop_the_application_at_startup_with_every_problem()
    {
        using var provider = new ServiceCollection().AddLogging().AddOmniMail(section: null, o =>
        {
            o.Port = 0;
            o.MaxRetries = 11;
        }).BuildServiceProvider();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => ValidateAtStartupAsync(provider));
        Assert.Contains("Smtp:Port must be between 1 and 65535, not 0.", exception.Failures);
        Assert.Contains("Smtp:MaxRetries must be between 0 and 10, not 11.", exception.Failures);
    }

    [Fact]
    public async Task Without_smtp_settings_the_application_still_starts()
    {
        using var provider = new ServiceCollection().AddLogging().AddOmniMail(new ConfigurationBuilder().Build()).BuildServiceProvider();

        await ValidateAtStartupAsync(provider);

        Assert.False(provider.GetRequiredService<IOptions<OmniMailOptions>>().Value.IsConfigured);
    }

    /// <summary>Runs the validation the host runs when it starts, through the validator the target framework offers.</summary>
#if NET11_0_OR_GREATER
    private static async Task ValidateAtStartupAsync(ServiceProvider provider) =>
        await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);
#else
    private static Task ValidateAtStartupAsync(ServiceProvider provider)
    {
        provider.GetRequiredService<IStartupValidator>().Validate();
        return Task.CompletedTask;
    }
#endif

    [Fact]
    public void Null_arguments_are_refused()
    {
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddOmniMail((IConfiguration)null!));
        Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddOmniMail(section: null, configure: null));
    }
}
