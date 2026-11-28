namespace OmniEurope.Mail;

/// <summary>A mailbox: an address and an optional display name.</summary>
/// <param name="Address">The address, for example <c>someone@example.com</c>.</param>
/// <param name="DisplayName">The name shown by mail clients.</param>
public sealed record EmailAddress(string Address, string? DisplayName = null);
