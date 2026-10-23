using Klipper.Core.Models;
using Klipper.Infrastructure.Settings;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Tests;

public sealed class JsonClipAnnotationStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "klipper-annotation-tests", Guid.NewGuid().ToString("N"));
    public JsonClipAnnotationStoreTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public async Task ConcurrentSavesAcrossStoreInstancesPreserveEveryTitleAndTag()
    {
        var paths = new AppDataPaths(directory);
        var first = new JsonClipAnnotationStore(paths);
        var second = new JsonClipAnnotationStore(paths);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(index =>
            (index % 2 == 0 ? first : second).SaveAsync(directory,
                new ClipAnnotation($"{index}.mp4", $"Clip {index}", DateTimeOffset.UtcNow, index, 99))));
        var saved = await first.LoadAsync(directory);
        Assert.Equal(40, saved.Count);
        for (var index = 0; index < 40; index++)
        {
            Assert.Equal($"Clip {index}", saved[$"{index}.mp4"].CustomName);
            Assert.Equal(index, saved[$"{index}.mp4"].UploaderTagId);
            Assert.Equal(99, saved[$"{index}.mp4"].SubjectTagId);
        }
    }

    [Fact]
    public async Task ConcurrentDeletesAndSavesDoNotResurrectDeletedEntries()
    {
        var store = new JsonClipAnnotationStore(new AppDataPaths(directory));
        for (var index = 0; index < 15; index++)
            await store.SaveAsync(directory, new ClipAnnotation($"old-{index}.mp4", "Old", DateTimeOffset.UtcNow));
        await Task.WhenAll(Enumerable.Range(0, 15).SelectMany(index => new[]
        {
            store.DeleteAsync(directory, $"old-{index}.mp4"),
            store.SaveAsync(directory, new ClipAnnotation($"new-{index}.mp4", "New", DateTimeOffset.UtcNow)),
        }));
        var saved = await store.LoadAsync(directory);
        Assert.Equal(15, saved.Count);
        Assert.All(saved.Keys, key => Assert.StartsWith("new-", key));
    }
}
