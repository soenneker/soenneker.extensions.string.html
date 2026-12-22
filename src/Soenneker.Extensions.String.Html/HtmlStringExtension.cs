using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Soenneker.Extensions.Spans.ReadOnly.Chars.Html;
using Soenneker.Extensions.Task;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.PooledStringBuilders;
using System;
using System.Diagnostics.Contracts;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AngleSharpContextType = Soenneker.AngleSharp.Parser.Enums.AngleSharpContextType;
using AngleSharpParser = Soenneker.AngleSharp.Parser.AngleSharpParser;

namespace Soenneker.Extensions.String.Html;

/// <summary>
/// A collection of helpful HTML string extension methods.
/// </summary>
public static class HtmlStringExtension
{
    [ThreadStatic]
    private static PrettyMarkupFormatter? _prettyFormatter;
    private static readonly AngleSharpParser _angleSharpParser = new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ValueTask<HtmlParser> GetParser(CancellationToken cancellationToken)
    {
        return _angleSharpParser.Get(AngleSharpContextType.Fast, cancellationToken);
    }

    /// <summary>
    /// Converts an HTML-formatted string to its Markdown representation.
    /// </summary>
    /// <remarks>If the input string does not resemble HTML, the method returns the input unchanged. This
    /// method is designed to handle null or white-space inputs gracefully.</remarks>
    /// <param name="html">The HTML string to convert. If the value is null or consists only of white-space characters, the method returns
    /// the input unchanged.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A string containing the Markdown representation of the input HTML. Returns null if the input is null.</returns>
    [Pure]
    public static ValueTask<string?> ToMarkdownFromHtml(this string? html,
        CancellationToken cancellationToken = default)
    {
        // Optional fast-fail: if it doesn't even resemble HTML, skip conversion.
        if (html is null || !html.AsSpan().LooksLikeHtml())
            return new ValueTask<string?>(html);

        return ToMarkdownFromHtmlAsync(html, cancellationToken);
    }

    private static async ValueTask<string?> ToMarkdownFromHtmlAsync(string html, CancellationToken cancellationToken)
    {
        HtmlParser parser = await GetParser(cancellationToken).NoSync();
        return ToMarkdownFromHtmlCore(html, parser);
    }

    private static bool TryGetSimpleText(string html, out ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> span = html;
        if (span.StartsWith("<p>") && span.EndsWith("</p>"))
            text = span[3..^4];
        else if (span.StartsWith("<div>") && span.EndsWith("</div>"))
            text = span[5..^6];
        else if (span.StartsWith("<span>") && span.EndsWith("</span>"))
            text = span[6..^7];
        else
        {
            text = default;
            return false;
        }

        // The parser handles nested markup, character references, line endings, nulls and U+FFFF.
        return !text.ContainsAny("<&\r\0\uffff");
    }

