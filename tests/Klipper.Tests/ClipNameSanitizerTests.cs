using Klipper.Core.Utilities;

namespace Klipper.Tests;

public sealed class ClipNameSanitizerTests
{
    [Fact]
    public void Sanitize_RemovesInvalidCharacters_AndAddsExtension()
    {
        var sanitized = ClipNameSanitizer.Sanitize(" clutch:/ace? ", "fallback.mp4");

        Assert.Equal("clutchace.mp4", sanitized);
    }

    [Fact]
    public void Sanitize_UsesFallbackName_WhenRequestedNameIsEmpty()
    {
        var sanitized = ClipNameSanitizer.Sanitize("   ", "original_name.mp4");

        Assert.Equal("original_name.mp4", sanitized);
    }
}
