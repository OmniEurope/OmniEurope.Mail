using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

[assembly: AssemblyFixture(typeof(OmniEurope.Mail.IntegrationTests.MailpitFixture))]

namespace OmniEurope.Mail.IntegrationTests;

/// <summary>
/// Two real SMTP servers (Mailpit) in containers limited to half a CPU and 256 MiB each. Both require an account and
/// present a self-signed certificate generated here, so its fingerprint can be pinned: <see cref="StartTls"/> offers
/// STARTTLS (and no authentication before it), <see cref="ImplicitTls"/> speaks TLS from the first byte. Recipients
/// at <c>blocked.test</c> are refused.
/// </summary>
public sealed class MailpitFixture : IAsyncLifetime
{
    public const string UserName = "mailer";
    public const string Password = "Integration-Pa55word";
    private const string Image = "axllent/mailpit:v1.34";

    public MailpitServer StartTls { get; private set; } = null!;

    public MailpitServer ImplicitTls { get; private set; } = null!;

    /// <summary>The SHA-256 fingerprint of the servers' certificate.</summary>
    public string Fingerprint { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
        Fingerprint = Convert.ToHexString(SHA256.HashData(certificate.RawData));
        var certificatePem = Encoding.ASCII.GetBytes(certificate.ExportCertificatePem());
        var keyPem = Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem());

        StartTls = await MailpitServer.StartAsync(Image, certificatePem, keyPem, implicitTls: false);
        ImplicitTls = await MailpitServer.StartAsync(Image, certificatePem, keyPem, implicitTls: true);
    }

    public async ValueTask DisposeAsync()
    {
        if (StartTls is not null)
        {
            await StartTls.DisposeAsync();
        }

        if (ImplicitTls is not null)
        {
            await ImplicitTls.DisposeAsync();
        }
    }

    /// <summary>Settings for one of the servers, the certificate pinned, retries off and short timeouts.</summary>
    public OmniMailOptions Options(MailpitServer server, Action<OmniMailOptions>? change = null)
    {
        var options = new OmniMailOptions
        {
            Host = server.Host,
            Port = server.SmtpPort,
            Security = server.ImplicitTls ? SmtpSecurity.SslOnConnect : SmtpSecurity.StartTls,
            FromAddress = "noreply@example.test",
            FromName = "Integration",
            UserName = UserName,
            Password = Password,
            Timeout = TimeSpan.FromSeconds(10),
            MaxRetries = 0,
        };
        options.TrustedCertificateFingerprints.Add(Fingerprint);
        change?.Invoke(options);
        return options;
    }
}

/// <summary>One Mailpit container: its SMTP port and its HTTP API, which tells what the server received.</summary>
public sealed class MailpitServer : IAsyncDisposable
{
    private readonly IContainer _container;
    private readonly HttpClient _api;

    private MailpitServer(IContainer container, bool implicitTls)
    {
        _container = container;
        ImplicitTls = implicitTls;
        _api = new HttpClient { BaseAddress = new Uri($"http://{container.Hostname}:{container.GetMappedPublicPort(8025)}/api/v1/") };
    }

    public bool ImplicitTls { get; }

    public string Host => _container.Hostname;

    public int SmtpPort => _container.GetMappedPublicPort(1025);

    public static async Task<MailpitServer> StartAsync(string image, byte[] certificatePem, byte[] keyPem, bool implicitTls)
    {
        var container = new ContainerBuilder(image)
            .WithPortBinding(1025, assignRandomHostPort: true)
            .WithPortBinding(8025, assignRandomHostPort: true)
            .WithResourceMapping(certificatePem, FilePath.Of("/certs/cert.pem"))
            .WithResourceMapping(keyPem, FilePath.Of("/certs/key.pem"))
            .WithEnvironment("MP_SMTP_TLS_CERT", "/certs/cert.pem")
            .WithEnvironment("MP_SMTP_TLS_KEY", "/certs/key.pem")
            .WithEnvironment(implicitTls ? "MP_SMTP_REQUIRE_TLS" : "MP_SMTP_REQUIRE_STARTTLS", "true")
            .WithEnvironment("MP_SMTP_AUTH", $"{MailpitFixture.UserName}:{MailpitFixture.Password}")
            .WithEnvironment("MP_SMTP_ALLOWED_RECIPIENTS", @"@example\.test$")
            .WithEnvironment("MP_SMTP_DISABLE_RDNS", "true")
            .WithCreateParameterModifier(parameters =>
            {
                parameters.HostConfig ??= new HostConfig();
                parameters.HostConfig.NanoCPUs = 500_000_000;
                parameters.HostConfig.Memory = 256L * 1024 * 1024;
            })
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/readyz")))
            .Build();
        await container.StartAsync();
        return new MailpitServer(container, implicitTls);
    }

    /// <summary>Forgets every message received so far.</summary>
    public async Task ClearAsync(CancellationToken cancellationToken)
    {
        using var response = await _api.DeleteAsync("messages", cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>The messages received, newest first, as the API lists them.</summary>
    public async Task<IReadOnlyList<JsonElement>> MessagesAsync(CancellationToken cancellationToken)
    {
        var list = await _api.GetFromJsonAsync<JsonElement>("messages", cancellationToken);
        return [.. list.GetProperty("messages").EnumerateArray()];
    }

    /// <summary>One received message in full: bodies, recipients, attachments.</summary>
    public Task<JsonElement> MessageAsync(string id, CancellationToken cancellationToken) =>
        _api.GetFromJsonAsync<JsonElement>($"message/{id}", cancellationToken);

    /// <summary>The bytes of one part (an attachment) of a received message.</summary>
    public Task<byte[]> PartAsync(string id, string partId, CancellationToken cancellationToken) =>
        _api.GetByteArrayAsync($"message/{id}/part/{partId}", cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _api.Dispose();
        await _container.DisposeAsync();
    }
}
