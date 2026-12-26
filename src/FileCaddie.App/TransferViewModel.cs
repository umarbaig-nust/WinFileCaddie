using System.IO;
using FileCaddie.App.Resources;
using FileCaddie.Core;
using FileCaddie.Core.Transfer;

namespace FileCaddie.App;

public sealed record ChoiceOption(ConflictChoice Value)
{
    public override string ToString() => Display.Choice(Value);
}

public sealed class ConflictViewModel(PlannedFile file) : ObservableObject
{
    private static readonly ChoiceOption Rename = new(ConflictChoice.Rename);
    private static readonly ChoiceOption Skip = new(ConflictChoice.Skip);
    private static readonly ChoiceOption Replace = new(ConflictChoice.Replace);

    // Keeping both is the only choice that neither leaves a file behind nor overwrites one.
    private ChoiceOption _choice = Rename;

    public static IReadOnlyList<ChoiceOption> AllOptions { get; } = [Rename, Skip, Replace];

    public PlannedFile File { get; } = file;
    public string Name => Path.GetFileName(File.Source);
    public string Folder => Path.GetDirectoryName(File.Source) ?? "";
    public string Conflict => Display.Conflict(File.Conflict);
    public string AccessibleName => $"{Name}, {Folder}, {Conflict}";
    public IReadOnlyList<ChoiceOption> Options { get; } = file.CanReplace ? AllOptions : [Rename, Skip];

    public ChoiceOption Choice
    {
        get => _choice;
        set => Set(ref _choice, value);
    }
}

public sealed record ResultViewModel(string Path, string Status, string Reason, string? Detail)
{
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string AccessibleName => $"{Name}, {Folder}, {Status}, {Reason}";

    public static ResultViewModel From(string path, FileStatus status, Reason reason, string? detail) => new(
        path, Display.Status(status),
        reason == Core.Transfer.Reason.Other && detail is not null ? detail : Display.Reason(reason), detail);
}

public enum TransferStage { Preparing, Preview, Running, Done }

/// <summary>Takes one job from looking at the files, through conflicts and progress, to the results.</summary>
public sealed class TransferViewModel(IJob job) : ObservableObject
{
    private readonly CancellationTokenSource _cancel = new();
    private TransferStage _stage;
    private ChoiceOption? _choiceForAll;

    public string Title => job.Title;
    public string StartText => job.StartText;

    public TransferStage Stage
    {
        get => _stage;
        private set
        {
            _stage = value;
            Raise("");
        }
    }

    public bool IsPreview => Stage == TransferStage.Preview;
    public bool IsRunning => Stage == TransferStage.Running;
    public bool IsBusy => Stage is TransferStage.Preparing or TransferStage.Running;
    public bool IsDone => Stage == TransferStage.Done;
    public bool IsStopping => IsBusy && _cancel.IsCancellationRequested;

    /// <summary>Ends when the job has fully stopped.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    public string Heading { get; private set; } = Strings.Preparing;
    public string Summary { get; private set; } = "";
    public string Warning { get; private set; } = "";
    public bool CanStart { get; private set; }
    public IReadOnlyList<ConflictViewModel> Conflicts { get; private set; } = [];
    public bool HasConflicts => Conflicts.Count > 0;
    public IReadOnlyList<ResultViewModel> Problems { get; private set; } = [];
    public bool HasProblems => Problems.Count > 0;

    public bool IsIndeterminate { get; private set; } = true;
    public double ProgressValue { get; private set; }
    public string CurrentFile { get; private set; } = "";

    public ChoiceOption? ChoiceForAll
    {
        get => _choiceForAll;
        set
        {
            if (Set(ref _choiceForAll, value) && value is not null)
            {
                foreach (var conflict in Conflicts.Where(c => c.Options.Contains(value)))
                {
                    conflict.Choice = value;
                }
            }
        }
    }

