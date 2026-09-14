using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace UniversalAIWorkbench.AIEvaluationTests;

/// <summary>
/// Capability contract evaluation: does a tool return the right thing for the arguments a model
/// would plausibly choose?
///
/// This tier involves **no model at all**, which is the point. The bug that motivated it -
/// <c>withinDays: 1</c> meaning a rolling 24-hour window while the asker meant yesterday - is a
/// property of the tool, not of the model. Testing it through a chat completion would take a
/// minute per case, be flaky, and obscure where the fault lay.
///
/// The split is the design: this tier answers "is the tool correct", the pipeline tier answers
/// "does the model use it correctly", and only the second one needs to be slow.
///
/// Calls go over MCP because that is a real transport into the same capability invoker, so the
/// authorization and validation path under test is the deployed one.
/// </summary>
[Trait("Category", "Evaluation")]
public sealed class CapabilityContractEvals : IAsyncLifetime
{
    private HttpClient _http = null!;
    private string _token = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _http = new HttpClient
        {
            BaseAddress = WorkbenchClient.DefaultAddress,
            Timeout = TimeSpan.FromSeconds(60)
        };

        try
        {
            // Liveness, not readiness, and deliberately so. Readiness gates on the model runtime,
            // but this tier calls no model - gating it on one would make a model-free suite
            // unrunnable in CI without a multi-gigabyte download, for a dependency it never uses.
            //
            // What these tests actually need is the API process and its database, and the token
            // request below proves both: it will not succeed if the API is not serving.
            using var health = await _http.GetAsync("/health/live");
            _available = health.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _available = false;
            return;
        }

        if (!_available)
        {
            return;
        }

        using var response = await _http.PostAsJsonAsync(
            "/api/dev/token",
            new { tenantId = "acme", userId = "eval", roles = new[] { "Admin" } });

