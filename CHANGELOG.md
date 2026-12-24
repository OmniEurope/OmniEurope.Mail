# Changelog

Notable changes to this project are documented here, following the Keep a Changelog format.

## [Unreleased]

## [1.1.0] - 2026-12-24

### Upgrading

- A project that itself pins a Microsoft.Extensions package the library depends on below 10.0.16 (`net10.0`) or 11.0.1
  (`net11.0`), or MailKit or MimeKit.Core below 5.2.0, must raise it: otherwise its restore fails with NU1605.
- A project that references the `MimeKit` package itself at an older version gets no restore error: raise it to 5.2.0
  too, and read the compatibility notes of MimeKit 5.1.
- Handle the new `EmailSendStatus.DeliveryUnknown`, and do not resend such a message automatically.
- Review code that relies on how a send is cancelled, on `SmtpHealthCheck` being `Degraded` without SMTP settings or on
  its description, on `BDAT`, or on `ParserOptions.Default`: see "Changed" below.

### Added

- `EmailSendStatus.DeliveryUnknown`: the end of the message was handed to the network but the server's answer was not
  received, so the server may have accepted the message.
- `EmailSendCanceledException`, an `OperationCanceledException` whose `Results` holds the outcome of the messages
  processed before a send or a batch was cancelled.

### Changed

- A `switch` over `EmailSendStatus` with a default (`_`) arm compiles without a warning and treats `DeliveryUnknown`
  like any other failure: give it its own arm. An application that resends every message that is not `Sent` must not
  resend this one automatically.
- A cancellation that arrives once the end of the message is handed to the network returns a result (`DeliveryUnknown`,
  or the server's answer when it was received first) instead of throwing. In a batch, the exception that stops the next
  message carries that result.
- A cancelled send throws `EmailSendCanceledException`. `catch (OperationCanceledException)` still matches it, but
  `catch (TaskCanceledException)` no longer matches a cancellation during the delay before a retry.
- A cancellation that arrives while the end of the message is being written takes effect once that write finishes, at
  most `Timeout` later: stopping it halfway would not tell whether the message left.
- Messages are always sent with `DATA`; `BDAT` is not used even when the server offers `BINARYMIME` and `CHUNKING`.
- `SmtpHealthCheck` reports an application without SMTP settings `Healthy`, no longer `Degraded`, so .NET no longer
  logs a warning at every probe. A monitor that needs to know that mail is off reads the `status` data, which says
  `NotConfigured`.
- The description of a failed `SmtpHealthCheck` names the status only. The reason stays available from
  `ISmtpConnectionTester`.
- The package requires the Microsoft.Extensions 10.0.16 packages on `net10.0` and 11.0.1 on `net11.0`.
- The package requires MailKit 5.2.0, which brings MimeKit.Core 5.2.0.
- Addresses are parsed with MimeKit's defaults, which refuse a bare address without a domain; `ParserOptions.Default`
  is no longer read.

### Security

- MailKit and MimeKit 5.2.0 bring their security fixes, among them in MIME and header parsing and in the NTLM and
  SCRAM authentications.

### Fixed

- A message is no longer retried when its end was handed to the network and the answer is lost, so it can no longer be
  delivered several times and then reported as failed. An interruption before that point, when the server cannot have
  accepted the message, is still retried.
- A server that answers 530 (authentication required) to `MAIL FROM` or `RCPT TO` gives an `AuthenticationFailed`
  result instead of an exception that lost the results of the batch. The next messages of the batch are still tried:
  the connection works, and a server may demand authentication for one sender or recipient only.
- A connection cut or a timeout during the TLS handshake is retried as `ConnectionFailed` or `TimedOut`; `TlsFailed`
  stays for a refused certificate or negotiation. A cancellation during the handshake is reported as a cancellation.
- A temporary (4xx) refusal of the authentication is retried.
- The server's reply, which may quote an address or an account name, no longer reaches the logs through the
  description of `SmtpHealthCheck`.
- An attachment declared `message/rfc822` that does not hold a message gives an `InvalidMessage` result instead of a
  `FormatException` that interrupted the batch.
- A line break or another control character of a subject, a recipient or a tested host name no longer starts a new
  line in the logs.

## [1.0.0]

Formerly OmniEurope.Mail. The package is renamed LyraEuropa.Mail and its version restarts at 1.0.0.

### Added

- `IEmailSender`: `SendAsync` and `SendBatchAsync` over one connection, text and HTML bodies, `Cc`, `Bcc`,
  `ReplyTo`, attachments capped in total, a typed `EmailSendResult` for every message.
- Bounded in-memory retries of transient failures (connection lost, timeout, 4xx reply) with a doubling delay.
- `ISmtpConnectionTester`: connection, TLS and authentication test without sending, for configured or candidate
  settings; `SmtpHealthCheck` built on it.
- `LyraMailOptions` bound to the `Smtp` section, with startup validation and pinned fingerprints for self-signed
  server certificates; registration through `AddLyraMail`.
- `EmailTemplate` field substitution (HTML-encoded values in HTML) and `EmailHtmlLayout` minimal layout.
- Logs with the subject and masked recipients only.
- Unit tests, and integration tests against real SMTP servers in resource-limited containers.
