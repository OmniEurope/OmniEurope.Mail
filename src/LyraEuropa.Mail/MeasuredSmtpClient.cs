using MailKit;
using MailKit.Net.Smtp;
using MimeKit;
using MimeKit.IO;

namespace LyraEuropa.Mail;

/// <summary>A MailKit client that gives <see cref="BodyTransmission"/> the exact size a message takes on the network.</summary>
internal sealed class MeasuredSmtpClient(WrittenByteCounter counter) : SmtpClient(counter)
{
    /// <summary>Sends one message, followed by <paramref name="transmission"/>.</summary>
    public async Task SendAsync(MimeMessage message, BodyTransmission transmission)
    {
        counter.Message = transmission;
        try
        {
            await this.SendAsync(message, transmission.Token, transmission).ConfigureAwait(false);
        }
        finally
        {
            counter.Message = null;
        }
    }

    /// <summary>
    /// Leaves DATA as the only way to send a message, so that its end is always the same marker: MailKit would send a
    /// binary part with BDAT, whose end is a byte count. To call once connected and authenticated, because each EHLO
    /// restores the extensions.
    /// </summary>
    public void SendWithDataOnly()
    {
        Capabilities.Disable(SmtpCapability.BinaryMime);
        Capabilities.Disable(SmtpCapability.Chunking);
    }

    /// <summary>MailKit calls this with the final formatting, before MAIL FROM, whenever a progress is given.</summary>
    protected override async Task<long> GetSizeAsync(FormatOptions options, MimeMessage message, CancellationToken cancellationToken)
    {
        using var measure = new MeasuringStream();
        using var encoded = new FilteredStream(measure);
        encoded.Add(new SmtpDataFilter());
        await message.WriteToAsync(options, encoded, cancellationToken).ConfigureAwait(false);
        await encoded.FlushAsync(cancellationToken).ConfigureAwait(false);
        counter.Message!.Expect(measure.Length);
        return await base.GetSizeAsync(options, message, cancellationToken).ConfigureAwait(false);
    }
}
