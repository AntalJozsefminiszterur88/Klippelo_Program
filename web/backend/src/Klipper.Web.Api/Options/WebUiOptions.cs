namespace Klipper.Web.Api.Options;

public sealed class WebUiOptions
{
    public const string SectionName = "WebUi";

    public bool OpenBrowserOnStartup { get; init; } = true;

    /// <summary>Leálljon-e a backend, amikor az utolsó böngészőfül is bezárult.</summary>
    public bool ShutdownWhenIdle { get; init; } = true;

    /// <summary>
    /// Ennyi másodpercig várunk az utolsó fül bezárása után. Egy sima F5 is
    /// elejti a kapcsolatot pár tized másodpercre, ezért nem nulla.
    /// </summary>
    public int IdleShutdownSeconds { get; init; } = 30;

    /// <summary>
    /// Induláskor ennyi ideig várjuk, hogy a böngésző felcsatlakozzon. Ha ez
    /// letelik és egyetlen fül sem jelentkezett, a backend nem marad futva.
    /// </summary>
    public int StartupGraceSeconds { get; init; } = 90;
}