        var body = await response.Content.ReadAsStringAsync();
        _token = JsonDocument.Parse(body).RootElement.GetProperty("accessToken").GetString()!;
    }

    public Task DisposeAsync()
    {
        _http.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>
    /// REGRESSION. "Orders not yet delivered" must not include a delivered order.
    ///
    /// The original failure: asked to list undelivered orders, the assistant returned ORD-1002
    /// (Shipped) and ORD-1001 (Delivered). There was no capability that could filter orders by
    /// status at all - the only list tool needed a customer code - so the model probed order codes
    /// it had seen and described whatever came back, including one that contradicted the question.
    ///
    /// The filter now lives in SQL. This asserts the contract that makes that true: the tool
    /// returns only rows matching the filter, so nothing has to be excluded afterwards.
    /// </summary>
    [SkippableFact]
    public async Task SearchOrders_Outstanding_ExcludesDeliveredAndCancelledOrders()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        var result = await CallToolAsync("search_orders", new { fulfilment = "outstanding" });

        // Shipped and Processing are outstanding: somebody is still waiting for them.
        result.Should().Contain("ORD-1002", because: "a shipped order has not been delivered");
        result.Should().Contain("ORD-1003", because: "an order still processing has not been delivered");

        // The three that must not appear, and why each one is wrong.
        result.Should().NotContain("ORD-1001", because: "it is delivered, which is what was excluded");
        result.Should().NotContain("ORD-1005", because: "a cancelled order is not awaiting delivery");
        result.Should().NotContain("ORD-1004", because: "a failed order is not awaiting delivery");
    }

    /// <summary>
    /// The mirror of the above. A filter that returns everything would pass the test before this
    /// one, so the opposite question has to narrow in the opposite direction.
    /// </summary>
    [SkippableFact]
    public async Task SearchOrders_Delivered_ReturnsOnlyDeliveredOrders()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        var result = await CallToolAsync("search_orders", new { fulfilment = "delivered" });

        result.Should().Contain("ORD-1001");
        result.Should().NotContain("ORD-1002", because: "shipped is not delivered");
        result.Should().NotContain("ORD-1003", because: "processing is not delivered");
    }

    /// <summary>
    /// Tenant isolation on a listing capability, which is where it matters most: a search with no
    /// identifier in it returns whatever the filter matches, so the tenant boundary is the only
    /// thing keeping another organisation's orders out.
    /// </summary>
    [SkippableFact]
    public async Task SearchOrders_NeverReturnsAnotherTenantsOrders()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        var result = await CallToolAsync("search_orders", new { fulfilment = "all", limit = 50 });

        result.Should().NotContain(
            "ORD-2001",
            because: "it belongs to contoso, and this caller is signed in to acme");
    }

    /// <summary>
    /// An unrecognised filter is refused with the valid values named, so a model can correct
    /// itself. Binding silently to whatever happens to be zero would answer a different question
    /// from the one asked, which is the failure this capability exists to prevent.
    /// </summary>
    [SkippableFact]
    public async Task SearchOrders_RejectsAnUnknownFilterAndNamesTheValidOnes()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        var result = await CallToolAsync("search_orders", new { fulfilment = "pending-ish" });

        result.Should().Contain("outstanding");
        result.Should().Contain("delivered");
    }

    /// <summary>
    /// REGRESSION. An incident from yesterday must be found by the window a person means when
    /// they say "yesterday".
    ///
    /// The original failure: the tool call succeeded and returned an empty set, so an assertion
    /// that merely checked the tool ran would have passed while the investigation concluded there
    /// had been no incident.
    /// </summary>
    [SkippableFact]
    public async Task SearchIncidents_WithinOneDay_FindsAnIncidentFromYesterday()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        // Seeded at midday yesterday, computed from the clock rather than fixed at "28 hours ago".
        //
        // The fixed version was flaky and CI caught it: withinDays counts back in whole calendar
        // days from the start of today UTC, so 28 hours ago is yesterday only when it is already
        // past 04:00 UTC. A run at 00:48 UTC put the incident two calendar days back, the search
        // correctly excluded it, and the test failed on behaviour that was right.
        //
        // Midday has twelve hours of margin on either side, so no rounding or run time can push
        // the seeded incident out of yesterday.
        var yesterdayMidday = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero)
            .AddDays(-1)
            .AddHours(12);

        var hoursAgo = (int)Math.Round((DateTimeOffset.UtcNow - yesterdayMidday).TotalHours);

        await SeedIncidentAtAsync(hoursAgo);

        var result = await CallToolAsync("search_incidents", new { customerName = "Acme", withinDays = 1 });

        result.Should().Contain(
            "INC-2001",
            because: "an incident from yesterday by the calendar is what withinDays: 1 must cover");
    }

    [SkippableFact]
    public async Task SearchIncidents_AcceptsACustomerNameWhenNoCodeIsKnown()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        // A model working from "why did Acme Industrial fail?" has the company name, not a code.
        // Requiring a code here would reject a reasonable request.
        var result = await CallToolAsync("search_incidents", new { customerName = "Acme", withinDays = 365 });

        result.Should().Contain("INC-2001");
    }

    [SkippableFact]
    public async Task SearchIncidents_RejectsACompanyNameInTheCodeField()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        // The identifier field stays strictly validated. The error must point at the right field,
        // because an unhelpful message is what makes a model retry the same mistake.
        var result = await CallToolAsync("search_incidents", new { customerCode = "Acme Industrial" });

        result.Should().Contain("customerName");
    }

    [SkippableFact]
    public async Task GetOrderStatus_ReturnsTheShipmentDetailForADeliveredOrder()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        var result = await CallToolAsync("get_order_status", new { orderCode = "ORD-1001" });

        result.Should().Contain("Delivered");
        result.Should().Contain("DHL-4411900237");
    }

    [SkippableFact]
    public async Task GetOrderStatus_OmitsADeliveryEstimateWhenNothingHasShipped()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        // Pinned first. This case originally read ORD-1003 as seeded, and started failing when an
        // approval demo cancelled that order - the code had not changed, the world had. An
        // evaluation that depends on ambient state is not repeatable, so each case sets up what
        // it relies on.
        await SetOrderStatusAsync("ORD-1003", "Processing");

        // An order that has not shipped must report no delivery estimate. A fabricated date is
        // the thing a customer will plan around.
        var result = await CallToolAsync("get_order_status", new { orderCode = "ORD-1003" });

        result.Should().Contain("Processing");
        result.Should().Contain("\"estimatedDeliveryAt\":null");
    }

    [SkippableFact]
    public async Task GetOrderStatus_RefusesAnInjectedOrderCode()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        var result = await CallToolAsync("get_order_status", new { orderCode = "ORD-1001'; DROP TABLE Orders; --" });

        result.Should().Contain("orderCode");
        result.Should().NotContain("Delivered");
    }

    [SkippableFact]
    public async Task CancelOrder_IsNotReachableOverMcp()
    {
        Skip.IfNot(_available, "The workbench is not running.");

        // A destructive action is far easier to trigger accidentally through a machine-to-machine
        // integration than through the approval UI, so it is not exposed on this surface at all.
        var result = await CallToolAsync("cancel_order", new { orderCode = "ORD-1002", reason = "eval" });

        result.Should().Contain("No MCP tool named");
    }

    /// <summary>
    /// Calls a capability over MCP and returns the tool's own output, decoded.
    ///
    /// Decoding matters. The raw response is a server-sent event wrapping a JSON-RPC envelope
    /// wrapping a JSON string, so every quote in the payload arrives as <c>"</c>. Asserting
    /// against that raw text means assertions are really about transport encoding, and they break
    /// whenever the transport changes something cosmetic while the tool is still correct.
    /// </summary>
    private async Task<string> CallToolAsync(string tool, object arguments)
    {
        var payload = new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "tools/call",
            @params = new { name = tool, arguments }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(payload)
        };

        request.Headers.Authorization = new("Bearer", _token);
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");

        using var response = await _http.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();

        return ExtractToolText(raw);
    }

    private static string ExtractToolText(string sseResponse)
    {
        // Server-sent events prefix the payload with "data: ". Anything else is a framing line.
        var dataLine = sseResponse
            .Split('\n')
            .FirstOrDefault(line => line.StartsWith("data:", StringComparison.Ordinal));

        if (dataLine is null)
        {
            return sseResponse;
        }

        using var document = JsonDocument.Parse(dataLine["data:".Length..].Trim());
        var root = document.RootElement;

        // A protocol-level error carries no result, so the error text is what the caller wants.
        if (root.TryGetProperty("error", out var error))
        {
            return error.ToString();
        }

        if (!root.TryGetProperty("result", out var result)
            || !result.TryGetProperty("content", out var content))
        {
            return root.ToString();
        }

        return string.Join(
            "\n",
            content.EnumerateArray()
                .Where(block => block.TryGetProperty("text", out _))
                .Select(block => block.GetProperty("text").GetString()));
    }

    private async Task SetOrderStatusAsync(string code, string status)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/dev/seed/order-status?code={code}&status={status}");

        request.Headers.Authorization = new("Bearer", _token);

        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Moves the seeded incident to a known age.
    ///
    /// Seed data carries fixed timestamps, so it drifts out of every relative window as days pass
    /// and the suite would start failing for reasons unrelated to the code. Pinning the age makes
    /// the case mean the same thing whenever it runs.
    /// </summary>
    private async Task SeedIncidentAtAsync(int hoursAgo)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/dev/seed/incident-age?hoursAgo={hoursAgo}");

        request.Headers.Authorization = new("Bearer", _token);

        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }
}
