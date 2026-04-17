namespace Klipper.Core.Utilities;

public static class ClipNameSanitizer
{
    private static readonly char[] InvalidCharacters =
        ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    public static string Sanitize(string requestedName, string fallbackFileName)
    {
        var baseName = requestedName.Trim();
        foreach (var invalidCharacter in InvalidCharacters)
        {
            baseName = baseName.Replace(invalidCharacter.ToString(), string.Empty, StringComparison.Ordinal);
        }

        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = Path.GetFileNameWithoutExtension(fallbackFileName);
        }

        return $"{baseName.Trim()}.mp4";
    }
}
