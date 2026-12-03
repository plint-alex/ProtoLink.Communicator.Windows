using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class EditableMarkdownRendererSelectionScriptTests
{
    [Fact]
    public void CreateEditableHtml_IncludesSelectionChangeReporting()
    {
        var html = new EditableMarkdownRenderer().CreateEditableHtml("<p>hi</p>");

        Assert.Contains("selectionChanged", html);
        Assert.Contains("dismissFormatBar", html);
        Assert.Contains("selectionchange", html);
        Assert.Contains("hasSelection", html);
        Assert.Contains("window._noteSelT", html);
    }

    [Fact]
    public void CreateEditableHtml_EditorFocusHasNoBlueOutline()
    {
        var html = new EditableMarkdownRenderer().CreateEditableHtml("<p>hi</p>");

        Assert.Contains("#editor:focus{outline:none;}", html);
        Assert.DoesNotContain("#0066cc", html);
        Assert.DoesNotContain("outline:2px solid", html);
    }
}
