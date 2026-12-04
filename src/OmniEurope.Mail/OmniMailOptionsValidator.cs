using Microsoft.Extensions.Options;

namespace OmniEurope.Mail;

/// <summary>
/// Refuses unusable settings at startup. Missing host or sender address is not an error: the application then runs
/// without SMTP and every send says so (<see cref="EmailSendStatus.NotConfigured"/>).
/// </summary>
internal sealed class OmniMailOptionsValidator : IValidateOptions<OmniMailOptions>
{
    public ValidateOptionsResult Validate(string? name, OmniMailOptions options)
    {
        var errors = Check(options);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    /// <summary>Every problem of the settings, in English, for the startup error or a settings page.</summary>
    public static IReadOnlyList<string> Check(OmniMailOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        CheckLimits(options, errors);
        CheckSender(options, errors);
        CheckFingerprints(options, errors);
        return errors;
    }

    private static void CheckLimits(OmniMailOptions options, List<string> errors)
    {
        if (options.Port is < 1 or > 65535)
        {
            errors.Add($"Smtp:Port must be between 1 and 65535, not {options.Port}.");
        }

        if (options.Timeout <= TimeSpan.Zero || options.Timeout.TotalMilliseconds > int.MaxValue)
        {
            errors.Add($"Smtp:Timeout must be positive and under 24 days, not {options.Timeout}.");
        }

        if (options.MaxRetries is < 0 or > 10)
        {
            errors.Add($"Smtp:MaxRetries must be between 0 and 10, not {options.MaxRetries}.");
        }

        if (options.RetryDelay < TimeSpan.Zero || options.RetryDelay > TimeSpan.FromMinutes(5))
        {
            errors.Add($"Smtp:RetryDelay must be between 0 and 5 minutes, not {options.RetryDelay}.");
        }

        if (options.MaxAttachmentBytes < 0)
        {
            errors.Add($"Smtp:MaxAttachmentBytes cannot be negative, not {options.MaxAttachmentBytes}.");
        }
    }

    private static void CheckSender(OmniMailOptions options, List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(options.FromAddress) && !EmailMimeBuilder.TryParseMailbox(options.FromAddress, displayName: null, out _))
        {
            errors.Add("Smtp:FromAddress is not a valid address.");
        }

        if (EmailMimeBuilder.HasLineBreak(options.FromName))
        {
            errors.Add("Smtp:FromName must hold a single line.");
        }
    }

    private static void CheckFingerprints(OmniMailOptions options, List<string> errors)
    {
        foreach (var fingerprint in options.TrustedCertificateFingerprints)
        {
            if (NormalizeFingerprint(fingerprint) is not { Length: 64 } normalized || !normalized.All(Uri.IsHexDigit))
            {
                errors.Add("Smtp:TrustedCertificateFingerprints holds an entry that is not a SHA-256 fingerprint (64 hexadecimal digits).");
            }
        }
    }

    /// <summary>Upper-case hexadecimal, colons, dashes and spaces removed.</summary>
    public static string NormalizeFingerprint(string fingerprint) =>
        new([.. (fingerprint ?? string.Empty).Where(c => c is not (':' or '-' or ' ')).Select(char.ToUpperInvariant)]);
}