    private static string ToMarkdownFromHtmlCore(string html, HtmlParser parser)
    {
        if (TryGetSimpleText(html, out ReadOnlySpan<char> simple))
        {
            simple = simple.Trim();
            if (IsNormalizedText(simple))
                return simple.ToString();

            var buffer = new PooledStringBuilder(simple.Length);
            try
            {
                AppendCollapsedText(ref buffer, simple);
                return buffer.ToString();
            }
            finally
            {
                buffer.Dispose();
            }
        }

        IHtmlDocument document = parser.ParseDocument(html);
        IElement root = document.Body ?? document.DocumentElement;
        // A lone paragraph or plain container adds no Markdown after boundary whitespace is removed.
        if (root.ChildNodes is { Length: 1 } children)
        {
            INode child = children[0];
            if (child is IElement { LocalName: "p" or "div" or "span" } && child.ChildNodes is { Length: 1 } items)
                child = items[0];

            if (child is IText text)
            {
                string data = text.Data;
                if (IsNormalizedText(data.AsSpan().Trim()))
                    return data.Trim();
            }
        }

        var sb = new PooledStringBuilder(html.Length);

        try
        {
            AppendMarkdown(root, ref sb, 0);
            return NormalizeMarkdown(ref sb);
        }
        catch
        {
            sb.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Formats the specified string as HTML if it appears to be valid HTML content.
    /// </summary>
    /// <remarks>If the input string does not resemble HTML, it is returned unchanged. The method uses an HTML
    /// parser to format the content, ensuring proper HTML structure.</remarks>
    /// <param name="html">The HTML string to format. If null or whitespace, it is returned unchanged.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The formatted HTML string, or null if the input was null or whitespace.</returns>
    [Pure]
    public static ValueTask<string?> FormatAsHtml(this string? html,
        CancellationToken cancellationToken = default)
    {
        if (html is null || !html.AsSpan().LooksLikeHtml())
            return new ValueTask<string?>(html);

        return FormatAsHtmlAsync(html, cancellationToken);
    }

    private static async ValueTask<string?> FormatAsHtmlAsync(string html, CancellationToken cancellationToken)
    {
        HtmlParser parser = await GetParser(cancellationToken).NoSync();
        IHtmlDocument document = await parser.ParseDocumentAsync(html, cancellationToken).NoSync();
        // PrettyMarkupFormatter tracks indentation. Reuse it only during synchronous serialization.
        PrettyMarkupFormatter formatter = _prettyFormatter ?? new PrettyMarkupFormatter();
        _prettyFormatter = null;
        string result = document.ToHtml(formatter);
        _prettyFormatter = formatter;
        return result;
    }

    /// <summary>
    /// Removes all HTML tags from the specified string and returns the plain text content.
    /// </summary>
    /// <remarks>If the input string does not appear to contain HTML, the method trims and returns the input
    /// as is. This method is useful for sanitizing user input or extracting readable text from HTML
    /// documents.</remarks>
    /// <param name="html">The HTML string from which to remove tags. If the value is null or consists only of white-space characters, the
    /// method returns the input unchanged.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A string containing the plain text extracted from the HTML input. Returns null if the input is null.</returns>
    [Pure]
    public static ValueTask<string?> StripTagsFromHtml(this string? html,
        CancellationToken cancellationToken = default)
    {
        if (html.IsNullOrWhiteSpace())
            return new ValueTask<string?>(html);

        if (!html.AsSpan().LooksLikeHtml())
            return new ValueTask<string?>(html.Trim());

        return StripTagsFromHtmlAsync(html, cancellationToken);
    }

    private static async ValueTask<string?> StripTagsFromHtmlAsync(string html, CancellationToken cancellationToken)
    {
        HtmlParser parser = await GetParser(cancellationToken).NoSync();
        if (!cancellationToken.IsCancellationRequested && TryGetSimpleText(html, out ReadOnlySpan<char> simple))
            return simple.Trim().ToString();

        IHtmlDocument document = await parser.ParseDocumentAsync(html, cancellationToken).NoSync();

        // Trim() allocates only if needed.
        string? text = document.Body?.TextContent;
        return text?.Trim() ?? html.Trim();
    }

    /// <summary>
    /// Determines whether the specified string contains HTML content.
    /// </summary>
    /// <remarks>This method first checks if the input string is null or empty before evaluating its content.
    /// It uses a span-based approach to efficiently determine if the string appears to contain HTML.</remarks>
    /// <param name="html">The string to evaluate for HTML content. This parameter can be null or empty, in which case the method returns
    /// <see langword="false"/>.</param>
    /// <returns><see langword="true"/> if the string contains HTML content; otherwise, <see langword="false"/>.</returns>
    [Pure]
    public static bool ContainsHtml(this string? html)
    {
        if (html.IsNullOrEmpty())
            return false;

        return html.AsSpan().LooksLikeHtml();
    }

    /// <summary>
    /// Minifies the specified HTML string by removing unnecessary whitespace and formatting, producing a more compact
    /// representation.
    /// </summary>
    /// <remarks>The method first checks whether the input string appears to be HTML before attempting to
    /// minify it. If the input does not resemble HTML, it is returned unchanged. This method does not validate or
    /// correct malformed HTML.</remarks>
    /// <param name="html">The HTML string to be minified. If the value is null or consists only of whitespace, the original value is
    /// returned.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A minified version of the input HTML string, or the original value if the input is null, whitespace, or does not
    /// resemble HTML.</returns>
    [Pure]
    public static ValueTask<string?> MinifyHtml(this string? html, CancellationToken cancellationToken = default)
    {
        if (html is null || !html.AsSpan().LooksLikeHtml())
            return new ValueTask<string?>(html);

        return MinifyHtmlAsync(html, cancellationToken);
    }

    private static async ValueTask<string?> MinifyHtmlAsync(string html, CancellationToken cancellationToken)
    {
        HtmlParser parser = await GetParser(cancellationToken).NoSync();
        IHtmlDocument document = await parser.ParseDocumentAsync(html, cancellationToken).NoSync();
        return document.ToHtml(HtmlMarkupFormatter.Instance);
    }

    /// <summary>
    /// Determines whether the specified HTML string contains an element with the given tag name.
    /// </summary>
    /// <remarks>This method performs a preliminary check for the presence of the opening tag to improve
    /// performance. If the tag is not found, the method returns false without parsing the HTML.</remarks>
    /// <param name="html">The HTML string to search. Cannot be null or consist only of white-space characters.</param>
    /// <param name="tagName">The name of the HTML tag to search for. Cannot be null or consist only of white-space characters.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>true if an element with the specified tag name is found in the HTML string; otherwise, false.</returns>
    [Pure]
    public static ValueTask<bool> HasHtmlElement(this string? html, string tagName,
        CancellationToken cancellationToken = default)
    {
        if (html.IsNullOrWhiteSpace() || tagName.IsNullOrWhiteSpace())
            return new ValueTask<bool>(false);

        // Cheap pre-check to avoid parsing most of the time.
        if (!html.AsSpan().ContainsOpenTag(tagName.AsSpan()))
            return new ValueTask<bool>(false);

        return HasHtmlElementAsync(html, tagName, cancellationToken);
    }

    private static async ValueTask<bool> HasHtmlElementAsync(string html, string tagName, CancellationToken cancellationToken)
    {
        HtmlParser parser = await GetParser(cancellationToken).NoSync();
        // At the start of a document these tags always create a body element, regardless of their content.
        if (!cancellationToken.IsCancellationRequested &&
            (html.StartsWith("<p>", StringComparison.Ordinal) && tagName.Equals("p", StringComparison.OrdinalIgnoreCase) ||
             html.StartsWith("<div>", StringComparison.Ordinal) && tagName.Equals("div", StringComparison.OrdinalIgnoreCase) ||
             html.StartsWith("<span>", StringComparison.Ordinal) && tagName.Equals("span", StringComparison.OrdinalIgnoreCase)))
            return true;

        IHtmlDocument document = await parser.ParseDocumentAsync(html, cancellationToken).NoSync();

        return ContainsElement(document, tagName, 0);
    }

    private static bool ContainsElement(INode parent, string tagName, int depth)
    {
        INodeList children = parent.ChildNodes;
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] is not IElement element)
                continue;

            if (element.LocalName.Equals(tagName, StringComparison.OrdinalIgnoreCase))
                return true;

            if (!element.HasChildNodes)
                continue;

            if (depth < 64)
            {
                if (ContainsElement(element, tagName, depth + 1))
                    return true;
            }
            else
            {
                // Keep stack usage bounded for deeply nested markup.
                foreach (IElement descendant in element.GetElementsByTagName("*"))
                {
                    if (descendant.LocalName.Equals(tagName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }

        return false;
    }

    private static void AppendMarkdown(INode node, ref PooledStringBuilder sb, int listDepth)
    {
        INodeList children = node.ChildNodes;
        for (int i = 0; i < children.Length; i++)
        {
            INode child = children[i];
            if (child is IText text)
            {
                AppendCollapsedText(ref sb, text.Data);
                continue;
            }

            if (child is not IElement element)
                continue;

            string tagName = element.LocalName;

            switch (tagName)
            {
                case "br":
                    sb.AppendLine();
                    break;

                case "p":
                    AppendMarkdownBlock(element, ref sb, listDepth);
                    break;

                case "strong":
                case "b":
                    WrapInline(element, ref sb, listDepth, "**");
                    break;

                case "em":
                case "i":
                    WrapInline(element, ref sb, listDepth, "*");
                    break;

                case "a":
                    AppendLink(element, ref sb, listDepth);
                    break;

                case "h1":
                case "h2":
                case "h3":
                case "h4":
                case "h5":
                case "h6":
                    AppendHeading(element, ref sb, listDepth, tagName[1] - '0');
                    break;

                case "ul":
                case "ol":
                    AppendList(element, ref sb, listDepth, tagName == "ol");
                    break;

                case "li":
                    AppendMarkdown(element, ref sb, listDepth);
                    break;

                case "blockquote":
                    AppendBlockQuote(element, ref sb, listDepth);
                    break;

                case "code":
                    WrapInline(element, ref sb, listDepth, "`");
                    break;

                case "pre":
                    AppendPreformatted(element, ref sb);
                    break;

                default:
                    AppendMarkdown(element, ref sb, listDepth);
                    break;
            }
        }
    }

    private static void AppendMarkdownBlock(IElement element, ref PooledStringBuilder sb, int listDepth)
    {
        EnsureBlankLine(ref sb);
        AppendMarkdown(element, ref sb, listDepth);
        EnsureBlankLine(ref sb);
    }

    private static void AppendHeading(IElement element, ref PooledStringBuilder sb, int listDepth, int level)
    {
        EnsureBlankLine(ref sb);
        sb.Append('#', level);
        sb.Append(' ');
        AppendMarkdown(element, ref sb, listDepth);
        EnsureBlankLine(ref sb);
    }

    private static void AppendList(IElement element, ref PooledStringBuilder sb, int listDepth, bool ordered)
    {
        EnsureBlankLine(ref sb);
        var index = 1;

        INodeList children = element.ChildNodes;
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] is not IElement item || !item.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase))
                continue;

            sb.Append(' ', listDepth * 2);
            if (ordered)
            {
                sb.Append(index);
                sb.Append(". ");
            }
            else
            {
                sb.Append("- ");
            }
            AppendMarkdown(item, ref sb, listDepth + 1);
            TrimTrailingWhitespace(ref sb);
            sb.AppendLine();
            index++;
        }

