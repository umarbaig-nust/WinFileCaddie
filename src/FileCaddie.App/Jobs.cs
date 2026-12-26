using FileCaddie.App.Resources;
using FileCaddie.Core;
using FileCaddie.Core.Transfer;

namespace FileCaddie.App;

/// <summary>Something the transfer window can run.</summary>
public interface IJob
{
    string Title { get; }
    string Heading { get; }
    string RunningText { get; }
    string StartText { get; }

    /// <summary>Looks at what will happen, without changing anything. Null when there is nothing to preview.</summary>
    TransferPlan? Prepare(CancellationToken ct);

    ActionOutcome Run(Func<PlannedFile, ConflictChoice> choose, IProgress<TransferProgress> progress, CancellationToken ct);
}

internal sealed class TransferJob(BasketRunner runner, long basketId, string destination, TransferMode mode) : IJob
{
    private TransferPlan? _plan;

    public string Title => mode == TransferMode.Copy ? Strings.CopyTitle : Strings.MoveTitle;
    public string Heading => string.Format(mode == TransferMode.Copy ? Strings.CopyHeading : Strings.MoveHeading, destination);
    public string RunningText => mode == TransferMode.Copy ? Strings.Copying : Strings.Moving;
    public string StartText => mode == TransferMode.Copy ? Strings.StartCopy : Strings.StartMove;

    public TransferPlan Prepare(CancellationToken ct) => _plan = runner.Plan(basketId, destination, mode, ct);

    public ActionOutcome Run(Func<PlannedFile, ConflictChoice> choose, IProgress<TransferProgress> progress, CancellationToken ct) =>
        runner.Run(basketId, _plan!, choose, progress, ct);
}

internal sealed class ZipJob(BasketRunner runner, long basketId, string archivePath, bool replace) : IJob
{
    private ZipPlan? _plan;

    public string Title => Strings.ZipTitle;
    public string Heading => Strings.ZipTitle;
    public string RunningText => Strings.Zipping;
    public string StartText => "";

    public TransferPlan? Prepare(CancellationToken ct)
    {
        _plan = runner.PlanZip(basketId, ct);
        return null; // Names are made unique inside the archive, so there is nothing to choose.
    }

    public ActionOutcome Run(Func<PlannedFile, ConflictChoice> choose, IProgress<TransferProgress> progress, CancellationToken ct) =>
        runner.Zip(basketId, _plan!, archivePath, replace, progress, ct);
}

internal sealed class UndoJob(BasketRunner runner) : IJob
{
    public string Title => Strings.UndoTitle;
    public string Heading => Strings.UndoTitle;
    public string RunningText => Strings.Undoing;
    public string StartText => "";

    public TransferPlan? Prepare(CancellationToken ct) => null;

    public ActionOutcome Run(Func<PlannedFile, ConflictChoice> choose, IProgress<TransferProgress> progress, CancellationToken ct) =>
        runner.UndoLastMove(progress, ct);
}
