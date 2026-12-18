using Klipper.Core.Models;

namespace Klipper.App.ViewModels;

public sealed class ExportSummaryWindowViewModel : ViewModelBase
{
    public ExportSummaryWindowViewModel(ClipExportResult result)
    {
        Result = result;
    }

    public ClipExportResult Result { get; }

    public string Title => Result.FailedCount == 0
        ? "Renderelés sikeres"
        : "Renderelés befejeződött hibákkal";

    public string SummaryText => Result.FailedCount == 0
        ? "A renderelés lefutott, az export általános állapota rendben van."
        : "A renderelés lefutott, de voltak olyan klipek, amelyeknél hiba történt.";

    public string RequestedLabel => Result.RequestedCount.ToString();

    public string ExportedLabel => Result.ExportedCount.ToString();

    public string AlreadyUploadedLabel => Result.AlreadyUploadedCount.ToString();

    public string FailedLabel => Result.FailedCount.ToString();

    public string ExportRootLabel => Result.FinalExportRootPath;

    public string MessageLog => Result.Messages.Count == 0
        ? "Nem érkezett részletes naplóüzenet."
        : string.Join(Environment.NewLine, Result.Messages);
}
