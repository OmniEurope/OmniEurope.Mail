using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace OmniEurope.Mail;

/// <summary>Registers the SMTP sender.</summary>
public static class OmniMailServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IEmailSender"/> and <see cref="ISmtpConnectionTester"/> with the settings of the
    /// <c>Smtp</c> section of <paramref name="configuration"/>. Unusable settings stop the application at startup;
    /// missing settings do not (every send then returns <see cref="EmailSendStatus.NotConfigured"/>).
    /// </summary>
    public static IServiceCollection AddOmniMail(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return services.AddOmniMail(configuration.GetSection(OmniMailOptions.SectionName), configure: null);
    }

    /// <summary>
    /// Registers <see cref="IEmailSender"/> and <see cref="ISmtpConnectionTester"/> with the settings of
    /// <paramref name="section"/>, then <paramref name="configure"/>, which has the last word.
    /// </summary>
    public static IServiceCollection AddOmniMail(this IServiceCollection services, IConfiguration? section, Action<OmniMailOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        var builder = services.AddOptions<OmniMailOptions>();
        if (section is not null)
        {
            builder.Bind(section);
        }

        if (configure is not null)
        {
            builder.Configure(configure);
        }

        builder.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<OmniMailOptions>, OmniMailOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISmtpTransport, MailKitSmtpTransport>();
        services.TryAddSingleton<SmtpEmailSender>();
        services.TryAddSingleton<IEmailSender>(provider => provider.GetRequiredService<SmtpEmailSender>());
        services.TryAddSingleton<ISmtpConnectionTester>(provider => provider.GetRequiredService<SmtpEmailSender>());
        return services;
    }
}
