using System.Net;
using System.Text;
using System.Text.Json;
using Klipper.Core.Models;
using Klipper.Infrastructure.Network;
using Klipper.Infrastructure.Scanning;
using Klipper.Infrastructure.Settings;
using Klipper.Infrastructure.Utilities;
using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klipper.Tests;

public sealed class UploaderProfileTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-profile-tests", Guid.NewGuid().ToString("N"));

    public UploaderProfileTests()
    {
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CreateSelectAndDeleteProfile_SyncsWithServerAndDeduplicates()
    {
        var store = new JsonAppSettingsStore(new AppDataPaths(Path.Combine(root, "appdata")));
        await store.SaveAsync(new AppSettings(root, root, "https://example.test"));

        var serverTags = new List<(int Id, string Name, int Count)>
        {
            (36, "Balázs", 500),
            (41, "Hearts Of Iron IV", 200),
        };
        var nextId = 150;

        var factory = new StubHttpFactory(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var json = JsonSerializer.Serialize(serverTags.Select(t => new { id = t.Id, name = t.Name, usage_count = t.Count }));
                return JsonResponse(HttpStatusCode.OK, json);
            }

            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var name = body.RootElement.GetProperty("name").GetString()!;
                var createdId = nextId++;
                serverTags.Add((createdId, name, 0));
                return JsonResponse(HttpStatusCode.Created, JsonSerializer.Serialize(new { id = createdId, name, usage_count = 0 }));
            }

            return JsonResponse(HttpStatusCode.MethodNotAllowed, "{}");
        });

        var tagService = new ServerTagService(factory, new KlipperApiAuth("secret"), NullLogger<ServerTagService>.Instance);
        var service = new UploaderProfileService(store, tagService);

        var created = await service.CreateProfileAsync(new CreateUploaderProfileRequest("  Peti  ", SetActive: true));
        Assert.Equal("Peti", created.ActiveProfile);
        Assert.Null(created.Warning);

        var peti = Assert.Single(created.Profiles, p => p.Name == "Peti");
        Assert.True(peti.IsOnServer);
        Assert.True(peti.IsActive);
        Assert.Equal(150, peti.ServerTagId);

        // Selecting an existing server profile avoids duplicate creation and matches case-insensitively.
        var selected = await service.SelectActiveProfileAsync(new SelectUploaderProfileRequest("balázs"));
        Assert.Equal("balázs", selected.ActiveProfile);
        Assert.Equal(36, Assert.Single(selected.Profiles, p => p.IsActive).ServerTagId);
        Assert.Equal(2, serverTags.Count(t => t.Name.Equals("Balázs", StringComparison.OrdinalIgnoreCase) || t.Name.Equals("Peti", StringComparison.OrdinalIgnoreCase)));

        var afterDelete = await service.DeleteProfileAsync("Peti");
        Assert.DoesNotContain(afterDelete.Profiles, p => p.IsCustom && p.Name == "Peti");
    }

    [Fact]
    public async Task CreateProfile_WhenServerRejectsPost_SavesLocallyWithWarning()
    {
        var store = new JsonAppSettingsStore(new AppDataPaths(Path.Combine(root, "appdata-403")));
        await store.SaveAsync(new AppSettings(root, root, "https://example.test"));

        var factory = new StubHttpFactory((request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, "[]"));
            }

            return Task.FromResult(JsonResponse(HttpStatusCode.Forbidden, "{\"error\":\"admin required\"}"));
        });

        var tagService = new ServerTagService(factory, new KlipperApiAuth("secret"), NullLogger<ServerTagService>.Instance);
        var service = new UploaderProfileService(store, tagService);

        var state = await service.CreateProfileAsync(new CreateUploaderProfileRequest("Anna", SetActive: true));
        Assert.Equal("Anna", state.ActiveProfile);
        Assert.False(string.IsNullOrWhiteSpace(state.Warning));

        var loaded = await store.LoadAsync();
        Assert.Equal("Anna", loaded.ActiveUploaderProfile);
        Assert.Contains("Anna", loaded.UploaderProfiles);
    }

    [Fact]
    public async Task UpdateSettingsAsync_PreservesActiveUploaderProfileWhenOmitted()
    {
        var store = new JsonAppSettingsStore(new AppDataPaths(Path.Combine(root, "appdata-preserve")));
        await store.SaveAsync(new AppSettings(
            SourceRootPath: root,
            ExportRootPath: root,
            ServerUrl: "https://example.test",
            ActiveUploaderProfile: "Anna",
            UploaderProfiles: ["Anna", "Peti"]));

        var browser = new FileSystemClipBrowserService();
        var annotations = new JsonClipAnnotationStore(new AppDataPaths(Path.Combine(root, "appdata-preserve")));
        var catalog = new ClipCatalog(store, browser, annotations);
        using var monitor = new SourceRootChangeMonitor(store);
        var queryService = new WorkspaceQueryService(store, browser, catalog, monitor);

        var updatedState = await queryService.UpdateSettingsAsync(new UpdateSettingsRequest(
            SourceRootPath: root,
            ExportRootPath: root,
            ServerUrl: "https://example.test"));

        Assert.Equal("Anna", updatedState.Settings.ActiveUploaderProfile);
        Assert.Equal(new[] { "Anna", "Peti" }, updatedState.Settings.UploaderProfiles);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed class StubHttpFactory(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new StubHandler(send)) { Timeout = TimeSpan.FromSeconds(10) };
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
