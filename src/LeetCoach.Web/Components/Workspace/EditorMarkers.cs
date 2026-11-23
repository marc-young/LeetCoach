using BlazorMonaco;
using BlazorMonaco.Editor;
using LeetCoach.Core.Judging;
using LeetCoach.Web.Services;
using Microsoft.JSInterop;

namespace LeetCoach.Web.Components.Workspace;

/// <summary>The editor markers a Run's result calls for: its compile errors, or the line its first failure threw on.</summary>
public static class EditorMarkers
{
    private const string Owner = "leetcoach";

    /// <summary>Replaces the editor's markers with the result's; no result clears them.</summary>
    public static async Task ShowAsync(IJSRuntime js, StandaloneCodeEditor editor, RunResult? result)
    {
        var markers = For(result);
        await Global.SetModelMarkers(js, await editor.GetModel(), Owner, markers);
    }

    private static List<MarkerData> For(RunResult? result)
    {
        var markers = new List<MarkerData>();
        if (result?.Status == RunStatus.CompileError)
        {
            markers.AddRange(result.Diagnostics.Select(d => new MarkerData
            {
                Message = $"{d.Id}: {d.Message}",
                Severity = MarkerSeverity.Error,
                StartLineNumber = d.Line,
                StartColumn = d.Column,
                EndLineNumber = d.EndLine,
                EndColumn = Math.Max(d.EndColumn, d.Column + 1),
            }));
        }
        else if (result?.FirstFailure?.Error is { Line: { } line } error)
        {
            markers.Add(new MarkerData
            {
                Message = Display.ErrorText(error),
                Severity = MarkerSeverity.Error,
                StartLineNumber = line,
                StartColumn = 1,
                EndLineNumber = line,
                EndColumn = 1000,
            });
        }

        return markers;
    }
}
