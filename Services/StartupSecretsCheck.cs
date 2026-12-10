using System.Security.Cryptography;
using System.Text;

namespace AurionCal.Api.Services;

/// <summary>
/// Refuses to start when a secret or a setting the application cannot work without is missing or unsafe.
/// Docker Compose passes an empty string for a variable that is not set (for example when it is run without
/// Doppler), and the application would otherwise start anyway: with an empty signing key, and with an
/// encryption key derived from an empty string, which silently protects the stored passwords with a guessable key.
/// Only setting names are reported, never values.
/// </summary>
public static class StartupSecretsCheck
{
    private const int MinimumSecretLength = 32;

    // SHA-256 of keys that were published in the development settings of the (public) repository
    private static readonly HashSet<string> KnownDevelopmentSecretHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "481c746843a67c359a79776eaf9edcc9cd37d71684714595c45a5f62e2e43863"
    };

    public static void EnsureValid(IConfiguration configuration, bool isProduction)
    {
        var problems = Validate(configuration, isProduction);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "Invalid configuration, the application will not start:" + Environment.NewLine +
                string.Join(Environment.NewLine, problems.Select(p => " - " + p)));
        }
    }

    public static IReadOnlyList<string> Validate(IConfiguration configuration, bool isProduction)
    {
        var problems = new List<string>();

        var jwtKey = configuration["Jwt:SigningKey"];
        CheckSecret("Jwt:SigningKey", jwtKey, problems, isProduction);

        // LocalEncryptionService reads the ENCRYPTION_KEY environment variable first
        var keyVaultUrl = configuration["KeyVault:KeyVaultUrl"];
        var encryptionKey = (string?)null;
        if (string.IsNullOrWhiteSpace(keyVaultUrl))
        {
            encryptionKey = Environment.GetEnvironmentVariable("ENCRYPTION_KEY") is { Length: > 0 } fromEnvironment
                ? fromEnvironment
                : configuration["Encryption:Key"];
            CheckSecret("Encryption:Key", encryptionKey, problems, isProduction);
        }
        else
        {
            if (!Uri.TryCreate(keyVaultUrl, UriKind.Absolute, out _))
                problems.Add("KeyVault:KeyVaultUrl is not a valid URL.");
            if (string.IsNullOrWhiteSpace(configuration["KeyVault:KeyName"]))
                problems.Add("KeyVault:KeyName is not set.");
        }

        if (isProduction && !string.IsNullOrWhiteSpace(jwtKey) && jwtKey == encryptionKey)
            problems.Add("Jwt:SigningKey and Encryption:Key must be two different secrets.");

        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("ApplicationDbContext")))
            problems.Add("ConnectionStrings:ApplicationDbContext is not set.");

        if (!IsHttpUrl(configuration["ApiSettings:BaseUrl"]))
            problems.Add("ApiSettings:BaseUrl (the Mauria service) is not set or is not an http(s) URL.");

        // The CORS policy of the production environment is built from it
        if (isProduction && !IsHttpUrl(configuration["ApiSettings:Cors"]))
            problems.Add("ApiSettings:Cors (the origin of the web application) is not set or is not an http(s) URL.");

        return problems;
    }

    /// <summary>Whether the value is one of the keys published in the development settings of the repository.</summary>
    public static bool IsKnownDevelopmentSecret(string secret)
        => KnownDevelopmentSecretHashes.Contains(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))));

    private static void CheckSecret(string name, string? value, List<string> problems, bool isProduction)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            problems.Add($"{name} is not set (is the application started through Doppler?).");
            return;
        }

        if (value.Length < MinimumSecretLength)
            problems.Add($"{name} is too short: at least {MinimumSecretLength} characters are required.");

        if (isProduction && IsKnownDevelopmentSecret(value))
            problems.Add($"{name} is a key published in the development settings of the repository: use a secret of your own.");
    }

    private static bool IsHttpUrl(string? value)
        => Uri.TryCreate(value, UriKind.Absolute, out var url)
           && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);
}
