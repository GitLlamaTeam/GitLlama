using System.Security.Cryptography;
using LibGit2Sharp;

namespace GitLlama.Git;

public sealed partial class GitPartialStageService
{
    /// <summary>Reverses selected unstaged text changes in the working file, preserving the index.</summary>
    public Task DiscardAsync(string repositoryPath, string relativePath, string expectedPatch,
        IReadOnlyCollection<int> selectedLines, CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        if (!Lines(expectedPatch).Any(line => line.IsChange && selectedLines.Contains(line.Index)))
            throw new InvalidOperationException("Select at least one added or deleted line.");

        using var repo = new Repository(repositoryPath);
        using var readOnly = GitLfsFilter.ReadOnly(repo);
        if (repo.Info.IsBare)
            throw new InvalidOperationException("A bare repository has no working file to discard.");

        var path = relativePath.Replace('\\', '/');
        var absolute = GitPathGuard.RegularWorkingFile(repo, path);
        var indexPath = Path.Combine(repo.Info.Path, "index");
        byte[] IndexFingerprint()
        {
            if (!File.Exists(indexPath)) return [];
            using var stream = File.OpenRead(indexPath);
            return SHA256.HashData(stream);
        }
        var indexFingerprint = IndexFingerprint();
        if (repo.Index.Conflicts.Any())
            throw new InvalidOperationException("Resolve conflicts before discarding selected changes.");
        var index = repo.Index[path];
        if (index is not null && index.Mode is not (Mode.NonExecutableFile or Mode.ExecutableFile)
            || Directory.Exists(absolute))
            throw new InvalidOperationException("Discarding selected changes supports regular text files.");
        if (GitLfsService.IsLfsPath(repo, path)
            || Lines(expectedPatch).Any(line => line.IsChange
                && line.Text[1..] == "version https://git-lfs.github.com/spec/v1"))
            throw new InvalidOperationException("Use whole-file discard for Git LFS files.");

        var existed = File.Exists(absolute);
        if (existed && new FileInfo(absolute).Length > 4 * 1024 * 1024)
            throw new InvalidOperationException("Use whole-file discard for files larger than 4 MB.");
        var working = existed ? File.ReadAllBytes(absolute) : [];
        byte[] baseline = [];
        if (index is not null)
        {
            var blob = repo.Lookup<Blob>(index.Id)!;
            if (blob.Size > 4 * 1024 * 1024)
                throw new InvalidOperationException("Use whole-file discard for files larger than 4 MB.");
            using var source = blob.GetContentStream(new FilteringOptions(path));
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            baseline = buffer.ToArray();
        }

        using var patch = repo.Diff.Compare<Patch>([path], true,
            new ExplicitPathsOptions { ShouldFailOnUnmatchedPath = false });
        if (patch.Content != expectedPatch)
            throw new InvalidOperationException("The file changed since this diff was loaded. Refresh and review it again.");

        var output = SelectChanges(working, baseline, expectedPatch, selectedLines, reverse: true, ct);
        void VerifySnapshot()
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(absolute) != existed
                || (existed && !File.ReadAllBytes(absolute).SequenceEqual(working))
                || !IndexFingerprint().SequenceEqual(indexFingerprint))
                throw new InvalidOperationException("The file or staged changes changed during discard. Refresh and review it again.");
        }

        if (output.Length == 0 && index is null)
        {
            VerifySnapshot();
            if (existed) File.Delete(absolute);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        var temporary = Path.Combine(Path.GetDirectoryName(absolute)!, ".gitllama-discard-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(temporary, output);
            if (!OperatingSystem.IsWindows())
            {
                var mode = existed ? File.GetUnixFileMode(absolute) : File.GetUnixFileMode(temporary);
                if (!existed && index?.Mode == Mode.ExecutableFile)
                    mode |= UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                File.SetUnixFileMode(temporary, mode);
            }
            VerifySnapshot();
            if (existed) File.Replace(temporary, absolute, null);
            else File.Move(temporary, absolute);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }, ct);
}
