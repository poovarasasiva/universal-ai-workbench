using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.AI;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Research;
using Xunit;

namespace UniversalAIWorkbench.AIEvaluationTests;

/// <summary>
/// Checks that the local model runtime can actually compile each structured-output schema into a
/// constrained decoder.
///
/// This exists because the failure it catches is silent and expensive to diagnose. When Ollama
/// cannot build a grammar it answers "failed to parse grammar", the structured output service
/// falls back to asking for JSON in the prompt, and the workflow carries on - with constrained
/// decoding switched off and nothing saying so. The model is then free to emit a plausible
/// variation, and what finally surfaces is a validation error naming an entirely different field.
///
/// That is exactly how it presented. Every source read in a deep research run failed with
/// "keyFindings could not be converted to List&lt;string&gt;". keyFindings was fine; the schema had
/// been rejected because of a maxLength on a different property, and the model - now unconstrained
/// - had written keyFindings in a shape that would not deserialize.
///
/// The measured trigger, on ollama with qwen2.5:1.5b, is narrow and not something worth encoding
/// as a rule:
///
///     "maxLength": 1999   ACCEPTED
///     "maxLength": 2000   REJECTED
///     "maxLength": 2001   ACCEPTED
///     "maxLength": 6000   ACCEPTED
///
/// It survives an Ollama restart, so it is deterministic rather than cached state, and no theory
/// about grammar size explains 1999 and 2001 passing either side of it. Rather than guess at the
/// rule and write a unit test asserting the guess - which is what I tried first, and it encoded a
/// rule about minLength that turned out to be wrong - this asks the provider the only question
/// that matters: will you compile this?
///
/// A live test rather than a unit test, therefore. It needs the runtime that has the opinion.
/// </summary>
[Trait("Category", "Evaluation")]
public sealed class SchemaCompilationEvals : IAsyncLifetime
{
    private static readonly Uri OllamaAddress = new(
        Environment.GetEnvironmentVariable("OLLAMA_ENDPOINT") ?? "http://localhost:11434");

    private static readonly string Model =
        Environment.GetEnvironmentVariable("OLLAMA_MODEL") ?? "qwen2.5:1.5b";

    private HttpClient _http = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _http = new HttpClient { BaseAddress = OllamaAddress, Timeout = TimeSpan.FromMinutes(2) };

        try
        {
            using var response = await _http.GetAsync("/api/tags");
            _available = response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            _available = false;
        }
    }

    public Task DisposeAsync()
    {
        _http.Dispose();
        return Task.CompletedTask;
    }

    public static TheoryData<string> StructuredContracts =>
    [
        nameof(IntentClassification),
        nameof(IncidentAnalysis),
        nameof(ValidationVerdict),
        nameof(ResearchPlan),
        nameof(SourceAssessment),
        nameof(ResearchSynthesis)
    ];

    [SkippableTheory]
    [MemberData(nameof(StructuredContracts))]
    public async Task TheProviderCompilesTheSchema(string contractName)
    {
        Skip.IfNot(_available, $"No model runtime at {OllamaAddress}.");

        var contract = ResolveContract(contractName);
        var schema = AIJsonUtilities.CreateJsonSchema(contract);

        // One token is enough. This asks whether the grammar compiles, not whether the model
        // answers well - a rejection happens before generation starts.
        using var response = await _http.PostAsJsonAsync("/api/chat", new
        {
            model = Model,
            stream = false,
            format = schema,
            options = new { num_predict = 1 },
            messages = new[] { new { role = "user", content = "hi" } }
        });

        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(
            "{0} must compile into a constrained decoder. If it does not, structured output for "
            + "this contract silently falls back to prompt-based JSON and the model is free to "
            + "emit a shape that fails validation elsewhere. Provider said: {1}",
            contractName,
            Summarise(body));
    }

    private static Type ResolveContract(string name) => name switch
    {
        nameof(IntentClassification) => typeof(IntentClassification),
        nameof(IncidentAnalysis) => typeof(IncidentAnalysis),
        nameof(ValidationVerdict) => typeof(ValidationVerdict),
        nameof(ResearchPlan) => typeof(ResearchPlan),
        nameof(SourceAssessment) => typeof(SourceAssessment),
        nameof(ResearchSynthesis) => typeof(ResearchSynthesis),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown contract.")
    };

    private static string Summarise(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            return document.RootElement.TryGetProperty("error", out var error)
                ? error.ToString()
                : body[..Math.Min(200, body.Length)];
        }
        catch (JsonException)
        {
            return body[..Math.Min(200, body.Length)];
        }
    }
}
