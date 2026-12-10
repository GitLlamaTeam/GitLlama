using LibGit2Sharp;

namespace GitLlama.Git;

public sealed record GitCommitFilePatch(
    string CommitSha,
    string Path,
    string PatchText,
    int LinesAdded,
    int LinesDeleted
);

public sealed class GitCommitFilePatchService
{
    public Task<GitCommitFilePatch> GetAsync(
        string repositoryPath,
        string commitSha,
        string filePath,
        CancellationToken cancellationToken = default
    ) =>
        Task.Run(
            () =>
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);
                ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
                cancellationToken.ThrowIfCancellationRequested();
                using var repository = new Repository(repositoryPath);
                var commit =
                    repository.Lookup<Commit>(commitSha.Trim())
                    ?? throw new ArgumentException("Commit not found.", nameof(commitSha));
                cancellationToken.ThrowIfCancellationRequested();
                var parent = commit.Parents.FirstOrDefault();
                var path = filePath.Trim();
                if (GitDiffPreviewLimit.ExceedsFileLimit(parent?.Tree[path]?.Target as Blob)
                    || GitDiffPreviewLimit.ExceedsFileLimit(commit.Tree[path]?.Target as Blob))
                    return new GitCommitFilePatch(commit.Sha, path, GitDiffPreviewLimit.Message, 0, 0);
                using var patch = repository.Diff.Compare<Patch>(parent?.Tree, commit.Tree, [path],
                    new ExplicitPathsOptions { ShouldFailOnUnmatchedPath = false });
                cancellationToken.ThrowIfCancellationRequested();
                var entry =
                    patch.FirstOrDefault(change =>
                        string.Equals(change.Path, filePath.Trim(), StringComparison.Ordinal)
                    ) ?? throw new ArgumentException("File has no patch in this commit.", nameof(filePath));
                return new GitCommitFilePatch(
                    commit.Sha,
                    entry.Path,
                    GitDiffPreviewLimit.ForDisplay(entry.Patch),
                    entry.LinesAdded,
                    entry.LinesDeleted
                );
            },
            cancellationToken
        );
}
