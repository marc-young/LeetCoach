using System.Text;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Planning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LeetCoach.Infrastructure.Generation;

public sealed class GenerationOptions
{
    public const string Section = "Anthropic";

    /// <summary>From User Secrets (<c>Anthropic:ApiKey</c>) in development, or the <c>ANTHROPIC_API_KEY</c> environment variable (spec §8.5).</summary>
    public string? ApiKey { get; set; }

    /// <summary>Room for the model's thinking as well as the draft itself.</summary>
    public int MaxTokens { get; set; } = 64_000;

    public int TimeoutMinutes { get; set; } = 15;

    /// <summary>Retries for rate limits, overloads and connection errors, with the SDK's backoff.</summary>
    public int MaxRetries { get; set; } = 2;
}

/// <summary>
/// <see cref="IProblemGenerator"/> backed by Claude through the official Anthropic SDK. The reply is constrained to
/// its Verification Profile's schema (<see cref="GenerationPrompt.Schema"/>) by structured outputs and streamed, since a draft with its thinking can
/// take minutes. A repair resends the conversation so far with the errors appended, so Claude sees its own draft.
/// </summary>
internal sealed partial class ClaudeProblemGenerator : IProblemGenerator, IDisposable
{
    /// <summary>Models that accept server-side refusal fallbacks in their routed ("default") form.</summary>
    private static readonly HashSet<string> FallbackModels = new(StringComparer.Ordinal)
    {
        "claude-fable-5-1", "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5",
    };

    private const string FallbackBeta = "server-side-fallback-2026-07-01";

    private readonly GenerationOptions _options;
    private readonly ISettingsStore _settings;
    private readonly ILogger<ClaudeProblemGenerator> _logger;
    private readonly Lazy<AnthropicClient> _client;

    public ClaudeProblemGenerator(IOptions<GenerationOptions> options, ISettingsStore settings, ILogger<ClaudeProblemGenerator> logger)
        : this(options, settings, logger, httpClient: null)
    {
    }

    /// <summary>Tests pass an <see cref="HttpClient"/> whose handler answers in place of Anthropic's API.</summary>
    internal ClaudeProblemGenerator(IOptions<GenerationOptions> options, ISettingsStore settings, ILogger<ClaudeProblemGenerator> logger, HttpClient? httpClient)
    {
        _options = options.Value;
        _settings = settings;
        _logger = logger;
        var timeout = TimeSpan.FromMinutes(Math.Clamp(_options.TimeoutMinutes, 1, 60));
        var retries = Math.Clamp(_options.MaxRetries, 0, 5);
        _client = new Lazy<AnthropicClient>(() => httpClient is null
            ? new AnthropicClient { ApiKey = _options.ApiKey!.Trim(), Timeout = timeout, MaxRetries = retries }
            : new AnthropicClient { ApiKey = _options.ApiKey!.Trim(), Timeout = timeout, MaxRetries = retries, HttpClient = httpClient });
    }

    public string? UnavailableReason => string.IsNullOrWhiteSpace(_options.ApiKey)
        ? "Problem generation needs an Anthropic API key. In development run `dotnet user-secrets set Anthropic:ApiKey <your key>` in src/LeetCoach.Web; for a published build set the ANTHROPIC_API_KEY environment variable. Then restart LeetCoach."
        : null;