    /// <returns>False when the user cancelled before anything happened.</returns>
    public async Task<bool> PrepareAsync()
    {
        TransferPlan? plan;
        try
        {
            plan = await Task.Run(() => job.Prepare(_cancel.Token));
            _cancel.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (plan is null || (!plan.Conflicts.Any() && plan.Problems.Count == 0 && !plan.MayRunOutOfSpace))
        {
            // Nothing to decide: the user has already picked the destination.
            await StartAsync();
            return true;
        }

        Conflicts = [.. plan.Conflicts.Select(c => new ConflictViewModel(c))];
        Problems = [.. plan.Problems.Select(p => ResultViewModel.From(p.Source, p.Status, p.Reason, p.Detail))];
        Heading = job.Heading;
        Summary = string.Format(Strings.PreviewSummary, plan.Files.Count, Display.Size(plan.TotalBytes));
        Warning = plan.MayRunOutOfSpace
            ? string.Format(Strings.LowSpace, Display.Size(plan.BytesToWrite), Display.Size(plan.FreeBytes!.Value))
            : "";
        CanStart = plan.Files.Count + plan.Folders.Count > 0;
        Stage = TransferStage.Preview;
        return true;
    }

    public async Task StartAsync()
    {
        Heading = job.RunningText;
        Summary = "";
        Stage = TransferStage.Running;

        var choices = Conflicts.ToDictionary(c => c.File.Index, c => c.Choice.Value);
        var progress = new Progress<TransferProgress>(ShowProgress);
        var work = Task.Run(() => job.Run(file => choices[file.Index], progress, _cancel.Token));
        Completion = work.ContinueWith(_ => { }, TaskScheduler.Default);
        try
        {
            ShowOutcome(await work);
        }
        catch (Exception ex)
        {
            // Single files never end up here; this is the database or a bug.
            Heading = string.Format(Strings.UnexpectedError, ex.Message);
            Summary = "";
            Problems = [];
        }

        Stage = TransferStage.Done;
    }

    public void Cancel()
    {
        _cancel.Cancel();
        if (IsBusy)
        {
            Heading = Strings.Stopping;
            Raise("");
        }
    }

    private void ShowProgress(TransferProgress progress)
    {
        if (!IsRunning)
        {
            return; // Reports are delivered later and may arrive after the end.
        }

        IsIndeterminate = false;
        ProgressValue = progress.TotalBytes > 0 ? (double)progress.BytesDone / progress.TotalBytes
            : progress.FileCount > 0 ? (double)progress.FilesDone / progress.FileCount
            : 1;
        Summary = string.Format(
            Strings.ProgressFiles, progress.FilesDone, progress.FileCount,
            Display.Size(progress.BytesDone), Display.Size(progress.TotalBytes));
        CurrentFile = progress.CurrentFile ?? "";
        Raise(nameof(IsIndeterminate));
        Raise(nameof(ProgressValue));
        Raise(nameof(Summary));
        Raise(nameof(CurrentFile));
    }

    private void ShowOutcome(ActionOutcome outcome)
    {
        var report = outcome.Report;
        Problems =
        [
            .. report.Results
                .Where(r => r.Status is FileStatus.Failed or FileStatus.OriginalKept or FileStatus.Skipped or FileStatus.Cancelled)
                .OrderBy(r => r.Status is FileStatus.Failed or FileStatus.OriginalKept ? 0 : 1)
                .Select(r => ResultViewModel.From(r.Source, r.Status, r.Reason, r.Detail)),
        ];
        var failed = report.Count(FileStatus.Failed) + report.Count(FileStatus.OriginalKept);
        Heading = report.WasCancelled ? Strings.CancelledHeading
            : failed > 0 ? Strings.DoneWithProblemsHeading
            : Strings.DoneHeading;
        (string Format, int Count)[] counts =
        [
            (Strings.ResultCopied, report.Count(FileStatus.Copied)),
            (Strings.ResultMoved, report.Count(FileStatus.Moved)),
            (Strings.ResultZipped, report.Count(FileStatus.Zipped)),
            (Strings.ResultSkipped, report.Count(FileStatus.Skipped)),
            (Strings.ResultFailed, failed),
            (Strings.ResultCancelled, report.Count(FileStatus.Cancelled)),
        ];
        Summary = string.Join("   ", counts.Where(c => c.Count > 0).Select(c => string.Format(c.Format, c.Count)));
        Warning = outcome.LogIncomplete ? Strings.ResultLogIncomplete : "";
    }
}
