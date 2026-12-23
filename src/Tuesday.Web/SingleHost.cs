using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Tuesday.Web;

// Explicit opt-in for one managed Kestrel process. No database or key material in the release.
internal static class SingleHost
{
    internal static void Configure(ConfigurationManager settings)
    {
        var home = settings["SingleHost:DataDirectory"];
        if (string.IsNullOrWhiteSpace(home))
        {
            var release = new DirectoryInfo(AppContext.BaseDirectory);
            Console.WriteLine($"Tuesday production release: {release.FullName}");
            if (release.Parent?.Name != "releases" || release.Parent.Parent == null)
                throw new InvalidOperationException("Set SingleHost:DataDirectory to a persistent private directory outside the release.");
            home = Path.Combine(release.Parent.Parent.FullName, "shared", "tuesday");
        }
        if (!Path.IsPathFullyQualified(home) || Path.GetFullPath(home).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Single-host storage must be an absolute path outside the release.");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(home);
        else Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var database = Path.Combine(home, "tuesday.sqlite");
        if (!File.Exists(database) && !settings.GetValue<bool>("SingleHost:Initialize"))
            throw new InvalidOperationException("Missing production database. Refusing to create an empty replacement.");
        settings["ConnectionStrings:Default"] = new SqliteConnectionStringBuilder
        {
            DataSource = database, ForeignKeys = true, DefaultTimeout = 20
        }.ToString();
        settings["Storage:Root"] = Path.Combine(home, "files");
        settings["Serilog:WriteTo:1:Args:path"] = Path.Combine(home, "logs", "tuesday-.log");
        var path = Path.Combine(home, "identity.pfx");
        var password = settings["IdentityServer:SigningCertificatePassword"];
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(settings["IdentityServer:ClientSecret"]))
            throw new InvalidOperationException("Configure the identity secrets for this installation.");
        if (!File.Exists(path))
        {
            if (!settings.GetValue<bool>("SingleHost:Initialize") || File.Exists(database))
                throw new InvalidOperationException("Missing production signing key. Restore it from backup.");
            using var rsa = RSA.Create(3072);
            var request = new CertificateRequest("CN=Tuesday-Identity", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var now = DateTimeOffset.UtcNow;
            using var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(3));
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(cert.Export(X509ContentType.Pfx, password));
        }
        settings["IdentityServer:SigningCertificatePath"] = path;
        var bridge = Path.Combine(home, "hermes.json");
        if (File.Exists(bridge))
        {
            using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(bridge));
            var tenantId = file.RootElement.GetProperty("tenant").GetGuid();
            var section = settings.GetSection($"Hermes:Tenants:{tenantId}");
            section["Endpoint"] = "http://127.0.0.1:18642/v1/chat/completions";
            section["ApiKey"] = file.RootElement.GetProperty("token").GetString();
            section["ManagedProfiles"] = "true";
            section["ActivationFile"] = Path.Combine(home, $"hermes-{tenantId}.enabled");
        }
    }
}