    public async Task<GeneratorReply> GenerateAsync(GenerationRequest request, IReadOnlyList<RepairRound> repairs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(repairs);
        if (UnavailableReason is { } unavailable)
        {
            return GeneratorReply.Failed(unavailable);
        }

        var configured = (await _settings.GetAsync(cancellationToken)).AnthropicModel;
        var model = string.IsNullOrWhiteSpace(configured) ? Settings.DefaultAnthropicModel : configured.Trim();
        try
        {
            return await DraftAsync(model, request, repairs, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AnthropicUnauthorizedException ex)
        {
            LogApiFailure(ex, model);
            return GeneratorReply.Failed("Anthropic rejected the API key. Check the key in User Secrets or ANTHROPIC_API_KEY, then restart LeetCoach.");
        }
        catch (AnthropicForbiddenException ex)
        {
            LogApiFailure(ex, model);
            return GeneratorReply.Failed($"The API key isn't allowed to use {model}.");
        }
        catch (AnthropicNotFoundException ex)
        {
            LogApiFailure(ex, model);
            return GeneratorReply.Failed($"Anthropic doesn't know the model “{model}”. Check the model name in Settings.");
        }
        catch (AnthropicRateLimitException ex)
        {
            LogApiFailure(ex, model);
            return GeneratorReply.Failed("Anthropic's rate limit was reached. Wait a minute, then try again.");
        }
        catch (Anthropic5xxException ex)
        {
            LogApiFailure(ex, model);
            return GeneratorReply.Failed("Anthropic's API had a temporary problem. Try again in a few minutes.");
        }
        catch (AnthropicBadRequestException ex)
        {
            LogApiFailure(ex, model);
            return GeneratorReply.Failed($"Anthropic refused the request: {ex.Message}");
        }
        catch (AnthropicApiException ex)
        {
            LogApiFailure(ex, model);
            return GeneratorReply.Failed($"The request to Anthropic failed: {ex.Message}");
        }
        catch (Exception ex) when (ex is AnthropicIOException or HttpRequestException or IOException or TimeoutException or OperationCanceledException)
        {
            // OperationCanceledException without our token cancelled is the HTTP client's own timeout. A connection
            // that drops while the reply streams in surfaces from the body as an HttpIOException, an IOException.
            LogApiFailure(ex, model);
            return GeneratorReply.Failed("Couldn't reach Anthropic's API (network error or timeout). Check the connection and try again.");
        }
        catch (Exception ex) when (ex is AnthropicException or System.Text.Json.JsonException)
        {
            // A response the SDK couldn't read, e.g. a stream that broke off mid-event.
            LogApiFailure(ex, model);
            return GeneratorReply.Failed($"Anthropic's response couldn't be read ({ex.GetType().Name}). Try again.");
        }
    }

    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }

    private async Task<GeneratorReply> DraftAsync(string model, GenerationRequest request, IReadOnlyList<RepairRound> repairs, CancellationToken cancellationToken)
    {
        // Append-only: the first request, then each earlier reply and the errors found in it.
        var messages = new List<BetaMessageParam> { new() { Role = Role.User, Content = GenerationPrompt.ForRequest(request) } };
        foreach (var repair in repairs)
        {
            messages.Add(new BetaMessageParam { Role = Role.Assistant, Content = string.IsNullOrWhiteSpace(repair.ReplyJson) ? "{}" : repair.ReplyJson });
            messages.Add(new BetaMessageParam { Role = Role.User, Content = GenerationPrompt.ForRepair(repair.Errors) });
        }

        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = Math.Clamp(_options.MaxTokens, 4_096, 128_000),
            System = new List<BetaTextBlockParam>
            {
                new() { Text = GenerationPrompt.SystemFor(request.Profile), CacheControl = new BetaCacheControlEphemeral() },
            },
            Messages = messages,
            OutputConfig = new BetaOutputConfig { Format = new BetaJsonOutputFormat { Schema = GenerationPrompt.Schema(request.Profile) } },
        };

        // A policy decline is re-served by a fallback model in the same call, where the model supports it.
        if (FallbackModels.Contains(model))
        {
            parameters = parameters with { Betas = [FallbackBeta], Fallbacks = new Default() };
        }

        var text = new StringBuilder();
        string? stopReason = null;
        string? refusal = null;
        await foreach (var streamEvent in _client.Value.Beta.Messages.CreateStreaming(parameters, cancellationToken))
        {
            if (streamEvent.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var chunk))
            {
                text.Append(chunk.Text);
            }
            else if (streamEvent.TryPickDelta(out var messageDelta))
            {
                stopReason = messageDelta.Delta.StopReason?.Raw();
                if (messageDelta.Delta.StopDetails is { } details)
                {
                    refusal = details.Explanation;
                }
            }
        }

        var reply = text.ToString();
        LogReply(model, stopReason ?? "unknown", reply.Length, repairs.Count);
        switch (stopReason)
        {
            case "refusal":
                return GeneratorReply.Failed("Claude declined to write this problem" + (string.IsNullOrWhiteSpace(refusal) ? "." : $": {refusal}"));
            case "max_tokens":
                return GeneratorReply.Malformed(reply, "The reply was cut off before the draft was complete. Write a more concise draft: shorter statement, hints and solutions.");
        }

        var (draft, error) = DraftJson.Parse(reply);
        return draft is null ? GeneratorReply.Malformed(reply, error!) : GeneratorReply.Drafted(draft, reply);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Problem generation with {Model} failed")]
    private partial void LogApiFailure(Exception exception, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "Claude ({Model}) replied: stop reason {StopReason}, {Length} characters, after {Repairs} repair(s)")]
    private partial void LogReply(string model, string stopReason, int length, int repairs);
}
