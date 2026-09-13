using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

public sealed record IncidentView(
    string IncidentCode,
    string Title,
    string Description,
    string Severity,
    string Status,
    string? Component,
    string? CustomerName,
    DateTimeOffset DetectedAt,
    DateTimeOffset? ResolvedAt,
    string? RootCause,
    string? Resolution);

public interface IIncidentReadStore
{
    Task<IReadOnlyList<IncidentView>> SearchAsync(
        string tenantId,
        string? customerCode,
        string? customerName,
        string? component,
        DateTimeOffset? since,
        int limit,
        CancellationToken cancellationToken);
}

public sealed class SearchIncidentsArguments
{
    /// <summary>
    /// Optional customer code filter, e.g. CUST-1001.
    ///
    /// Kept strictly formatted, with <see cref="CustomerName"/> as the separate free-text field.
    /// A model working from "why did Acme Industrial fail?" has the name, not the code, and
    /// conflating the two either rejects a reasonable request or loosens a validated identifier
    /// into free text. Two fields lets the identifier stay strict and still answer the question.
    /// </summary>
    [StringLength(64)]
    [RegularExpression(
        @"^[A-Za-z0-9\-_]*$",
        ErrorMessage = "customerCode must be a code such as CUST-1001. To search by company name, use customerName instead.")]
    public string? CustomerCode { get; set; }

    /// <summary>Optional customer name fragment, e.g. "Acme". Matched case-insensitively.</summary>
    [StringLength(256)]
    public string? CustomerName { get; set; }

    /// <summary>Optional component filter, e.g. auth-service.</summary>
    [StringLength(128)]
    [RegularExpression(@"^[A-Za-z0-9\-_. ]*$")]
    public string? Component { get; set; }

    /// <summary>
    /// How far back to look, in **calendar days**, counted from the start of today.
    ///
    /// Calendar days rather than rolling hours, because that is what the word means to the person
    /// asking. This was originally a rolling 24-hour window, and it silently lost answers: a user
    /// asking about "yesterday" produced <c>withinDays: 1</c>, while the incident had happened 33
    /// hours earlier - yesterday by the calendar, outside the window by the clock. The search
    /// returned nothing and the investigation concluded there had been no incident.
    ///
    /// A filter whose meaning differs from the word that produced it will keep costing answers,
    /// and the failure looks like an absence of data rather than a bug.
    ///
    /// Clamped server side regardless: an unbounded lookback over a large table is an easy way to
    /// turn one tool call into an expensive scan.
    /// </summary>
    [Range(1, 365)]
    public int WithinDays { get; set; } = 30;

    [Range(1, 25)]
    public int Limit { get; set; } = 10;
}

public sealed class SearchIncidents : Capability<SearchIncidentsArguments>
{
    private const int MaxLimit = 25;
    private const int MaxLookbackDays = 365;

    private readonly IIncidentReadStore _store;

    public SearchIncidents(IIncidentReadStore store) => _store = store;

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "search_incidents",
        Description =
            "Searches incident history. Filter by customer code (CUST-1001) if you have one, or by "
            + "customer name (Acme) if you only know the company, and optionally by component "
            + "(auth-service) and how many days back to look. Returns the most recent matches, "
            + "including recorded root cause and resolution where known.",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.IncidentRead,
        ExposeViaMcp = true,
        Timeout = TimeSpan.FromSeconds(15),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "customerCode": {
                  "type": "string",
                  "description": "Optional customer code, for example CUST-1001."
                },
                "customerName": {
                  "type": "string",
                  "description": "Optional customer company name or fragment, for example Acme. Use this when you know the name but not the code."
                },
                "component": {
                  "type": "string",
                  "description": "Optional component name, for example auth-service."
                },
                "withinDays": {
                  "type": "integer",
                  "description": "How many whole calendar days back to search, counted from the start of today, so 1 covers yesterday and today. Defaults to 30. Prefer a generous value: a missed incident changes the conclusion, an extra one does not.",
                  "minimum": 1,
                  "maximum": 365
                },
                "limit": {
                  "type": "integer",
                  "description": "Maximum incidents to return (1-25). Defaults to 10.",
                  "minimum": 1,
                  "maximum": 25
                }
              },
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        SearchIncidentsArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(arguments.Limit, 1, MaxLimit);
        var withinDays = Math.Clamp(arguments.WithinDays, 1, MaxLookbackDays);

        // Counted back in whole calendar days from the start of today, so withinDays: 1 covers all
        // of yesterday and today - which is what someone asking about "yesterday" means.
        //
        // A rolling 24-hour window loses real answers: an incident 33 hours old is yesterday by
        // the calendar but outside the window by the clock, so the search returns nothing and the
        // caller concludes there was no incident. That failure is invisible, because it looks like
        // an absence of data rather than a filter that did not mean what the asker meant.
        //
        // Erring generous is deliberate. An extra incident in the results is noise the reader
        // discards; a missing one silently changes the conclusion.
        var since = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddDays(-withinDays);

        var incidents = await _store
            .SearchAsync(
                caller.TenantId,
                NullIfBlank(arguments.CustomerCode),
                NullIfBlank(arguments.CustomerName),
                NullIfBlank(arguments.Component),
                since,
                limit,
                cancellationToken)
            .ConfigureAwait(false);

        // An empty result is reported as a fact, not as a failure: "no incidents in this window"
        // is a genuine and useful finding during an investigation.
        return new CapabilityOutput(
            incidents,
            incidents.Count == 0
                ? $"No incidents found since {since:yyyy-MM-dd} ({withinDays} calendar day(s) back)."
                : $"Found {incidents.Count} incident(s) since {since:yyyy-MM-dd}.");
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
