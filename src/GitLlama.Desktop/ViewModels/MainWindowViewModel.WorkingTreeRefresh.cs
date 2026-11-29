using GitLlama.Core;

namespace GitLlama.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private void UpdateWorkingTree(RepositoryOverview overview)
    {
        _changePaths.Clear();
        foreach (var change in overview.Changes)
            _changePaths[$"{change.State}  {change.Path}"] = change.Path;

        var rows = overview.Changes.Select(WorkingFileRow.From).Select(WithLfs).ToArray();
        CollectionUpdates.Sync(WorkingFiles, rows, file => file.Path);
        CollectionUpdates.Sync(ChangeLines, rows.Select(file => file.Line), line => line);
        RepositoryOperation = overview.Operation;
        StagedFileCount = WorkingFiles.Count(file => file.IsStaged);
        StagingSummary = StagedFileCount switch
        {
            0 => "No staged changes",
            1 => "1 staged file",
            _ => $"{StagedFileCount} staged files",
        };
    }

    private async Task RefreshWorkingTreeAsync()
    {
        if (SelectedRepository is not { } repository) return;
        var version = Interlocked.Read(ref _repositorySelectionVersion);
        var refresh = Interlocked.Increment(ref _refreshRevision);
        var overview = await _sessions.GetSession(repository.Path).RefreshAsync();
        if (version != Interlocked.Read(ref _repositorySelectionVersion)
            || refresh != Interlocked.Read(ref _refreshRevision)) return;

        // Attribute edits can change which files use LFS, so refresh that metadata as well.
        if (overview.Changes.Any(file => Path.GetFileName(file.Path) == ".gitattributes"))
        {
            await RefreshAsync();
            return;
        }

        using (BeginContextSnapshot())
        {
            var selectedPath = SelectedWorkingFile?.Path;
            UpdateWorkingTree(overview);
            SelectedWorkingFile = WorkingFiles.FirstOrDefault(file => file.Path == selectedPath);
        }

        if (SelectedWorkingFile is { } selected)
            await LoadSelectedDiffAsync(selected.Line);
        if (IsWorkingFileReview && FileReviewMode == "File")
            await LoadWorkingContentAsync();
    }
}
