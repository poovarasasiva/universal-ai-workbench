using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

public sealed record CustomerView(
    string CustomerCode,
    string Name,
    string Email,
    string? Region,
    string Tier,
    bool IsActive,
    int OrderCount);

public interface ICustomerReadStore
{
    Task<CustomerView?> GetByCodeAsync(string tenantId, string customerCode, CancellationToken cancellationToken);

    Task<IReadOnlyList<CustomerView>> SearchAsync(
        string tenantId, string nameFragment, int limit, CancellationToken cancellationToken);
}

public sealed class GetCustomerArguments
{
    [Required]
    [StringLength(64, MinimumLength = 3)]
    [RegularExpression(@"^[A-Za-z0-9\-_]+$")]
    public string CustomerCode { get; set; } = string.Empty;
}

public sealed class GetCustomer : Capability<GetCustomerArguments>
{
    private readonly ICustomerReadStore _store;

    public GetCustomer(ICustomerReadStore store) => _store = store;

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "get_customer",
        Description = "Gets a customer profile by customer code (for example CUST-1001).",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.CustomerRead,
        ExposeViaMcp = true,
        Timeout = TimeSpan.FromSeconds(10),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "customerCode": {
                  "type": "string",
                  "description": "The customer code, for example CUST-1001."
                }
              },
              "required": ["customerCode"],
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        GetCustomerArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var customer = await _store
            .GetByCodeAsync(caller.TenantId, arguments.CustomerCode, cancellationToken)
            .ConfigureAwait(false);

        return customer is null
            ? Error.NotFound("customer.not_found", $"No customer with code '{arguments.CustomerCode}' was found.")
            : new CapabilityOutput(customer, $"Customer {customer.CustomerCode} ({customer.Name}).");
    }
}

public sealed class SearchCustomersArguments
{
    /// <summary>
    /// Free text matched against the customer name. Length-bounded because an unbounded search term
    /// is a cheap way to force expensive scans.
    /// </summary>
    [Required]
    [StringLength(128, MinimumLength = 2)]
    public string Query { get; set; } = string.Empty;

    [Range(1, 25)]
    public int Limit { get; set; } = 10;
}

public sealed class SearchCustomers : Capability<SearchCustomersArguments>
{
    private const int MaxLimit = 25;

    private readonly ICustomerReadStore _store;

    public SearchCustomers(ICustomerReadStore store) => _store = store;

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "search_customers",
        Description = "Finds customers whose name contains the given text. Returns at most 25 matches.",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.CustomerRead,
        ExposeViaMcp = true,
        Timeout = TimeSpan.FromSeconds(15),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "query": {
                  "type": "string",
                  "description": "Text to match against the customer name, for example Acme."
                },
                "limit": {
                  "type": "integer",
                  "description": "Maximum results to return (1-25). Defaults to 10.",
                  "minimum": 1,
                  "maximum": 25
                }
              },
              "required": ["query"],
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        SearchCustomersArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(arguments.Limit, 1, MaxLimit);

        var matches = await _store
            .SearchAsync(caller.TenantId, arguments.Query, limit, cancellationToken)
            .ConfigureAwait(false);

        return new CapabilityOutput(matches, $"Found {matches.Count} customer(s) matching '{arguments.Query}'.");
    }
}
