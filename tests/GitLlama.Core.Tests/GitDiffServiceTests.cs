using GitLlama.Git;
using LibGit2Sharp;
using Xunit;

namespace GitLlama.Core.Tests;

public sealed class GitDiffServiceTests
{
    [Theory]
    [InlineData("bytes")]
    [InlineData("lines")]
    [InlineData("long-line")]
    public async Task OversizedPreviewsStayBoundedThroughStageUnstageAndHistory(string limit)
    {
        var path = Path.Combine(Path.GetTempPath(), "gitllama-large-diff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            Repository.Init(path);
            using var repo = new Repository(path);
            repo.Config.Set("core.autocrlf", false);
            var signature = new Signature("Test", "test@example.invalid", DateTimeOffset.UtcNow);
            File.WriteAllText(Path.Combine(path, "large.txt"), "base\n");
            Commands.Stage(repo, "large.txt");
            repo.Commit("Base", signature, signature);
            var content = limit switch
            {
                "bytes" => string.Concat(Enumerable.Repeat("payload\n", GitDiffPreviewLimit.MaxFileBytes / 8 + 1)),
                "lines" => string.Concat(Enumerable.Repeat("line\n", GitDiffPreviewLimit.MaxLines + 1)),
                _ => new string('x', GitDiffPreviewLimit.MaxLineCharacters + 1),
            };
            var file = Path.Combine(path, "large.txt");
            File.WriteAllText(Path.Combine(path, "new.txt"), content);
            var diff = new GitDiffService();
            Assert.Equal(GitDiffPreviewLimit.Message, (await diff.GetFileDiffAsync(path, "new.txt")).UnstagedPatch);
            File.Delete(Path.Combine(path, "new.txt"));
            File.WriteAllText(file, content);
            Assert.Equal(GitDiffPreviewLimit.Message, (await diff.GetFileDiffAsync(path, "large.txt")).UnstagedPatch);
            Commands.Stage(repo, "large.txt");
            Assert.Equal(GitDiffPreviewLimit.Message, (await diff.GetFileDiffAsync(path, "large.txt")).StagedPatch);
            Commands.Unstage(repo, "large.txt");
            Assert.Equal(GitDiffPreviewLimit.Message, (await diff.GetFileDiffAsync(path, "large.txt")).UnstagedPatch);
            Assert.Equal(content, File.ReadAllText(file));
            Commands.Stage(repo, "large.txt");
            var commit = repo.Commit("Large", signature, signature);
            Assert.Equal(GitDiffPreviewLimit.Message,
                (await new GitCommitFilePatchService().GetAsync(path, commit.Sha, "large.txt")).PatchText);
            File.Delete(file);
            Assert.Equal(GitDiffPreviewLimit.Message, (await diff.GetFileDiffAsync(path, "large.txt")).UnstagedPatch);
            File.WriteAllText(file, "small again\n");
            // Both old and new sides must fit, including deleted/index content.
            Assert.Equal(GitDiffPreviewLimit.Message, (await diff.GetFileDiffAsync(path, "large.txt")).UnstagedPatch);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            Directory.Delete(path, true);
        }
    }

    [Fact]
    public void OversizedPatchHasNoActionablePartialChanges()
    {
        var patch = "@@ -0,0 +1 @@\n+" + new string('x', GitDiffPreviewLimit.MaxPatchCharacters);
        var line = Assert.Single(GitPartialStageService.Lines(patch));
        Assert.Equal(GitDiffPreviewLimit.Message, line.Text);
        Assert.False(line.IsChange);
        Assert.Empty(line.Hunk);
        var sides = GitWorkingTreeReviewService.SideBySide(patch);
        Assert.Equal(GitDiffPreviewLimit.Message, sides.Before);
        Assert.Equal(GitDiffPreviewLimit.Message, sides.After);
    }

    [Fact]
    public async Task DeletedTrackedFileAppearsInUnstagedPatch()
    {
        var path = Path.Combine(Path.GetTempPath(), "gitllama-deleted-diff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            Repository.Init(path);
            var file = Path.Combine(path, "removed.txt");
            File.WriteAllText(file, "removed content\n");
            using (var repository = new Repository(path))
            {
                Commands.Stage(repository, "removed.txt");
                var signature = new Signature("Test", "test@example.invalid", DateTimeOffset.UtcNow);
                repository.Commit("Initial", signature, signature);
            }

            File.Delete(file);
            var result = await new GitDiffService().GetFileDiffAsync(path, "removed.txt");
            Assert.Empty(result.StagedPatch);
            Assert.Contains("-removed content", result.UnstagedPatch);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            }

            Directory.Delete(path, true);
        }
    }

    [Fact]
    public async Task UntrackedFileIsVisibleAsAddedLines()
    {
        var path = Path.Combine(Path.GetTempPath(), "gitllama-untracked-diff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            Repository.Init(path);
            File.WriteAllText(Path.Combine(path, "new.txt"), "first line\nsecond line\n");
            var result = await new GitDiffService().GetFileDiffAsync(path, "new.txt");
            Assert.Empty(result.StagedPatch);
            Assert.Contains("+first line", result.UnstagedPatch);
            Assert.Contains("+second line", result.UnstagedPatch);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            }

            Directory.Delete(path, true);
        }
    }

    [Fact]
    public async Task ReportsStagedAndUnstagedVersionsSeparately()
    {
        var path = Path.Combine(Path.GetTempPath(), "gitllama-diff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            Repository.Init(path);
            var file = Path.Combine(path, "sample.txt");
            File.WriteAllText(file, "base\n");
            using (var repository = new Repository(path))
            {
                Commands.Stage(repository, "sample.txt");
                var signature = new Signature("Test", "test@example.invalid", DateTimeOffset.UtcNow);
                repository.Commit("Base", signature, signature);
            }

            File.WriteAllText(file, "staged\n");
            using (var repository = new Repository(path))
            {
                Commands.Stage(repository, "sample.txt");
            }

            File.WriteAllText(file, "unstaged\n");

            var result = await new GitDiffService().GetFileDiffAsync(path, "sample.txt");
            Assert.Contains("+staged", result.StagedPatch);
            Assert.DoesNotContain("+unstaged", result.StagedPatch);
            Assert.Contains("+unstaged", result.UnstagedPatch);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            }

            Directory.Delete(path, true);
        }
    }
}
