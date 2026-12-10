using LibGit2Sharp;

namespace GitLlama.Git;

/// <summary>Bounds preview work before native diff generation and before text rendering.</summary>
public static class GitDiffPreviewLimit
{
    public const int MaxFileBytes = 1_000_000;
    public const int MaxPatchCharacters = 500_000;
    public const int MaxLines = 5_000;
    public const int MaxLineCharacters = 4_000;
    public const string Message = "Diff too large to display. Preview limits: 1 MB per file, 500,000 diff characters, 5,000 lines, or 4,000 characters per line. You can still stage or unstage the whole file.";

    public static bool ExceedsTextLimit(string text)
    {
        if (text.Length > MaxPatchCharacters) return true;
        var lines = 1;
        var column = 0;
        foreach (var c in text)
        {
            if (c == '\n')
            {
                if (++lines > MaxLines) return true;
                column = 0;
            }
            else if (++column > MaxLineCharacters) return true;
        }
        return false;
    }

    public static string ForDisplay(string patch) => ExceedsTextLimit(patch) ? Message : patch;

    internal static bool ExceedsFileLimit(Blob? blob) => blob?.Size > MaxFileBytes;

    internal static bool ExceedsWorkingFileLimit(Repository repo, string path)
    {
        var file = GitPathGuard.RegularWorkingFile(repo, path);
        return File.Exists(file) && new FileInfo(file).Length > MaxFileBytes;
    }
}
