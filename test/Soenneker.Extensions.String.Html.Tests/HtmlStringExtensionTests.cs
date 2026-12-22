using System.Threading;
using System.Threading.Tasks;
using Soenneker.Tests.Unit;

namespace Soenneker.Extensions.String.Html.Tests;

public class HtmlStringExtensionTests : UnitTest
{
    [Test]
    public async System.Threading.Tasks.Task Markdown_collapses_whitespace_and_preserves_list_boundaries()
    {
        const string html = "<ol> \n<li>First \u2003 item</li><!-- gap --><li>second\t item</li></ol>";
        await Assert.That(await html.ToMarkdownFromHtml()).IsEqualTo("1. First item\n2. second item");
        await Assert.That(await "<div>  Hello, world! </div>".ToMarkdownFromHtml()).IsEqualTo("Hello, world!");
        await Assert.That(await "<p>   </p>".ToMarkdownFromHtml()).IsEqualTo("");
        await Assert.That(await "<p>one  two \r\n three</p>".ToMarkdownFromHtml()).IsEqualTo("one two three");
    }

    [Test]
    public async System.Threading.Tasks.Task Element_search_handles_deep_markup_and_ignores_script_text()
    {
        string nested = string.Concat(System.Linq.Enumerable.Repeat("<div>", 100)) + "<aside>hi</aside>" +
                        string.Concat(System.Linq.Enumerable.Repeat("</div>", 100));
        await Assert.That(await nested.HasHtmlElement("ASIDE")).IsTrue();
        await Assert.That(await "<script>let tag = '<aside>';</script>".HasHtmlElement("aside")).IsFalse();
    }

    [Test]
    public async System.Threading.Tasks.Task Parallel_formatting_keeps_indentation_independent(CancellationToken cancellationToken)
    {
        const string sample = "<div><section><p>item</p></section><p>end</p></div>";
        string expected = (await sample.FormatAsHtml(cancellationToken))!;
        await Parallel.ForAsync(0, 128, cancellationToken, async (i, token) =>
        {
            string label = $"item{i}";
            string formatted = (await sample.Replace("item", label).FormatAsHtml(token))!;
            await Assert.That(formatted).IsEqualTo(expected.Replace("item", label));
        });
    }

    [Test]
    public async System.Threading.Tasks.Task Simple_text_preserves_strip_spacing_and_collapses_markdown_spacing()
    {
        const string html = "<span>  First\t second\nthird  </span>";
        await Assert.That(await html.HasHtmlElement("SPAN")).IsTrue();
        await Assert.That(await "<p>a &amp; b</p>".HasHtmlElement("P")).IsTrue();
        await Assert.That(await "<div><p>text</p></div>".HasHtmlElement("p")).IsTrue();
        await Assert.That(await "<p>a\uFFFFz</p>".StripTagsFromHtml()).IsEqualTo("a\uFFFDz");
        await Assert.That(await "<p>a\uFFFFz</p>".ToMarkdownFromHtml()).IsEqualTo("a\uFFFDz");
        await Assert.That(await html.StripTagsFromHtml()).IsEqualTo("First\t second\nthird");
        await Assert.That(await html.ToMarkdownFromHtml()).IsEqualTo("First second third");
        await Assert.That(await "<p>a &amp; b</p>".ToMarkdownFromHtml()).IsEqualTo("a & b");
        await Assert.That(await "<div>plain <b>bold</b></div>".ToMarkdownFromHtml()).IsEqualTo("plain**bold**");
    }
}
