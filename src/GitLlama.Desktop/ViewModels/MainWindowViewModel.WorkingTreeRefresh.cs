using GitLlama.Core;

namespace GitLlama.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private void UpdateWorkingTree(RepositoryOverview overview)
    {
        var stagedSelection = SelectedStagedFiles.Select(file => file.Path).ToArray();
        var unstagedSelection = SelectedUnstagedFiles.Select(file => file.Path).ToArray();
        using var selectionUpdate = BeginContextSnapshot();
        _changePaths.Clear();
        foreach (var change in overview.Changes)
            _changePaths[$"{change.State}  {change.Path}"] = change.Path;

        var rows = overview.Changes.Select(WorkingFileRow.From).Select(WithLfs).ToArray();
        CollectionUpdates.Sync(WorkingFiles, rows, file => file.Path);
        CollectionUpdates.Sync(ChangeLines, rows.Select(file => file.Line), line => line);
        // Source replacements can clear or shift a bound ListBox selection. Restore
        // the paths selected before the update using the current row instances.
        ReconcileFileSelection(SelectedStagedFiles, StagedFiles, file => file.Path, stagedSelection);
        ReconcileFileSelection(SelectedUnstagedFiles, UnstagedFiles, file => file.Path, unstagedSelection);
        RepositoryOperation = overview.Operation;
        StagedFileCount = WorkingFiles.Count(file => file.IsStaged);
        StagingSummary = StagedFileCount switch
        {
            0 => "No staged changes",
            1 => "1 staged file",
            _ => $"{StagedFileCount} staged files",
        };
    }

    private async Task RefreshWorkingTreeAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        if (SelectedRepository is not { } repository) return;
        var version = Interlocked.Read(ref _repositorySelectionVersion);
        var refresh = Interlocked.Increment(ref _refreshRevision);
        var status = await _gitActions.ReadChangesAsync(repository.Path, paths);
        if (version != Interlocked.Read(ref _repositorySelectionVersion)
            || refresh != Interlocked.Read(ref _refreshRevision)) return;

        // Attribute edits can change which files use LFS, so refresh that metadata as well.
        if (paths.Any(path => Path.GetFileName(path) == ".gitattributes")
            || WorkingFiles.Any(file => file.State.Contains("Renamed", StringComparison.Ordinal)))
        {
            await RefreshAsync();
            return;
        }

        using (BeginContextSnapshot())
        {
            var selectedPath = SelectedWorkingFile?.Path;
            var changedPaths = paths.ToHashSet(StringComparer.Ordinal);
            var changes = WorkingFiles.Where(file => !changedPaths.Contains(file.Path))
                .Select(file => new ChangedFile(file.Path, file.State)).Concat(status.Changes)
                .OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
            var overview = new RepositoryOverview([], changes, [], status.Operation);
            UpdateWorkingTree(overview);
            SelectedWorkingFile = WorkingFiles.FirstOrDefault(file => file.Path == selectedPath);
        }

        if (SelectedWorkingFile is { } selected)
            await LoadSelectedDiffAsync(selected.Line);
        if (IsWorkingFileReview && FileReviewMode == "File")
            await LoadWorkingContentAsync();
    }
}
