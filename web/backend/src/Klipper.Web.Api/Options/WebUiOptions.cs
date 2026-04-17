namespace Klipper.Web.Api.Options;

public sealed class WebUiOptions
{
    public const string SectionName = "WebUi";

    public bool OpenBrowserOnStartup { get; init; } = true;
}
