# Changelog

Notable changes to this project are documented here, following the Keep a Changelog format.

## [Unreleased]

### Added

- `EmailSendStatus.DeliveryUnknown`: the message was entirely transmitted but the server's answer never arrived. An
  application that handles every status, or resends every failed message, must treat this one apart.
- `EmailSendCanceledException`, an `OperationCanceledException` whose `Results` holds the outcome of the messages
  processed before a send or a batch was cancelled.

### Fixed

- A message entirely transmitted is no longer retried when the answer is lost, so it can no longer be delivered several
  times and then reported as failed.
- A server that answers 530 (authentication required) to `MAIL FROM` or `RCPT TO` gives an `AuthenticationFailed`
  result instead of an exception that lost the results of the batch.
- A connection cut or a timeout during the TLS handshake is retried as `ConnectionFailed` or `TimedOut`; `TlsFailed`
  stays for a refused certificate or negotiation. A cancellation during the handshake is reported as a cancellation.
- A temporary (4xx) refusal of the authentication is retried.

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
