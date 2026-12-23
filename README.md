<!-- SPDX-License-Identifier: EUPL-1.2 -->
```text
          ███╗   ███╗ █████╗ ██╗██╗
          ████╗ ████║██╔══██╗██║██║
          ██╔████╔██║███████║██║██║
          ██║╚██╔╝██║██╔══██║██║██║
          ██║ ╚═╝ ██║██║  ██║██║███████╗
          ╚═╝     ╚═╝╚═╝  ╚═╝╚═╝╚══════╝
SMTP  ·  Typed results  ·  Retries  ·  Health check
```

# LyraEuropa.Mail

SMTP sending for .NET applications, for alerts and notifications: text and HTML messages, attachments, batches over
one connection, bounded retries of transient failures, **a typed result for every message**, a connection test for
settings pages and a health check. Built on [MailKit](https://github.com/jstedfast/MailKit); no user interface.
Licensed under EUPL-1.2, one NuGet package for `net10.0` and `net11.0`.

## Usage

```powershell
dotnet add package LyraEuropa.Mail
```

```csharp
builder.Services.AddLyraMail(builder.Configuration);          // reads the "Smtp" section

// anywhere, through dependency injection
var result = await sender.SendAsync(new EmailMessage
{
    Subject = "Disk almost full",
    To = [new EmailAddress("ops@example.com", "Operations")],
    TextBody = "The data volume is 95 % full.",
    HtmlBody = "<p>The data volume is <strong>95 %</strong> full.</p>",
});
if (!result.IsSuccess)
{
    // result.Status says why: NotConfigured, InvalidMessage, ConnectionFailed, TimedOut, TlsFailed,
    // AuthenticationFailed, SenderRejected, RecipientRejected, MessageRejected or DeliveryUnknown; result.Detail
    // gives the reason. DeliveryUnknown is not a safe one to send again: see "Delivery unknown" below.
}
```

`IEmailSender.SendAsync` never throws for an SMTP failure: the result reports it. Only a cancellation the caller
asked for, a null argument or a programming error propagates.

### Delivery unknown

A server accepts a message only once it has its end. Once that end has been handed to the network, a missing answer
(timeout, lost connection, cancellation) no longer says whether the server accepted the message, or even received it.
The result is then `DeliveryUnknown`, and the package does not retry it. An interruption before that point is an ordinary
failure, retried like the others, or a cancellation: the message was not accepted.

What an application does with `DeliveryUnknown`:

- never send the message again automatically, from an outbox either: the recipient may receive it twice;
- tell the user that the message may have been sent, neither "sent" nor "failed", and let them decide to send it again.

```csharp
var text = result.Status switch
{
    EmailSendStatus.Sent => "Sent.",
    EmailSendStatus.DeliveryUnknown => "The message may have been sent. Check with the recipient before sending it again.",
    _ => "Not sent.",
};
```

### Cancellation

A cancelled send throws `EmailSendCanceledException`, an `OperationCanceledException`. Its `Results` holds one result
for each of the first messages of the batch, at the same indexes, including those already sent; a message without a
result was not sent. When the cancellation arrives once the end of a message is handed to the network, that message has a
result, `DeliveryUnknown` unless the server's answer was received first: it is returned (there is nothing else to cancel)
or carried by the exception (further messages remain to be sent). While the end itself is being written, the cancellation
waits for that write, at most `Timeout`.

```csharp
try
{
    await sender.SendBatchAsync(messages, cancellationToken);
}
catch (EmailSendCanceledException canceled)
{
    // messages[i] for i < canceled.Results.Count has its outcome; the others were not sent.
}
```

## Settings

The `Smtp` section of the host configuration (appsettings, `Smtp__Host` environment variables, a secret store
provider...), then `AddLyraMail(section, o => ...)`, which has the last word:

| Setting | Default | Purpose |
|---|---|---|
| `Host` | none | Server host name. Without it (or without `FromAddress`) SMTP is not configured and every send returns `NotConfigured`; the application still starts. |
| `Port` | `587` | Server port. |
| `FromAddress`, `FromName` | none | The sender. |
| `UserName`, `Password` | none | Credentials; without a user name the client does not authenticate. |
| `Security` | `StartTls` | `None`, `StartTls` (refused when the server does not offer it) or `SslOnConnect` (usually port 465). |
| `UseStartTls` | none | Earlier form of `Security`, still read: `false` means `None`. `Security` wins when both are set. |
| `TrustedCertificateFingerprints` | empty | SHA-256 fingerprints of server certificates accepted although their chain does not validate (a self-signed certificate). Every other certificate must validate. |
| `Timeout` | `00:00:30` | Time allowed for each network operation. |
| `MaxRetries` | `2` | Further attempts after a transient failure (connection lost, timeout, 4xx reply); `0` disables them. |
| `RetryDelay` | `00:00:02` | Wait before the first retry; it doubles at each further retry. |
| `MaxAttachmentBytes` | `10485760` (10 MiB) | Largest total size of the attachments of one message. |

Unusable values (a port out of range, a negative limit, a malformed sender address or fingerprint) stop the
application at startup with the list of problems.

The password is read from the configuration and never stored or logged by the package: keep it in the
application's secret store or an environment variable, never in a committed file.

## What the package does

- **Messages**: subject on one line, `To`, `Cc`, `Bcc`, `ReplyTo`, a text body, an HTML body or both
  (`multipart/alternative`), attachments capped in total. A message without a recipient or a body, with a malformed
  address, a line break in a header value or attachments over the limit is refused as `InvalidMessage` before any
  connection.
- **Batches**: `SendBatchAsync` sends several messages over one connection, in order, one result per message at
  the same index. A refused recipient, even one among several, fails its whole message, which then reaches nobody, and
  no other message; when the connection itself cannot be made (unreachable server, TLS, credentials) the remaining
  messages get that same failure without further attempts.
- **Retries**: a transient failure (connection refused or lost, including during the TLS handshake, timeout, 4xx reply,
  also to the authentication) is retried `MaxRetries` times with a doubling delay, reconnecting when needed; a permanent
  one (5xx reply, refused credentials, refused certificate, a server that demands authentication) is never retried, and
  neither is a message whose end was handed to the network and whose answer was not received (`DeliveryUnknown`).
  Retries happen in memory: a message that must survive a restart belongs in the application's own outbox.
- **Connection test**: `ISmtpConnectionTester.TestAsync()` connects, secures and authenticates without sending
  anything; `TestAsync(options)` tests settings a page has not saved yet.
- **Health check**: `services.AddHealthChecks().AddCheck<SmtpHealthCheck>("smtp")`. Healthy when the server
  answers and accepts the credentials, and also without settings (its `status` data then says `NotConfigured`): an
  application that runs without mail is not a failing one. Any failure takes the registration's failure status, and the
  description names the status without the server's reply, which `ISmtpConnectionTester` gives.
- **Templates**: `EmailTemplate.Fill` and `EmailTemplate.FillHtml` replace `{{Field}}` with its value, HTML-encoded
  in the HTML form; a field without a value is an error, never an empty string.
- **Layout**: `EmailHtmlLayout.Wrap(title, bodyHtml, footerHtml)` gives a minimal HTML document (header, body,
  footer) without theme or stylesheet.
- **Logs**: one entry per message with the subject, the masked recipients (`s***@example.com`), the status, the
  attempts and the SMTP code. Never a body, a password, a full address or the server's reply text (which may quote an
  address). Control characters and line separators of a subject or an address are written as spaces.

