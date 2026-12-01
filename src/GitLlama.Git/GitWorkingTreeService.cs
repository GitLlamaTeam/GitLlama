using LibGit2Sharp;
using GitLlama.Core;

namespace GitLlama.Git;

/// <summary>Local working-tree actions. No external Git process is invoked.</summary>
public sealed class GitWorkingTreeService
{
    public Task<GitWorkingTreeStatus> ReadChangesAsync(
        string repositoryPath, IReadOnlyList<string> paths, CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        if (paths.Count == 0) throw new ArgumentException("Choose at least one file.", nameof(paths));
        using var repo = new Repository(repositoryPath);
        using var readOnly = GitLfsFilter.ReadOnly(repo);
        var changes = repo.RetrieveStatus(new StatusOptions
        {
            PathSpec = paths.ToArray(),
            DisablePathSpecMatch = true,
            IncludeIgnored = false,
            RecurseUntrackedDirs = true,
        }).Where(entry => entry.State != FileStatus.Unaltered && (entry.State & FileStatus.Ignored) == 0)
            .Select(entry => new ChangedFile(entry.FilePath, entry.State.ToString())).ToArray();
        ct.ThrowIfCancellationRequested();
        return new GitWorkingTreeStatus(repo.Info.CurrentOperation.ToString(), changes);
    }, ct);

    public Task StageAsync(string repositoryPath, string filePath, CancellationToken ct = default) =>
        Task.Run(
            () =>
            {
                ct.ThrowIfCancellationRequested();
                ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
                using var repo = new Repository(repositoryPath);
                if (repo.Info.IsBare)
                {
                    throw new InvalidOperationException("A bare repository has no working tree.");
                }

                ct.ThrowIfCancellationRequested();
                TreeEntryChanges[] changes;
                // The preflight diff can clean LFS content too. Only index additions
                // below should store objects, so the comparison hashes without writing.
                using (GitLfsFilter.ReadOnly(repo))
                using (var diff = repo.Diff.Compare<TreeChanges>([filePath], true, null,
                    new CompareOptions { Similarity = SimilarityOptions.None }))
                    changes = diff.ToArray();

                if (changes.Any(change => change.Status is not (ChangeKind.Added or ChangeKind.Modified
                    or ChangeKind.Conflicted or ChangeKind.Unmodified or ChangeKind.Deleted)))
                    throw new InvalidOperationException("The file has an unsupported change type for staging.");

                foreach (var change in changes)
                {
                    ct.ThrowIfCancellationRequested();
                    if (change.Status == ChangeKind.Deleted || (change.Status == ChangeKind.Conflicted && !change.Exists))
                        repo.Index.Remove(change.Path);
                    else if (change.Status is ChangeKind.Added or ChangeKind.Modified or ChangeKind.Conflicted)
                        repo.Index.Add(change.Path);
                }
                repo.Index.Write();
            },
            ct
        );

    public Task UnstageAsync(string repositoryPath, string filePath, CancellationToken ct = default) =>
        Task.Run(
            () =>
            {
                ct.ThrowIfCancellationRequested();
                using var repo = new Repository(repositoryPath);
                if (repo.Info.IsBare)
                {
                    throw new InvalidOperationException("A bare repository has no working tree.");
                }

                ct.ThrowIfCancellationRequested();
                Commands.Unstage(repo, filePath);
            },
            ct
        );

    public Task<string> CommitAsync(
        string repositoryPath,
        string message,
        string authorName,
        string authorEmail,
        CancellationToken ct = default,
        bool amend = false
    ) =>
        Task.Run(
            () =>
            {
                ct.ThrowIfCancellationRequested();
                if (!amend && string.IsNullOrWhiteSpace(message))
                {
                    throw new ArgumentException("A commit message is required.", nameof(message));
                }

                if (string.IsNullOrWhiteSpace(authorName) || string.IsNullOrWhiteSpace(authorEmail))
                {
                    throw new ArgumentException("A commit author name and email are required.");
                }

                using var repo = new Repository(repositoryPath);
                var commitMessage = message;
                if (repo.Info.IsBare)
                {
                    throw new InvalidOperationException("Cannot commit from a bare repository.");
                }
                // Index.Count includes already tracked files, even when nothing is staged.
                // Only index-side changes are eligible for a commit.
                const FileStatus staged =
                    FileStatus.NewInIndex
                    | FileStatus.ModifiedInIndex
                    | FileStatus.DeletedFromIndex
                    | FileStatus.RenamedInIndex
                    | FileStatus.TypeChangeInIndex;
                if (!repo.RetrieveStatus().Any(entry => (entry.State & staged) != 0))
                {
                    throw new InvalidOperationException("Stage at least one change before committing.");
                }

                if (amend)
                {
                    if (repo.Info.IsHeadDetached || repo.Head.Tip is not { } tip)
                    {
                        throw new InvalidOperationException("Amend requires a checked-out branch with a commit.");
                    }
                    if (string.IsNullOrWhiteSpace(commitMessage)) commitMessage = tip.Message;

                    if (
                        repo
                            .Branches.Where(branch => branch.IsRemote && branch.Tip is not null)
                            .Any(branch =>
                                repo.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = branch.Tip })
                                    .Any(commit => commit.Id == tip.Id)
                            )
                    )
                    {
                        throw new InvalidOperationException(
                            "Amending a commit reachable from a fetched remote branch is blocked."
                        );
                    }
                }

                ct.ThrowIfCancellationRequested();
                var signature = new Signature(authorName.Trim(), authorEmail.Trim(), DateTimeOffset.Now);
                return repo.Commit(
                    commitMessage.Trim(),
                    signature,
                    signature,
                    new CommitOptions { AmendPreviousCommit = amend }
                ).Sha;
            },
            ct
        );
}

public sealed record GitWorkingTreeStatus(string Operation, IReadOnlyList<ChangedFile> Changes);
