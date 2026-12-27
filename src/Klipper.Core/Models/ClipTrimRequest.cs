namespace Klipper.Core.Models;

public sealed record ClipTrimRequest(
    ClipFile Clip,
    double KeepStartSeconds,
    double KeepEndSeconds,
    double? RemoveMiddleStartSeconds = null,
    double? RemoveMiddleEndSeconds = null,
    // Ha meg van adva, a vágás nem írja felül az eredeti fájlt, hanem ide teszi át,
    // hogy a vágás később visszavonható legyen. A célfájl még nem létezhet.
    string? KeepOriginalAtPath = null);
