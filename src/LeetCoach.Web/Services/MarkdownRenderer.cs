using Markdig;
using Microsoft.AspNetCore.Components;

namespace LeetCoach.Web.Services;

/// <summary>Renders Problem statements. Raw HTML in the Markdown is escaped, never rendered.</summary>
public sealed class MarkdownRenderer
{
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    public MarkupString Render(string markdown) => new(Markdown.ToHtml(markdown, _pipeline));
}
