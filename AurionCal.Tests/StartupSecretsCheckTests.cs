using AurionCal.Api.Services;
using Microsoft.Extensions.Configuration;

namespace AurionCal.Tests;

public sealed class StartupSecretsCheckTests : IDisposable
{
    // LocalEncryptionService reads ENCRYPTION_KEY first: keep the machine of the developer out of the tests
    private readonly string? _previousEncryptionKey = Environment.GetEnvironmentVariable("ENCRYPTION_KEY");

    public StartupSecretsCheckTests() => Environment.SetEnvironmentVariable("ENCRYPTION_KEY", null);

    public void Dispose() => Environment.SetEnvironmentVariable("ENCRYPTION_KEY", _previousEncryptionKey);

    private const string JwtKey = "jwt-signing-key-0123456789-abcdefghijklmnop";
    private const string EncryptionKey = "encryption-key-0123456789-abcdefghijklmn";

    // The key that was published in the development settings of the repository
    private const string PublishedDevelopmentKey = "HXcPbEwYjFLUyuE+MeAdURkKXQtCPLoq7kTcjmNp6jQ=";

    private static Dictionary<string, string?> Valid() => new()
    {
        ["Jwt:SigningKey"] = JwtKey,
        ["Encryption:Key"] = EncryptionKey,
        ["ConnectionStrings:ApplicationDbContext"] = "Host=postgres;Database=aurioncal",
        ["ApiSettings:BaseUrl"] = "http://mauria:8080",
        ["ApiSettings:Cors"] = "https://aurioncal.example.com",
    };

    private static IReadOnlyList<string> Check(bool production, Action<Dictionary<string, string?>>? change = null)
    {
        var values = Valid();
        change?.Invoke(values);
        return StartupSecretsCheck.Validate(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), production);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AValidConfiguration_HasNoProblem(bool production)
        => Assert.Empty(Check(production));

    // ---- the secrets ----------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]     // what Docker Compose passes for a variable that is not set
    [InlineData("   ")]
    public void AMissingSigningKey_IsRefused(string? value)
        => Assert.Contains(Check(true, v => v["Jwt:SigningKey"] = value), p => p.StartsWith("Jwt:SigningKey is not set"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AMissingEncryptionKey_IsRefused(string? value)
    {
        // an empty key would not be refused by the encryption service: it derives a guessable key from it
        var problems = Check(true, v => v["Encryption:Key"] = value);

        Assert.Contains(problems, p => p.StartsWith("Encryption:Key is not set"));
    }

    [Fact]
    public void AShortKey_IsRefused()
        => Assert.Contains(Check(true, v => v["Jwt:SigningKey"] = "too-short"), p => p.Contains("too short"));

    [Fact]
    public void TheEnvironmentVariableOfTheEncryptionKey_TakesPrecedence_LikeInTheEncryptionService()
    {
        Environment.SetEnvironmentVariable("ENCRYPTION_KEY", "too-short");

        Assert.Contains(Check(true), p => p.StartsWith("Encryption:Key is too short"));
    }

    [Fact]
    public void WithKeyVault_TheLocalEncryptionKeyIsNotRequired()
        => Assert.Empty(Check(true, v =>
        {
            v["Encryption:Key"] = "";
            v["KeyVault:KeyVaultUrl"] = "https://vault.example.com";
            v["KeyVault:KeyName"] = "aurioncal";
        }));

    [Fact]
    public void WithKeyVault_ItsSettingsAreChecked()
    {
        var problems = Check(true, v =>
        {
            v["KeyVault:KeyVaultUrl"] = "not a url";
            v["KeyVault:KeyName"] = "";
        });

        Assert.Contains(problems, p => p.StartsWith("KeyVault:KeyVaultUrl"));
        Assert.Contains(problems, p => p.StartsWith("KeyVault:KeyName"));
    }

    [Fact]
    public void InProduction_ThePublishedDevelopmentKeyIsRefused()
    {
        var problems = Check(true, v =>
        {
            v["Jwt:SigningKey"] = PublishedDevelopmentKey + "0123456789";   // long enough, but not the published one
            v["Encryption:Key"] = PublishedDevelopmentKey;
        });

        Assert.Contains(problems, p => p.StartsWith("Encryption:Key is a key published"));
        Assert.DoesNotContain(problems, p => p.StartsWith("Jwt:SigningKey is a key published"));
    }

    [Fact]
    public void InDevelopment_ThePublishedKeyIsAccepted()
        => Assert.Empty(Check(false, v => { v["Jwt:SigningKey"] = PublishedDevelopmentKey; v["Encryption:Key"] = PublishedDevelopmentKey; }));

    [Fact]
    public void InProduction_TheTwoSecretsMustDiffer()
        => Assert.Contains(Check(true, v => v["Encryption:Key"] = JwtKey), p => p.Contains("two different secrets"));

    [Fact]
    public void InDevelopment_TheTwoSecretsMayBeTheSame()
        => Assert.Empty(Check(false, v => v["Encryption:Key"] = JwtKey));

    [Fact]
    public void KnownDevelopmentSecret_IsRecognizedWithoutBeingStoredInTheCode()
    {
        Assert.True(StartupSecretsCheck.IsKnownDevelopmentSecret(PublishedDevelopmentKey));
        Assert.False(StartupSecretsCheck.IsKnownDevelopmentSecret(JwtKey));
    }

    [Fact]
    public void TheMessageNeverContainsAValue()
    {
        var values = Valid();
        values["Jwt:SigningKey"] = "short-secret-value";
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        var error = Assert.Throws<InvalidOperationException>(() => StartupSecretsCheck.EnsureValid(config, true));

        Assert.DoesNotContain("short-secret-value", error.Message);
        Assert.Contains("Jwt:SigningKey", error.Message);
    }

    // ---- the other settings the application cannot work without -------------------------------------

    [Fact]
    public void AMissingConnectionString_IsRefused()
        => Assert.Contains(Check(true, v => v["ConnectionStrings:ApplicationDbContext"] = ""), p => p.Contains("ConnectionStrings"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mauria:8080")]   // no scheme
    [InlineData("ftp://mauria")]
    public void AnInvalidMauriaUrl_IsRefused(string? url)
        => Assert.Contains(Check(true, v => v["ApiSettings:BaseUrl"] = url), p => p.Contains("ApiSettings:BaseUrl"));

    [Fact]
    public void InProduction_TheCorsOriginIsRequired()
        => Assert.Contains(Check(true, v => v["ApiSettings:Cors"] = ""), p => p.Contains("ApiSettings:Cors"));

    [Fact]
    public void InDevelopment_TheCorsOriginIsNotRequired()
        => Assert.Empty(Check(false, v => v["ApiSettings:Cors"] = ""));

    [Fact]
    public void AllProblemsAreReportedAtOnce()
    {
        var problems = Check(true, v =>
        {
            v["Jwt:SigningKey"] = "";
            v["Encryption:Key"] = "";
            v["ApiSettings:BaseUrl"] = "";
        });

        Assert.Equal(3, problems.Count);
    }
}
