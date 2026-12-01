using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GitLlama.Git;
using Avalonia.Threading;

namespace GitLlama.Desktop.ViewModels;

public sealed record MultiFilePreview(string Path, string Content, bool IsDiff)
{
    public bool IsFile => !IsDiff;
    public double PreviewHeight => Math.Clamp((IsDiff
        ? GitPartialStageService.Lines(Content).Count(line => line.Kind != "Metadata")
        : Content.Count(character => character == '\n') + 1) * 20 + 20, 72, 420);
}

public partial class MainWindowViewModel
{
    public ObservableCollection<WorkingFileRow> SelectedStagedFiles { get; } = [];
    public ObservableCollection<WorkingFileRow> SelectedUnstagedFiles { get; } = [];
    public ObservableCollection<HistoryFileRow> SelectedCommitFiles { get; } = [];
    public ObservableCollection<MultiFilePreview> MultiFilePreviews { get; } = [];
    private long _multiFilePreviewRevision;
    private string _multiFilePreviewContext = "";
    private bool _clearingInspectorSelection;
    private bool _inspectorSelectionReconcileQueued;
    private bool _reconcilingInspectorSelection;
    [ObservableProperty] private bool isMultiFileReview;
    [ObservableProperty] private string multiFileFeedback = "";
    public bool HasWorkingFileSelection => SelectedStagedFiles.Count + SelectedUnstagedFiles.Count > 0;
    private bool HasMultipleWorkingFileSelection => SelectedStagedFiles.Count + SelectedUnstagedFiles.Count > 1;
    public string InspectorStageLabel => SelectedUnstagedFiles.Count > 1 ? $"Stage selected ({SelectedUnstagedFiles.Count})" : "✓ Stage all";
    public string InspectorUnstageLabel => SelectedStagedFiles.Count > 1 ? $"Unstage selected ({SelectedStagedFiles.Count})" : "Unstage all";
    public string InspectorDiscardLabel => HasMultipleWorkingFileSelection ? $"Discard selected changes ({InspectorDiscardPaths().Length})…" : "Discard all changes…";
    internal string[] InspectorDiscardPaths() => HasMultipleWorkingFileSelection
        ? SelectedStagedFiles.Concat(SelectedUnstagedFiles).Select(file => file.Path).Distinct(StringComparer.Ordinal).ToArray() : [];
    public bool CanInspectorStage => SelectedUnstagedFiles.Count > 1 || (!HasMultipleWorkingFileSelection && HasUnstagedFiles);
    public bool CanInspectorUnstage => SelectedStagedFiles.Count > 1 || (!HasMultipleWorkingFileSelection && HasStagedFiles);
    public string ReviewTitle => IsMultiFileReview ? $"{MultiSelectionCount} selected files" : ReviewPath;
    public bool IsSingleFileReview => !IsMultiFileReview;
    private int MultiSelectionCount => ReviewSource switch
    {
        "Working" => ReviewStagedPatch ? SelectedStagedFiles.Count : SelectedUnstagedFiles.Count,
        "Commit" => SelectedCommitFiles.Count,
        _ => 0,
    };

    private void InitializeMultiFileSelection()
    {
        SelectedStagedFiles.CollectionChanged += (_, _) => InspectorSelectionChanged();
        SelectedUnstagedFiles.CollectionChanged += (_, _) => InspectorSelectionChanged();
        SelectedCommitFiles.CollectionChanged += (_, _) => InspectorSelectionChanged();
        StagedFiles.CollectionChanged += (_, _) => NotifyInspectorSelectionActions();
        UnstagedFiles.CollectionChanged += (_, _) => NotifyInspectorSelectionActions();
    }

