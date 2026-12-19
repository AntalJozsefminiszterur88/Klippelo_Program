using System.Net.Http.Headers;
using Klipper.Infrastructure.Utilities;
using Microsoft.Extensions.DependencyInjection;

namespace Klipper.Infrastructure.Network;

public sealed class KlipperApiAuth
{
    public const string SecretEnvironmentVariable = "KLIPPER_API_SECRET";

    private readonly AppDataPaths? appDataPaths;
    private readonly bool hasExplicitSecret;
    private readonly string? explicitSecret;

    [ActivatorUtilitiesConstructor]
    public KlipperApiAuth(AppDataPaths appDataPaths)
    {
        this.appDataPaths = appDataPaths ?? throw new ArgumentNullException(nameof(appDataPaths));
    }

    public KlipperApiAuth(string? explicitSecret)
    {
        this.hasExplicitSecret = true;
        this.explicitSecret = string.IsNullOrWhiteSpace(explicitSecret) ? null : explicitSecret.Trim();
    }

    public string? ResolveSecret()
    {
        if (hasExplicitSecret)
        {
            return explicitSecret;
        }

        var fromEnv = Environment.GetEnvironmentVariable(SecretEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        if (appDataPaths != null)
        {
            var appDataSecret = ReadSecretFromEnvFile(Path.Combine(appDataPaths.RootDirectory, ".env"));
            if (!string.IsNullOrWhiteSpace(appDataSecret))
            {
                return appDataSecret;
            }
        }

        foreach (var startDir in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var secret = FindSecretWalkingUp(startDir);
            if (!string.IsNullOrWhiteSpace(secret))
            {
                return secret;
            }
        }

        return null;
    }

    public AuthenticationHeaderValue CreateBearerHeader()
    {
        var secret = ResolveSecret();
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException(
                "Hiányzik a KLIPPER_API_SECRET kulcs. Állítsd be a Klippelő Program mappában lévő .env fájlban vagy környezeti változóként.");
        }

        return new AuthenticationHeaderValue("Bearer", secret);
    }

    public static string? ReadSecretFromEnvFile(string envFilePath)
    {
        if (string.IsNullOrWhiteSpace(envFilePath) || !File.Exists(envFilePath))
        {
            return null;
        }

        foreach (var rawLine in File.ReadLines(envFilePath))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line["export ".Length..].TrimStart();
            }

            var separatorIndex = line.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var key = line[..separatorIndex].Trim();
            if (!string.Equals(key, SecretEnvironmentVariable, StringComparison.Ordinal))
            {
                continue;
            }

            var value = line[(separatorIndex + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1].Trim();
            }

            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        return null;
    }

    private static string? FindSecretWalkingUp(string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
        {
            return null;
        }

        try
        {
            var dir = new DirectoryInfo(Path.GetFullPath(startDirectory));
            while (dir != null)
            {
                var secret = ReadSecretFromEnvFile(Path.Combine(dir.FullName, ".env"));
                if (!string.IsNullOrWhiteSpace(secret))
                {
                    return secret;
                }

                dir = dir.Parent;
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }
}
