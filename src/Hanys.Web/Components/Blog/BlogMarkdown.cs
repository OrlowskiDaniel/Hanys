using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;

namespace Hanys.Web.Components.Blog;

/// <summary>
/// Turns a post's Markdown into HTML that is safe to put on the page: raw HTML is shown as text,
/// and only http, https, mailto and relative links survive. Only the admin writes posts, but a
/// pasted snippet shouldn't be able to run script in a reader's browser.
/// </summary>
internal static class BlogMarkdown
{
    /// <remarks>
    /// Extensions are picked one by one rather than with <c>UseAdvancedExtensions</c>: that
    /// bundle includes generic attributes (<c>{onclick=...}</c>), which would let Markdown write
    /// event handlers into the HTML.
    /// </remarks>
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseAutoIdentifiers(Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub)
        .UseFootnotes()
        .UseListExtras()
        .DisableHtml()
        .Build();

    private static readonly string[] SafeSchemes = [Uri.UriSchemeHttp, Uri.UriSchemeHttps, Uri.UriSchemeMailto];

    public static MarkupString Render(string? markdown)
    {
        var document = Markdown.Parse(markdown ?? string.Empty, Pipeline);

        foreach (var link in document.Descendants<LinkInline>())
        {
            if (!IsSafeUrl(link.Url))
            {
                link.Url = "#";
                continue;
            }

            var attributes = link.GetAttributes();
            if (link.IsImage)
            {
                attributes.AddPropertyIfNotExist("loading", "lazy");
            }
            else if (IsExternal(link.Url))
            {
                attributes.AddPropertyIfNotExist("target", "_blank");
                attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");
            }
        }

        foreach (var autolink in document.Descendants<AutolinkInline>())
        {
            if (!autolink.IsEmail && !IsSafeUrl(autolink.Url))
            {
                autolink.Url = "#";
            }
        }

        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        writer.Flush();
        return new MarkupString(writer.ToString());
    }

    /// <summary>
    /// Relative URLs (<c>/blog/x</c>, <c>#notes</c>, <c>image.png</c>) are allowed. Anything with a
    /// scheme must use one from <see cref="SafeSchemes"/>, which rules out <c>javascript:</c> and
    /// <c>data:</c>.
    /// </summary>
    internal static bool IsSafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return true;
        }

        var trimmed = url.Trim();
        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        var firstDelimiter = trimmed.IndexOfAny(['/', '?', '#']);
        var hasScheme = colon >= 0 && (firstDelimiter < 0 || colon < firstDelimiter);
        if (!hasScheme)
        {
            return true;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute)
            && SafeSchemes.Contains(absolute.Scheme, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsExternal(string? url) =>
        url is not null
        && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("//", StringComparison.Ordinal));
}