        EnsureBlankLine(ref sb);
    }

    private static void AppendLink(IElement element, ref PooledStringBuilder sb, int listDepth)
    {
        string? href = element.GetAttribute("href");

        if (href.IsNullOrWhiteSpace())
        {
            AppendMarkdown(element, ref sb, listDepth);
            return;
        }

        sb.Append('[');
        AppendMarkdown(element, ref sb, listDepth);
        sb.Append("](");
        sb.Append(href);
        sb.Append(')');
    }

    private static void AppendBlockQuote(IElement element, ref PooledStringBuilder sb, int listDepth)
    {
        var inner = new PooledStringBuilder();

        try
        {
            AppendMarkdown(element, ref inner, listDepth);
            ReadOnlySpan<char> innerText = inner.AsSpan().Trim();

            EnsureBlankLine(ref sb);

            while (true)
            {
                int newline = innerText.IndexOf('\n');
                ReadOnlySpan<char> line = newline < 0 ? innerText : innerText[..newline];
                line = line.TrimEnd('\r');

                sb.Append("> ");
                sb.Append(line);
                sb.AppendLine();

                if (newline < 0)
                    break;

                innerText = innerText[(newline + 1)..];
            }
        }
        finally
        {
            inner.Dispose();
        }

        EnsureBlankLine(ref sb);
    }

    private static void AppendPreformatted(IElement element, ref PooledStringBuilder sb)
    {
        EnsureBlankLine(ref sb);
        sb.AppendLine("```");
        sb.Append(element.TextContent.AsSpan().Trim());
        sb.AppendLine();
        sb.AppendLine("```");
        EnsureBlankLine(ref sb);
    }

    private static void WrapInline(IElement element, ref PooledStringBuilder sb, int listDepth, string marker)
    {
        sb.Append(marker);
        AppendMarkdown(element, ref sb, listDepth);
        TrimTrailingWhitespace(ref sb);
        sb.Append(marker);
    }

    private static void AppendCollapsedText(ref PooledStringBuilder sb, scoped ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> textSpan = text.TrimStart();
        if (textSpan.IsEmpty)
            return;

        ReadOnlySpan<char> current = sb.AsSpan();
        bool needsSpace = current.Length > 0 && !char.IsWhiteSpace(current[^1]) &&
                          !IsMarkdownOpeningPunctuation(current[^1]);

        if (needsSpace && !IsMarkdownClosingPunctuation(textSpan[0]))
            sb.Append(' ');

        textSpan = textSpan.TrimEnd();
        if (textSpan.Length >= 16 && IsNormalizedText(textSpan))
        {
            sb.Append(textSpan);
            return;
        }

        Span<char> destination = sb.AppendSpan(textSpan.Length);
        int written = 0;
        for (int i = 0; i < textSpan.Length; i++)
        {
            char c = textSpan[i];
            if (char.IsWhiteSpace(c))
            {
                c = ' ';
                while (i + 1 < textSpan.Length && char.IsWhiteSpace(textSpan[i + 1]))
                    i++;
            }
            destination[written++] = c;
        }
        if (written < destination.Length)
            sb.Shrink(destination.Length - written);
    }

    private static bool IsNormalizedText(ReadOnlySpan<char> text)
    {
        return !text.ContainsAnyExceptInRange(' ', '~') && !text.Contains("  ", StringComparison.Ordinal);
    }

    private static string NormalizeMarkdown(ref PooledStringBuilder sb)
    {
        ReadOnlySpan<char> current = sb.AsSpan();
        var trailing = 0;

        for (int i = current.Length - 1; i >= 0 && char.IsWhiteSpace(current[i]); i--)
            trailing++;

        if (trailing > 0)
            sb.Shrink(trailing);

        return sb.ToStringAndDispose();
    }

    private static void EnsureBlankLine(ref PooledStringBuilder sb)
    {
        TrimTrailingWhitespace(ref sb);

        if (sb.Length == 0)
            return;

        ReadOnlySpan<char> current = sb.AsSpan();

        if (current.Length >= 2 && current[^1] == '\n' && current[^2] == '\n')
            return;

        if (current[^1] != '\n')
            sb.AppendLine();

        sb.AppendLine();
    }

    private static void TrimTrailingWhitespace(ref PooledStringBuilder sb)
    {
        ReadOnlySpan<char> current = sb.AsSpan();
        var count = 0;

        for (int i = current.Length - 1; i >= 0 && char.IsWhiteSpace(current[i]) && current[i] != '\n'; i--)
        {
            count++;
        }

        if (count > 0)
            sb.Shrink(count);
    }

    private static bool IsMarkdownOpeningPunctuation(char value)
    {
        return value is '[' or '(' or '`' or '*';
    }

    private static bool IsMarkdownClosingPunctuation(char value)
    {
        return value is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']';
    }
}
