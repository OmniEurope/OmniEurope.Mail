using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LyraEuropa.Mail;

/// <summary>Registers the SMTP sender.</summary>
public static class LyraMailServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IEmailSender"/> and <see cref="ISmtpConnectionTester"/> with the settings of the
    /// <c>Smtp</c> section of <paramref name="configuration"/>. Unusable settings stop the application at startup;
    /// missing settings do not (every send then returns <see cref="EmailSendStatus.NotConfigured"/>).
    /// </summary>
    public static IServiceCollection AddLyraMail(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return services.AddLyraMail(configuration.GetSection(LyraMailOptions.SectionName), configure: null);
    }

    /// <summary>
    /// Registers <see cref="IEmailSender"/> and <see cref="ISmtpConnectionTester"/> with the settings of
    /// <paramref name="section"/>, then <paramref name="configure"/>, which has the last word.
    /// </summary>
    public static IServiceCollection AddLyraMail(this IServiceCollection services, IConfiguration? section, Action<LyraMailOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        var builder = services.AddOptions<LyraMailOptions>();
        if (section is not null)
        {
            builder.Bind(section);
        }

        if (configure is not null)
        {
            builder.Configure(configure);
        }

        builder.ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<LyraMailOptions>, LyraMailOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISmtpTransport, MailKitSmtpTransport>();
        services.TryAddSingleton<SmtpEmailSender>();
        services.TryAddSingleton<IEmailSender>(provider => provider.GetRequiredService<SmtpEmailSender>());
        services.TryAddSingleton<ISmtpConnectionTester>(provider => provider.GetRequiredService<SmtpEmailSender>());
        return services;
    }
}
