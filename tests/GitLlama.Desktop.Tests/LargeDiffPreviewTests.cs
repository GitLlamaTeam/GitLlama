using Avalonia.Headless.XUnit;
using GitLlama.Desktop.Controls;
using GitLlama.Git;
using Xunit;

namespace GitLlama.Desktop.Tests;

public sealed class LargeDiffPreviewTests
{
    [AvaloniaFact]
    public void ViewersRefuseLargeDiffsAndRecoverWhenAnotherFileIsSelected()
    {
        const string small = "@@ -1 +1 @@\n-old\n+new\n";
        var patch = new PatchView { FilePath = "Test.cs", Patch = small };
        patch.SelectedLine = PatchView.DisplayLines(small).Single(line => line.Kind == "Added");
        var oversized = "@@ -0,0 +1 @@\n+" + new string('x', GitDiffPreviewLimit.MaxLineCharacters + 1);
        patch.Patch = oversized;
        Assert.Equal(GitDiffPreviewLimit.Message, patch.Editor.Text);
        Assert.Null(patch.SelectedLine);
        Assert.DoesNotContain(PatchView.DisplayLines(oversized), line => line.IsChange);
        patch.FilePath = "Another.cs";
        Assert.Equal(GitDiffPreviewLimit.Message, patch.Editor.Text);
        patch.Patch = small;
        Assert.Contains("new", patch.Editor.Text);
        Assert.DoesNotContain(GitDiffPreviewLimit.Message, patch.Editor.Text);

        var code = new CodeView { FilePath = "Test.cs", Text = oversized };
        Assert.Equal(GitDiffPreviewLimit.Message, code.Editor.Text);
        code.Text = "public int Count;";
        Assert.Equal("public int Count;", code.Editor.Text);
    }
}
