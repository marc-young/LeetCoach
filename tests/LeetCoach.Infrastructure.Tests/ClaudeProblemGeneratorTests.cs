using System.Net;
using System.Text;
using System.Text.Json;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Generation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The Claude client against a fake HTTP endpoint: what it sends, and how it reads streamed replies and API errors.
/// The real API is never called (spec §9).
/// </summary>
public sealed class ClaudeProblemGeneratorTests
{
    private static readonly string[] PatternSlugs = ["sliding-window"];

    private static readonly string[] LinqPatternSlugs = ["linq-filtering-projection"];

    private static readonly string[] SqlPatternSlugs = ["sql-filtering-null-logic"];

    private static readonly string[] HintsText = ["Look at the members nobody referred.", "NULL compares as unknown.", "Add IS NULL."];

    private static readonly Pattern Window = new() { Id = 2, Slug = "sliding-window", Name = "Sliding window", Description = "Grow and shrink a range." };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GenerationRequest Request => new(
        Window, Difficulty.Medium, "Make it about trains", ["Too easy."], [new Pattern { Id = 3, Slug = "two-pointers", Name = "Two pointers" }], ["Quiet Stretch"]);

    [Fact]
    public async Task Without_a_key_it_is_unavailable_and_sends_nothing()
    {
        var handler = new FakeAnthropic();
        using var generator = Generator(handler, apiKey: null);

        var reply = await generator.GenerateAsync(Request, [], Token);

        Assert.NotNull(generator.UnavailableReason);
        Assert.Contains("user-secrets", generator.UnavailableReason, StringComparison.Ordinal);
        Assert.False(reply.CanRepair);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task It_streams_a_structured_draft_from_the_configured_model()
    {
        var handler = new FakeAnthropic { Body = Stream(DraftJsonText(), "end_turn") };
        using var generator = Generator(handler, model: "claude-sonnet-5-5");

        var reply = await generator.GenerateAsync(Request, [], Token);

        Assert.True(reply.Draft is not null, reply.Error);
        Assert.Equal("Steady Signal", reply.Draft.Title);
        Assert.Equal("[[1,1,2]]", reply.Draft.VisibleTestCases[0].Input);
        Assert.Equal("LongestRun", reply.Draft.Signature!.MethodName);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("test-key", sent.ApiKey);
        using var body = JsonDocument.Parse(sent.Body);
        var root = body.RootElement;
        Assert.Equal("claude-sonnet-5-5", root.GetProperty("model").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.Equal("json_schema", root.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.Equal("ephemeral", root.GetProperty("system")[0].GetProperty("cache_control").GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("thinking", out _), "Thinking is left to the model's adaptive default.");
        var prompt = root.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("**Sliding window**", prompt, StringComparison.Ordinal);
        Assert.Contains("> Make it about trains", prompt, StringComparison.Ordinal);
        Assert.Contains("> Too easy.", prompt, StringComparison.Ordinal);
        Assert.Contains("- Quiet Stretch", prompt, StringComparison.Ordinal);
        Assert.Contains("`two-pointers`", prompt, StringComparison.Ordinal);

        // Refusal fallbacks are on for a model that supports them.
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.Contains("server-side-fallback-2026-07-01", sent.Betas, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_without_fallback_support_is_called_without_them()
    {
        var handler = new FakeAnthropic { Body = Stream(DraftJsonText(), "end_turn") };
        using var generator = Generator(handler, model: "claude-haiku-4-5");

        await generator.GenerateAsync(Request, [], Token);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.False(body.RootElement.TryGetProperty("fallbacks", out _));
    }

    [Fact]
    public async Task A_repair_resends_the_conversation_with_the_errors_appended()
    {
        var handler = new FakeAnthropic { Body = Stream(DraftJsonText(), "end_turn") };
        using var generator = Generator(handler);

        await generator.GenerateAsync(Request, [new RepairRound("{\"title\":\"First\"}", ["Visible test case 1: wrong."]), new RepairRound("{\"title\":\"Second\"}", ["`hints` is empty."])], Token);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var messages = body.RootElement.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(["user", "assistant", "user", "assistant", "user"], messages.Select(m => m.GetProperty("role").GetString()));
        Assert.Equal("{\"title\":\"First\"}", messages[1].GetProperty("content").GetString());
        Assert.Contains("- Visible test case 1: wrong.", messages[2].GetProperty("content").GetString(), StringComparison.Ordinal);
        Assert.Contains("- `hints` is empty.", messages[4].GetProperty("content").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_is_a_failure_and_a_cut_off_reply_can_be_repaired()
    {
        using var refusing = Generator(new FakeAnthropic { Body = Stream("", "refusal") });
        using var truncating = Generator(new FakeAnthropic { Body = Stream("{\"title\": \"Ste", "max_tokens") });
        using var garbled = Generator(new FakeAnthropic { Body = Stream("not json at all", "end_turn") });

        var refusal = await refusing.GenerateAsync(Request, [], Token);
        var truncated = await truncating.GenerateAsync(Request, [], Token);
        var unreadable = await garbled.GenerateAsync(Request, [], Token);

        Assert.False(refusal.CanRepair);
        Assert.Contains("declined", refusal.Error, StringComparison.Ordinal);
        Assert.True(truncated.CanRepair);
        Assert.Contains("cut off", truncated.Error, StringComparison.Ordinal);
        Assert.Equal("{\"title\": \"Ste", truncated.ReplyJson);
        Assert.True(unreadable.CanRepair);
        Assert.Null(unreadable.Draft);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "rejected the API key")]
    [InlineData(HttpStatusCode.NotFound, "doesn't know the model")]
    [InlineData(HttpStatusCode.BadRequest, "refused the request")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate limit")]
    [InlineData(HttpStatusCode.InternalServerError, "temporary problem")]
    public async Task Api_errors_become_messages_not_exceptions(HttpStatusCode status, string message)
    {
        var handler = new FakeAnthropic
        {
            Status = status,
            Body = """{"type":"error","error":{"type":"some_error","message":"nope"}}""",
            ContentType = "application/json",
        };
        using var generator = Generator(handler);

        var reply = await generator.GenerateAsync(Request, [], Token);

        Assert.False(reply.CanRepair);
        Assert.Contains(message, reply.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_network_failure_becomes_a_message()
    {
        using var generator = Generator(new FakeAnthropic { Throw = new HttpRequestException("connection refused") });

        var reply = await generator.GenerateAsync(Request, [], Token);

        Assert.False(reply.CanRepair);
        Assert.Contains("Couldn't reach", reply.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_cut_off_mid_stream_becomes_a_message()
    {
        // A connection that drops part-way through the streamed reply surfaces from the response body as an
        // HttpIOException, which is an IOException rather than an HttpRequestException.
        var body = Stream(DraftJsonText(), "end_turn");
        using var generator = Generator(new FakeAnthropic { Body = body, CutOffAfter = Encoding.UTF8.GetByteCount(body) / 2 });

        var reply = await generator.GenerateAsync(Request, [], Token);

        Assert.False(reply.CanRepair);
        Assert.Contains("Couldn't reach", reply.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_stops_the_request()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var generator = Generator(new FakeAnthropic { Body = Stream(DraftJsonText(), "end_turn") });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.GenerateAsync(Request, [], cancelled.Token));
    }

    [Fact]
    public void The_schema_is_strict_and_lists_every_field()
    {
        var schema = GenerationPrompt.Schema(VerificationProfile.Algorithmic);

        Assert.False(schema["additionalProperties"].GetBoolean());
        var required = schema["required"].EnumerateArray().Select(e => e.GetString()!).ToHashSet();
        var properties = schema["properties"].EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Equal(properties, required);
        Assert.Contains("bruteForceSolution", required);
    }

    [Fact]
    public void The_fluency_schema_is_strict_and_trades_large_cases_for_rules_and_a_plain_solution()
    {
        var schema = GenerationPrompt.Schema(VerificationProfile.Fluency);

        Assert.False(schema["additionalProperties"].GetBoolean());
        var required = schema["required"].EnumerateArray().Select(e => e.GetString()!).ToHashSet();
        var properties = schema["properties"].EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Equal(properties, required);
        Assert.Contains("answerRules", required);
        Assert.Contains("plainSolution", required);
        Assert.Contains("providedTypes", required);
        Assert.DoesNotContain("largeTestCaseGenerators", required);
        Assert.DoesNotContain("bruteForceSolution", required);
        Assert.DoesNotContain("similarLeetCodeUrl", required);

        // The rule names offered are exactly the ones the judge knows (spec §12.6).
        var offered = schema["properties"].GetProperty("answerRules").GetProperty("items").GetProperty("enum").EnumerateArray().Select(e => e.GetString());
        Assert.Equal(AnswerRuleCatalog.All.Select(r => r.Rule.ToString()), offered);
    }

    [Fact]
    public async Task A_linq_request_sends_the_fluency_prompt_and_schema_and_reads_the_fluency_fields()
    {
        var handler = new FakeAnthropic { Body = Stream(FluencyDraftJsonText(), "end_turn") };
        using var generator = Generator(handler);
        var linq = new ProblemSet { Id = 2, Slug = "linq", Name = "LINQ", Verification = VerificationProfile.Fluency };
        var filtering = new Pattern { Id = 20, Slug = "linq-filtering-projection", Name = "Filtering and projection", ProblemSetId = 2 };

        var reply = await generator.GenerateAsync(new GenerationRequest(filtering, Difficulty.Easy, null, [], [], [], linq), [], Token);

        Assert.True(reply.Draft is not null, reply.Error);
        Assert.Equal("public record Loan(string Member, string Title, int DaysOut);", reply.Draft.ProvidedTypes);
        Assert.Equal(["NoLoops"], reply.Draft.AnswerRules);
        Assert.Equal(Drafts.OverduePlain, reply.Draft.PlainSolution);
        Assert.Contains("\"maxPasses\":1", reply.Draft.VisibleTestCases[1].Input, StringComparison.Ordinal);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var root = body.RootElement;
        Assert.Equal(GenerationPrompt.FluencySystem, root.GetProperty("system")[0].GetProperty("text").GetString());
        var properties = root.GetProperty("output_config").GetProperty("format").GetProperty("schema").GetProperty("properties");
        Assert.True(properties.TryGetProperty("plainSolution", out _));
        Assert.False(properties.TryGetProperty("bruteForceSolution", out _));
        Assert.Contains("problem for the LINQ pattern **Filtering and projection**", root.GetProperty("messages")[0].GetProperty("content").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_algorithms_request_still_sends_the_algorithmic_prompt()
    {
        var handler = new FakeAnthropic { Body = Stream(DraftJsonText(), "end_turn") };
        using var generator = Generator(handler);

        await generator.GenerateAsync(Request with { ProblemSet = ProblemSet.CreateAlgorithms() }, [], Token);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.Equal(GenerationPrompt.System, body.RootElement.GetProperty("system")[0].GetProperty("text").GetString());
        Assert.Contains("problem for the pattern **Sliding window**", body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_relational_schema_is_strict_and_has_no_signature_generators_or_rules()
    {
        var schema = GenerationPrompt.Schema(VerificationProfile.Relational);

        Assert.False(schema["additionalProperties"].GetBoolean());
        var required = schema["required"].EnumerateArray().Select(e => e.GetString()!).ToHashSet();
        var properties = schema["properties"].EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Equal(properties, required);
        foreach (var field in new[] { "schema", "alternativeSolution", "plausibleMistakes", "similarLeetCodeUrl", "comparison" })
        {
            Assert.Contains(field, required);
        }

        foreach (var field in new[] { "signature", "largeTestCaseGenerators", "bruteForceSolution", "plainSolution", "answerRules", "providedTypes", "checkerCode" })
        {
            Assert.DoesNotContain(field, required);
        }

        Assert.Equal(["Unordered", "Exact"], schema["properties"].GetProperty("comparison").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["query", "description"], schema["properties"].GetProperty("plausibleMistakes").GetProperty("items").GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_sql_request_sends_the_relational_prompt_and_schema_and_reads_the_relational_fields()
    {
        var handler = new FakeAnthropic { Body = Stream(RelationalDraftJsonText(), "end_turn") };
        using var generator = Generator(handler);
        var sql = new ProblemSet { Id = 3, Slug = "sql", Name = "SQL", Verification = VerificationProfile.Relational };
        var nulls = new Pattern { Id = 30, Slug = "sql-filtering-null-logic", Name = "Filtering and NULL logic", ProblemSetId = 3 };

        var reply = await generator.GenerateAsync(new GenerationRequest(nulls, Difficulty.Easy, null, [], [], [], sql), [], Token);

        Assert.True(reply.Draft is not null, reply.Error);
        var draft = reply.Draft;
        Assert.Contains("CREATE TABLE Members", draft.Schema, StringComparison.Ordinal);
        Assert.Equal(ComparisonMode.Unordered, draft.Comparison);
        Assert.Contains("CASE WHEN", draft.AlternativeSolution, StringComparison.Ordinal);
        Assert.Equal(2, draft.PlausibleMistakes.Count);
        Assert.Equal("SELECT name FROM Members WHERE referred_by <> 2;", draft.PlausibleMistakes[0].Query);
        Assert.StartsWith("Comparing with <>", draft.PlausibleMistakes[0].Description, StringComparison.Ordinal);
        Assert.Null(draft.Signature);
        Assert.StartsWith("{\"Members\":", draft.VisibleTestCases[0].Input, StringComparison.Ordinal);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var root = body.RootElement;
        Assert.Equal(GenerationPrompt.RelationalSystem, root.GetProperty("system")[0].GetProperty("text").GetString());
        Assert.NotEqual(GenerationPrompt.FluencySystem, GenerationPrompt.RelationalSystem);
        var properties = root.GetProperty("output_config").GetProperty("format").GetProperty("schema").GetProperty("properties");
        Assert.True(properties.TryGetProperty("plausibleMistakes", out _));
        Assert.False(properties.TryGetProperty("signature", out _));
        Assert.Contains("problem for the SQL pattern **Filtering and NULL logic**", root.GetProperty("messages")[0].GetProperty("content").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_relational_reply_that_ignores_the_schema_becomes_empty_values_instead_of_throwing()
    {
        const string reply = """
            { "title": "T", "schema": null, "alternativeSolution": null,
              "plausibleMistakes": [ null, { "query": "SELECT 1;" }, { "description": "d" }, "not an object" ] }
            """;

        var (draft, error) = DraftJson.Parse(reply);

        Assert.Null(error);
        Assert.Null(draft!.Schema);
        Assert.Equal("", draft.AlternativeSolution);
        Assert.Equal([new PlausibleMistake("", ""), new PlausibleMistake("SELECT 1;", ""), new PlausibleMistake("", "d")], draft.PlausibleMistakes.Take(3));
        Assert.Equal(4, draft.PlausibleMistakes.Count);
    }

    [Fact]
    public void A_reply_without_the_relational_fields_has_none()
    {
        var (draft, error) = DraftJson.Parse("""{ "title": "T" }""");

        Assert.Null(error);
        Assert.Null(draft!.Schema);
        Assert.Empty(draft.PlausibleMistakes);
        Assert.Equal("", draft.AlternativeSolution);
    }

    [Fact]
    public void A_reply_with_values_instead_of_json_text_or_in_a_code_fence_still_parses()
    {
        const string reply = """
            ```json
            { "title": "T", "visibleTestCases": [ { "input": [[1, 2], 3], "expected": 3 } ], "hints": ["a", null], "patternSlugs": [null, "x"] }
            ```
            """;

        var (draft, error) = DraftJson.Parse(reply);

        Assert.Null(error);
        Assert.Equal("T", draft!.Title);
        Assert.Equal("[[1, 2], 3]", draft.VisibleTestCases[0].Input);
        Assert.Equal("3", draft.VisibleTestCases[0].Expected);
        Assert.Equal(["a", ""], draft.Hints);
        Assert.Equal(["x"], draft.PatternSlugs);
        Assert.Null(draft.Signature);
    }

    private static ClaudeProblemGenerator Generator(FakeAnthropic handler, string? apiKey = "test-key", string model = "claude-sonnet-5-5")
    {
        var settings = new FixedSettings(new Settings { AnthropicModel = model });
        var options = Options.Create(new GenerationOptions { ApiKey = apiKey, MaxRetries = 0 });
        return new ClaudeProblemGenerator(options, settings, NullLogger<ClaudeProblemGenerator>.Instance, new HttpClient(handler));
    }

    /// <summary>A server-sent event stream as the Messages API sends it, with the text split across deltas.</summary>
    private static string Stream(string text, string stopReason)
    {
        var events = new StringBuilder();
        void Event(string name, object data) =>
            events.Append("event: ").Append(name).Append('\n').Append("data: ").Append(JsonSerializer.Serialize(data)).Append("\n\n");

        Event("message_start", new
        {
            type = "message_start",
            message = new
            {
                id = "msg_test",
                type = "message",
                role = "assistant",
                model = "claude-sonnet-5-5",
                content = Array.Empty<object>(),
                stop_reason = (string?)null,
                stop_sequence = (string?)null,
                usage = new { input_tokens = 10, output_tokens = 1 },
            },
        });
        Event("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } });
        for (var i = 0; i < text.Length; i += 40)
        {
            Event("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = text.Substring(i, Math.Min(40, text.Length - i)) } });
        }

        Event("content_block_stop", new { type = "content_block_stop", index = 0 });
        Event("message_delta", new { type = "message_delta", delta = new { stop_reason = stopReason, stop_sequence = (string?)null }, usage = new { output_tokens = 20 } });
        Event("message_stop", new { type = "message_stop" });
        return events.ToString();
    }

    private static string DraftJsonText()
    {
        var draft = Drafts.LongestRun();
        return JsonSerializer.Serialize(new
        {
            title = draft.Title,
            slug = draft.Slug,
            difficulty = "Medium",
            expectedMinutes = 20,
            statementMarkdown = draft.StatementMarkdown,
            signature = new { methodName = "LongestRun", returnType = "int", parameters = new[] { new { name = "values", type = "int[]" } }, outputParameterIndex = (int?)null },
            comparison = "Exact",
            checkerCode = (string?)null,
            visibleTestCases = draft.VisibleTestCases.Select(c => new { input = c.Input, expected = c.Expected }),
            hiddenTestCases = draft.HiddenTestCases.Select(c => new { input = c.Input, expected = c.Expected }),
            largeTestCaseGenerators = draft.LargeTestCaseGenerators,
            hints = draft.Hints,
            referenceSolution = draft.ReferenceSolution,
            bruteForceSolution = draft.BruteForceSolution,
            similarLeetCodeUrl = draft.SimilarLeetCodeUrl,
            patternSlugs = PatternSlugs,
        });
    }

    /// <summary>A Relational reply whose test case inputs are JSON objects, written as values rather than text (spec §13.4).</summary>
    private static string RelationalDraftJsonText() => JsonSerializer.Serialize(new
    {
        title = "Not Referred",
        slug = "not-referred",
        difficulty = "Easy",
        expectedMinutes = 8,
        statementMarkdown = "Return the `name` of every member not referred by member 2.",
        schema = "CREATE TABLE Members (id int PRIMARY KEY, name nvarchar(40) NOT NULL, referred_by int NULL REFERENCES Members(id));",
        comparison = "Unordered",
        visibleTestCases = new[]
        {
            new { input = """{"Members":[{"id":1,"name":"Ana","referred_by":null},{"id":2,"name":"Ben","referred_by":1}]}""", expected = """[{"name":"Ana"}]""" },
        },
        hiddenTestCases = new[] { new { input = """{"Members":[]}""", expected = "[]" } },
        hints = HintsText,
        referenceSolution = "SELECT name FROM Members WHERE referred_by <> 2 OR referred_by IS NULL;",
        alternativeSolution = "SELECT name FROM Members WHERE CASE WHEN referred_by = 2 THEN 1 ELSE 0 END = 0;",
        plausibleMistakes = new[]
        {
            new { query = "SELECT name FROM Members WHERE referred_by <> 2;", description = "Comparing with <> drops members with no referrer." },
            new { query = "SELECT name FROM Members WHERE id <> 2;", description = "Tests the member's own id." },
        },
        similarLeetCodeUrl = "https://leetcode.com/problems/find-customer-referee/",
        patternSlugs = SqlPatternSlugs,
    });

    private static string FluencyDraftJsonText()
    {
        var draft = Drafts.OverdueLoans();
        return JsonSerializer.Serialize(new
        {
            title = draft.Title,
            slug = draft.Slug,
            difficulty = "Easy",
            expectedMinutes = 5,
            statementMarkdown = draft.StatementMarkdown,
            providedTypes = draft.ProvidedTypes,
            signature = new
            {
                methodName = "Overdue",
                returnType = "IEnumerable<string>",
                parameters = new[] { new { name = "loans", type = "IEnumerable<Loan>" }, new { name = "limit", type = "int" } },
                outputParameterIndex = (int?)null,
            },
            comparison = "Exact",
            checkerCode = (string?)null,
            answerRules = draft.AnswerRules,
            visibleTestCases = draft.VisibleTestCases.Select(c => new { input = c.Input, expected = c.Expected }),
            hiddenTestCases = draft.HiddenTestCases.Select(c => new { input = c.Input, expected = c.Expected }),
            hints = draft.Hints,
            referenceSolution = draft.ReferenceSolution,
            plainSolution = draft.PlainSolution,
            patternSlugs = LinqPatternSlugs,
        });
    }

    private sealed class FixedSettings(Settings settings) : ISettingsStore
    {
        public Task<Settings> GetAsync(CancellationToken cancellationToken) => Task.FromResult(settings.Copy());

        public Task SaveAsync(Settings changed, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record SentRequest(string Body, string? ApiKey, string Betas);

    private sealed class FakeAnthropic : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public string Body { get; init; } = "";

        public string ContentType { get; init; } = "text/event-stream";

        public Exception? Throw { get; init; }

        /// <summary>When set, the response body breaks off after this many bytes, as a dropped connection does.</summary>
        public int? CutOffAfter { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new SentRequest(
                body,
                request.Headers.TryGetValues("x-api-key", out var keys) ? keys.FirstOrDefault() : null,
                request.Headers.TryGetValues("anthropic-beta", out var betas) ? string.Join(",", betas) : ""));
            if (Throw is not null)
            {
                throw Throw;
            }

            if (CutOffAfter is { } cutOff)
            {
                var content = new StreamContent(new CutOffStream(Encoding.UTF8.GetBytes(Body), cutOff));
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(ContentType) { CharSet = "utf-8" };
                return new HttpResponseMessage(Status) { Content = content };
            }

            return new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, ContentType) };
        }
    }

    /// <summary>Reads like a response body until <paramref name="cutOff"/> bytes, then fails as HttpClient does when the connection drops.</summary>
    private sealed class CutOffStream(byte[] bytes, int cutOff) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= cutOff)
            {
                throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely. (ResponseEnded)");
            }

            var read = Math.Min(count, Math.Min(cutOff, bytes.Length) - _position);
            Array.Copy(bytes, _position, buffer, offset, read);
            _position += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var chunk = new byte[buffer.Length];
            var read = Read(chunk, 0, chunk.Length);
            chunk.AsSpan(0, read).CopyTo(buffer.Span);
            return ValueTask.FromResult(read);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
