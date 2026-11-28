<!-- SPDX-License-Identifier: EUPL-1.2 -->
# PLAN-002: initial SMTP package

## Goal

One package that .NET applications use to send alerts and notifications by SMTP, instead of each keeping its own
copy of a sender. Server side only, no user interface.

## Scope

- Settings bound to the `Smtp` section, keeping the keys in common use (`Host`, `Port`, `FromAddress`, `FromName`,
  `UserName`, `Password`, `UseStartTls`), plus the security mode, a timeout, retries and an attachment limit.
- `IEmailSender.SendAsync` and `SendBatchAsync`: text and HTML (multipart), several recipients, copy, hidden copy,
  reply-to, capped attachments; a typed result for every message, never a swallowed error.
- Bounded in-memory retries of transient failures; no persistent queue (an application keeps its own outbox).
- Connection test without sending, and a health check built on it.
- Field substitution templates and a minimal common HTML layout, without theme.
- Logs with the subject and masked recipients; never the body or the password.
- `services.AddOmniMail(configuration)`.

## Out of scope

- Reading mail (IMAP, POP3), managing a mail server, any user interface, Razor templates.

## Acceptance criteria

- [x] Unit tests cover the sending logic, the classification of failures, the retries, the validation of messages
  and settings, the templates, the layout, the health check and the masking of logs.
- [x] An integration test against a real SMTP server in a container proves text, HTML and attachment delivery,
  STARTTLS and TLS on connect, and an authentication failure reported as such.
- [x] A test proves that no password, body or full address appears in the logs, against the real server.
- [x] Coverage of both suites together stays at or above 95 % of lines and 85 % of branches, and the CRAP gate passes.
- [ ] Applications that send mail use the package and drop their local SMTP classes (after the first release).
