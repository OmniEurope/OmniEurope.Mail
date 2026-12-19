# Changelog

Notable changes to this project are documented here, following the Keep a Changelog format.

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
