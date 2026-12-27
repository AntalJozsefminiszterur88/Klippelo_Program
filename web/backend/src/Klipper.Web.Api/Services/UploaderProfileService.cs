using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;

namespace Klipper.Web.Api.Services;

public sealed class UploaderProfileService(
    IAppSettingsStore settingsStore,
    ServerTagService serverTagService)
{
    private const int MaxProfileNameLength = 40;

    private static readonly HashSet<string> KnownUploaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Balázs", "Dávid", "Bence", "Máté", "Gergő", "Tamás", "Péter", "László",
        "Zoltán", "András", "Gábor", "Attila", "József", "János", "Csaba", "István",
        "Sándor", "Zsolt", "Bálint", "Márk", "Kristóf", "Norbert", "Levente", "Ádám",
        "Roland", "Richárd", "Patrik", "Krisztián", "Milán", "Kornél", "Dániel"
    };

    public async Task<UploaderProfilesStateDto> GetProfilesAsync(CancellationToken cancellationToken = default)
    {
        var settings = (await settingsStore.LoadAsync(cancellationToken)).Normalized();
        return await BuildStateAsync(settings, warning: null, cancellationToken);
    }

    public async Task<UploaderProfilesStateDto> CreateProfileAsync(
        CreateUploaderProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = ValidateProfileName(request.Name);
        var settings = (await settingsStore.LoadAsync(cancellationToken)).Normalized();

        var customProfiles = settings.UploaderProfiles.ToList();
        if (!customProfiles.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            customProfiles.Add(name);
        }

        var updated = (settings with
        {
            UploaderProfiles = customProfiles,
            ActiveUploaderProfile = request.SetActive ? name : settings.ActiveUploaderProfile,
        }).Normalized();

        await settingsStore.SaveAsync(updated, cancellationToken);

        var (_, warning) = await serverTagService.EnsureTagAsync(updated.ServerUrl, name, isUploader: true, cancellationToken);
        return await BuildStateAsync(updated, warning, cancellationToken);
    }

    public async Task<UploaderProfilesStateDto> SelectActiveProfileAsync(
        SelectUploaderProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = (request.Name ?? string.Empty).Trim();
        var settings = (await settingsStore.LoadAsync(cancellationToken)).Normalized();

        if (string.IsNullOrWhiteSpace(name))
        {
            var cleared = (settings with { ActiveUploaderProfile = string.Empty }).Normalized();
            await settingsStore.SaveAsync(cleared, cancellationToken);
            return await BuildStateAsync(cleared, warning: null, cancellationToken);
        }

        name = ValidateProfileName(name);
        var customProfiles = settings.UploaderProfiles.ToList();
        if (!customProfiles.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            customProfiles.Add(name);
        }

        var updated = (settings with
        {
            ActiveUploaderProfile = name,
            UploaderProfiles = customProfiles,
        }).Normalized();

        await settingsStore.SaveAsync(updated, cancellationToken);
        var (_, warning) = await serverTagService.EnsureTagAsync(updated.ServerUrl, name, isUploader: true, cancellationToken);
        return await BuildStateAsync(updated, warning, cancellationToken);
    }

    public async Task<UploaderProfilesStateDto> DeleteProfileAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new InvalidOperationException("A törlendő profil neve kötelező.");
        }

        var settings = (await settingsStore.LoadAsync(cancellationToken)).Normalized();
        var customProfiles = settings.UploaderProfiles
            .Where(item => !string.Equals(item, trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var active = string.Equals(settings.ActiveUploaderProfile, trimmed, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : settings.ActiveUploaderProfile;

        var updated = (settings with
        {
            UploaderProfiles = customProfiles,
            ActiveUploaderProfile = active,
        }).Normalized();

        await settingsStore.SaveAsync(updated, cancellationToken);
        return await BuildStateAsync(updated, warning: null, cancellationToken);
    }

    private async Task<UploaderProfilesStateDto> BuildStateAsync(
        AppSettings settings,
        string? warning,
        CancellationToken cancellationToken)
    {
        var (serverTags, reachable) = await serverTagService.GetTagsAsync(settings.ServerUrl, cancellationToken);
        var serverByName = serverTags
            .Where(tag => !string.IsNullOrWhiteSpace(tag.Name))
            .GroupBy(tag => tag.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var customSet = new HashSet<string>(settings.UploaderProfiles, StringComparer.OrdinalIgnoreCase);
        var mergedNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string candidate)
        {
            var trimmed = candidate.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && seen.Add(trimmed))
            {
                mergedNames.Add(trimmed);
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.ActiveUploaderProfile))
        {
            AddCandidate(settings.ActiveUploaderProfile);
        }

        foreach (var custom in settings.UploaderProfiles)
        {
            AddCandidate(custom);
        }

        foreach (var serverTag in serverTags.OrderByDescending(tag => tag.UsageCount))
        {
            if (serverTag.IsUploader || KnownUploaderNames.Contains(serverTag.Name.Trim()))
            {
                AddCandidate(serverTag.Name);
            }
        }

        var items = mergedNames
            .Select(name =>
            {
                serverByName.TryGetValue(name, out var remoteTag);
                var isActive = string.Equals(settings.ActiveUploaderProfile, name, StringComparison.OrdinalIgnoreCase);
                return new UploaderProfileItemDto(
                    Name: remoteTag?.Name ?? name,
                    ServerTagId: remoteTag?.Id,
                    IsOnServer: remoteTag is not null,
                    IsCustom: customSet.Contains(name),
                    IsActive: isActive);
            })
            .OrderByDescending(item => item.IsActive)
            .ThenByDescending(item => item.IsOnServer)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new UploaderProfilesStateDto(
            ActiveProfile: settings.ActiveUploaderProfile,
            Profiles: items,
            ServerReachable: reachable,
            Warning: warning);
    }

    private static string ValidateProfileName(string? rawName)
    {
        var trimmed = (rawName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new InvalidOperationException("A profil neve nem lehet üres.");
        }

        if (trimmed.Length > MaxProfileNameLength)
        {
            throw new InvalidOperationException($"A profil neve legfeljebb {MaxProfileNameLength} karakter lehet.");
        }

        return trimmed;
    }
}