    private void InspectorSelectionChanged()
    {
        NotifyInspectorSelectionActions();
        if (_inspectorSelectionReconcileQueued || _reconcilingInspectorSelection) return;
        _inspectorSelectionReconcileQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _inspectorSelectionReconcileQueued = false;
            if (!_disposed && !IsUpdatingContextSnapshot) ReconcileInspectorSelection(refreshPreviews: false);
        });
    }

    private void NotifyInspectorSelectionActions()
    {
        foreach (var name in new[] { nameof(HasWorkingFileSelection), nameof(InspectorStageLabel),
            nameof(InspectorUnstageLabel), nameof(InspectorDiscardLabel), nameof(CanInspectorStage), nameof(CanInspectorUnstage), nameof(ReviewTitle) })
            OnPropertyChanged(name);
    }

    private void SynchronizeInspectorSelection<T>(ObservableCollection<T> selection, T? file) where T : class
    {
        if (file is null || IsUpdatingContextSnapshot || _clearingInspectorSelection || selection.Contains(file)) return;
        // External navigation still highlights one file; clicks inside an existing range keep the range intact.
        ClearInspectorFileSelection();
        _clearingInspectorSelection = true;
        try { selection.Add(file); }
        finally { _clearingInspectorSelection = false; }
    }

    partial void OnIsMultiFileReviewChanged(bool value)
    {
        OnPropertyChanged(nameof(ReviewTitle));
        OnPropertyChanged(nameof(IsSingleFileReview));
        NotifyCenterReview();
    }

    internal void ActivateWorkingFileSelection(bool staged, WorkingFileRow? active)
    {
        if (IsUpdatingContextSnapshot || _clearingInspectorSelection) return;
        var selection = staged ? SelectedStagedFiles : SelectedUnstagedFiles;
        if (selection.Count == 0 || (active is not null && !selection.Contains(active)))
        {
            if (ReviewStagedPatch == staged) UpdateMultiFileContext();
            return;
        }
        _clearingInspectorSelection = true;
        try
        {
            if (staged) SelectedUnstagedFiles.Clear(); else SelectedStagedFiles.Clear();
            ReviewStagedPatch = staged;
        }
        finally { _clearingInspectorSelection = false; }
        if (active is not null && selection.Contains(active)) SelectedWorkingFile = active;
        else if (selection.Count > 0) SelectedWorkingFile = selection.Last();
        if (SelectedWorkingFile is { } file && selection.Count > 0) OpenFileReview("Working", file.Path);
        UpdateMultiFileContext();
    }

    internal void ActivateCommitFileSelection(HistoryFileRow? active)
    {
        if (IsUpdatingContextSnapshot || _clearingInspectorSelection) return;
        if (active is not null && SelectedCommitFiles.Contains(active)) SelectedHistoryFileRow = active;
        else if (SelectedCommitFiles.Count > 0) SelectedHistoryFileRow = SelectedCommitFiles.Last();
        if (SelectedHistoryFileRow is { } file && SelectedCommitFiles.Count > 0) OpenFileReview("Commit", file.Path);
        UpdateMultiFileContext();
    }

    private void UpdateMultiFileContext()
    {
        var multiple = MultiSelectionCount > 1;
        IsMultiFileReview = multiple;
        OnPropertyChanged(nameof(ReviewTitle));
        if (multiple)
        {
            if (FileReviewMode is not ("File" or "Diff")) FileReviewMode = "Diff";
            IsFileReview = true;
            _ = LoadMultiFilePreviewsAsync();
        }
        else
        {
            Interlocked.Increment(ref _multiFilePreviewRevision);
            _multiFilePreviewContext = "";
            MultiFilePreviews.Clear();
        }
    }

    internal void ReconcileInspectorSelection(bool refreshPreviews = true)
    {
        if (_reconcilingInspectorSelection) return;
        _reconcilingInspectorSelection = true;
        try
        {
            var changed = ReconcileFileSelection(SelectedStagedFiles, StagedFiles, file => file.Path);
            changed |= ReconcileFileSelection(SelectedUnstagedFiles, UnstagedFiles, file => file.Path);
            changed |= ReconcileFileSelection(SelectedCommitFiles, HistoryFileRows, file => file.Path);
            if (changed || (IsMultiFileReview && (refreshPreviews || MultiSelectionCount < 2))) UpdateMultiFileContext();
        }
        finally { _reconcilingInspectorSelection = false; }
    }

    private static bool ReconcileFileSelection<T>(ObservableCollection<T> selection, IEnumerable<T> rows, Func<T, string> path,
        IReadOnlyList<string>? selectedPaths = null)
        where T : class
    {
        if (selection.Count == 0 && selectedPaths is null) return false;
        var current = rows.ToDictionary(path, StringComparer.Ordinal);
        var paths = selectedPaths ?? selection.Select(path).ToArray();
        var desired = paths.Select(key => current.GetValueOrDefault(key)).OfType<T>().DistinctBy(path).ToArray();
        if (selection.SequenceEqual(desired)) return false;
        CollectionUpdates.Sync(selection, desired, path);
        return true;
    }

    [RelayCommand]
    private void ClearInspectorFileSelection()
    {
        _clearingInspectorSelection = true;
        try
        {
            SelectedStagedFiles.Clear();
            SelectedUnstagedFiles.Clear();
            SelectedCommitFiles.Clear();
        }
        finally { _clearingInspectorSelection = false; }
        IsMultiFileReview = false;
        _multiFilePreviewContext = "";
        MultiFilePreviews.Clear();
        Interlocked.Increment(ref _multiFilePreviewRevision);
    }

    [RelayCommand]
    private Task StageInspectorFilesAsync() => ChangeInspectorFilesAsync(false);
    [RelayCommand]
    private Task UnstageInspectorFilesAsync() => ChangeInspectorFilesAsync(true);

    private Task ChangeInspectorFilesAsync(bool unstage)
    {
        if (IsFeatureBusy || !(unstage ? CanInspectorUnstage : CanInspectorStage)) return Task.CompletedTask;
        var selected = unstage ? SelectedStagedFiles : SelectedUnstagedFiles;
        var paths = (selected.Count > 1 ? selected : unstage ? StagedFiles : UnstagedFiles)
            .Select(file => file.Path).Distinct(StringComparer.Ordinal).ToArray();
        return RunFeatureMutationAsync(async repository =>
        {
            foreach (var path in paths)
                if (unstage) await _gitActions.UnstageAsync(repository, path);
                else await _gitActions.StageAsync(repository, path);
        }, $"{paths.Length} files {(unstage ? "unstaged" : "staged")}.", workingTreePaths: paths);
    }

    internal async Task DiscardInspectorFilesAsync(string[] paths)
    {
        if (!CanDiscardAllChanges || IsFeatureBusy) return;
        if (paths.Length == 0) { await DiscardAllChangesAsync(); return; }
        await RunFeatureMutationAsync(repository => new GitDiscardSelectedService().DiscardAsync(repository, paths, "DISCARD"),
            $"Discarded changes in {paths.Length} selected files.");
        CloseReviewIfUnchanged();
    }

    internal async Task LoadMultiFilePreviewsAsync()
    {
        var revision = Interlocked.Increment(ref _multiFilePreviewRevision);
        var version = Interlocked.Read(ref _repositorySelectionVersion);
        var repository = SelectedRepository?.Path;
        var working = ReviewSource == "Working";
        var staged = ReviewStagedPatch;
        var sha = _activeHistoryCommit?.Sha;
        var diff = FileReviewMode != "File";
        var paths = working
            ? (staged ? SelectedStagedFiles : SelectedUnstagedFiles).Select(file => file.Path).ToArray()
            : SelectedCommitFiles.Select(file => file.Path).ToArray();
        if (repository is null || paths.Length < 2) return;
        bool Current() => revision == Interlocked.Read(ref _multiFilePreviewRevision)
            && version == Interlocked.Read(ref _repositorySelectionVersion) && IsMultiFileReview;
        var context = string.Join('\n', new[] { repository, working ? "Working" : sha ?? "", staged.ToString(), diff.ToString() }.Concat(paths));
        if (_multiFilePreviewContext != context)
        {
            _multiFilePreviewContext = context;
            MultiFileFeedback = $"Loading {paths.Length} selected files…";
            MultiFilePreviews.Clear();
        }
        var previews = new List<MultiFilePreview>();
        foreach (var path in paths.Take(50))
        {
            if (!Current()) return;
            string content;
            try
            {
                if (working && diff)
                {
                    var patch = await _diffs.GetFileDiffAsync(repository, path);
                    content = staged ? patch.StagedPatch : patch.UnstagedPatch;
                }
                else if (working) content = await new GitFileBrowserService().ReadContentAsync(repository, path, staged);
                else if (sha is null) return;
                else if (diff) content = (await _historyPatch.GetAsync(repository, sha, path)).PatchText;
                else content = (await _historyContent.GetAsync(repository, sha, path)).Content;
            }
            catch (Exception e) { content = SafeMessage(e); }
            previews.Add(new(path, content, diff));
        }
        if (!Current()) return;
        CollectionUpdates.Sync(MultiFilePreviews, previews, preview => preview.Path);
        MultiFileFeedback = paths.Length > 50 ? $"{paths.Length} files selected · Showing the first 50 previews"
            : $"{paths.Length} files selected · Read-only {(working ? staged ? "staged " : "unstaged " : "")}{(diff ? "diffs" : "files")}";
    }
}