## What it does not do

- No persistent queue: the result tells the application what to keep and retry later.
- No reading of mail (IMAP, POP3) and no management of a mail server (accounts, DNS, mailboxes).
- No user interface: a settings page belongs to the application or its UI library.
- No alert about its own host: a frozen server cannot send the alert of its own failure, so such an alert needs a
  probe running on another machine.

## Dependencies

| Package | Licence | Why |
|---|---|---|
| `MailKit` (with `MimeKit.Core`) | MIT | The SMTP client and the MIME builder. |
| `Microsoft.Extensions.Options.ConfigurationExtensions`, `Microsoft.Extensions.Logging.Abstractions`, `Microsoft.Extensions.Diagnostics.HealthChecks.Abstractions` | MIT | Settings binding, logging and the health check contract, without any ASP.NET Core framework. |

Their transitive Microsoft.Extensions packages (configuration, options, primitives, dependency injection abstractions)
are MIT too. [NOTICE.md](https://github.com/LyraEuropa/LyraEuropa.Mail/blob/main/NOTICE.md) lists every runtime dependency with its version and licence for each target.

The tests use xUnit v3 (Apache-2.0), Testcontainers (MIT) and the Mailpit SMTP server image (MIT).

## Build and test

```powershell
dotnet build LyraEuropa.Mail.slnx
dotnet test --project tests/LyraEuropa.Mail.Tests/LyraEuropa.Mail.Tests.csproj                          # unit tests
dotnet test --project tests/LyraEuropa.Mail.IntegrationTests/LyraEuropa.Mail.IntegrationTests.csproj    # real SMTP servers, Docker required
```

CI runs both suites on both targets, merges their coverage and fails under 95 % of lines or 85 % of branches, or
when a source file leaves a line or a branch unrun that `.config/coverage-exceptions.json` does not admit with its
reason (`scripts/coverage-gate.ps1`), or when a method scores above 30 on CRAP (`scripts/crap-gate.ps1`); both gates are
first proven on the fixtures of `scripts/fixtures`, and `scripts/test-count-gate.ps1` fails a suite that ran fewer
tests than its minimum. The package is checked against the project by `scripts/package-gate.ps1` (also proven on
contaminated copies), packed a second time to require identical bytes (the pack time is the HEAD commit time), and
recorded with its SHA-256, commit and CI run in `provenance.json`
(`scripts/package-provenance-gate.ps1`, proven on faulty copies by `scripts/package-provenance-gate-fixtures.ps1`),
which the publish workflow verifies before pushing to NuGet.org.
It also fails when the public surface of either target differs from `docs/public-api.txt`
(`scripts/public-api.ps1`; after an intended API change, run it with `-Update` and commit the baseline).

Before building, CI checks that the SDK is on the line and above the floor of `global.json` (`scripts/sdk-band.ps1`),
that every package and tool is reviewed in `.config/dependency-policy.json` (a newer stable version on nuget.org is
reported as a warning), and that every workflow action is pinned by a commit SHA (`scripts/dependency-policy.ps1`, `-SkipCatalogCheck`
offline). Each project commits its `packages.lock.json` and CI restores with `--locked-mode`: after a dependency change,
run `dotnet restore` and commit the updated lock files. CI then regenerates the CycloneDX SBOM `docs/sbom.cdx.json`, `docs/third-party-packages.json` and `NOTICE.md` from those lock files (`scripts/generate-sbom.ps1`), fails when a runtime dependency carries a licence outside `.config/license-policy.json` (`scripts/test-sbom.ps1`, its licence evaluation first proven both ways by `scripts/license-expression-fixtures.ps1`) or when the committed files differ: after a dependency change, run both scripts and commit their output.

The integration suite starts two Mailpit servers in containers limited to half a CPU and 256 MiB each, one with
STARTTLS and one with TLS on connect, both requiring an account and presenting a certificate generated by the test.
It proves delivery of text, HTML and attachments, batches, a refused recipient, a refused password, an untrusted
certificate, a closed port, the connection test, the health check, and that no password, body or full address
reaches the logs.

## Licence

[EUPL-1.2](https://github.com/LyraEuropa/LyraEuropa.Mail/blob/main/LICENSE).
