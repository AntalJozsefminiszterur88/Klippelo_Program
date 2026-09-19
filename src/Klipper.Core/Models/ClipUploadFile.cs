namespace Klipper.Core.Models;

public sealed record ClipUploadFile(string FilePath, string Hash, string DisplayName,
    int? UploaderTagId = null, int? SubjectTagId = null);
