using LibGit2Sharp;

namespace GitLlama.Git;

/// <summary>Reads staged and unstaged patches without modifying the repository.</summary>
public sealed class GitDiffService
{
    public Task<GitFileDiff> GetFileDiffAsync(
        string repositoryPath,
        string relativePath,
        CancellationToken cancellationToken = default
    ) =>
        Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
                ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
                using var repository = new Repository(repositoryPath);
                using var lfsRead = GitLfsFilter.ReadOnly(repository);
                if (repository.Info.IsBare)
                {
                    throw new InvalidOperationException("A bare repository has no working tree.");
                }

                var paths = new[] { relativePath };
                var options = new CompareOptions { ContextLines = 3 };
                var literalPaths = new ExplicitPathsOptions { ShouldFailOnUnmatchedPath = false };
                var headTree = repository.Head.Tip?.Tree;
                var headEntry = headTree?[relativePath];
                var indexEntry = repository.Index[relativePath];
                var indexBlob = indexEntry is null ? null : repository.Lookup<Blob>(indexEntry.Id);
                var stagedTooLarge = GitDiffPreviewLimit.ExceedsFileLimit(headEntry?.Target as Blob)
                    || GitDiffPreviewLimit.ExceedsFileLimit(indexBlob);
                var unstagedTooLarge = GitDiffPreviewLimit.ExceedsFileLimit(indexBlob)
                    || GitDiffPreviewLimit.ExceedsWorkingFileLimit(repository, relativePath);
                cancellationToken.ThrowIfCancellationRequested();

                using var staged = stagedTooLarge ? null
                    : repository.Diff.Compare<Patch>(headTree, DiffTargets.Index, paths, literalPaths, options);
                cancellationToken.ThrowIfCancellationRequested();
                // LibGit2Sharp compares the index against the working directory directly.
                // Include untracked content instead of fabricating patches from text files.
                using var unstaged = unstagedTooLarge ? null
                    : repository.Diff.Compare<Patch>(paths, true, literalPaths, options);
                cancellationToken.ThrowIfCancellationRequested();
                return new GitFileDiff(relativePath,
                    stagedTooLarge
                        ? (headEntry?.Target.Id == indexEntry?.Id && headEntry?.Mode == indexEntry?.Mode
                            ? "" : GitDiffPreviewLimit.Message)
                        : GitDiffPreviewLimit.ForDisplay(staged!.Content),
                    unstagedTooLarge ? GitDiffPreviewLimit.Message : GitDiffPreviewLimit.ForDisplay(unstaged!.Content));
            },
            cancellationToken
        );
}

public sealed record GitFileDiff(string Path, string StagedPatch, string UnstagedPatch);
