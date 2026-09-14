using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>Price of one model, per million tokens, in <see cref="PricingOptions.Currency"/>.</summary>
public sealed class ModelPrice
{
    [Range(0, 100_000)] public decimal InputPerMillion { get; set; }
    [Range(0, 100_000)] public decimal OutputPerMillion { get; set; }
}

/// <summary>
/// What a model call costs.
///
/// Tokens were counted from the start; money never was. Those are not the same number and cannot
/// be derived from each other without a price, because input and output tokens cost different
/// amounts and every model costs something different again.
///
/// Prices live in configuration rather than in code for the obvious reason - they change without
/// warning and not on our release schedule - and the local models are priced at zero, which is
/// true rather than a placeholder.
///
/// An unpriced model is reported as unpriced, never as free. Assuming zero for a model nobody has
/// priced would turn a missing configuration entry into a silent understatement of the bill, which
/// is the one direction a cost figure must never be wrong in.
/// </summary>
public sealed class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>ISO currency code, used only for reporting. No conversion is performed.</summary>
    [StringLength(3, MinimumLength = 3)]
    public string Currency { get; set; } = "USD";

    /// <summary>Model id to price. Keys are matched exactly, then case-insensitively.</summary>
    public IDictionary<string, ModelPrice> Models { get; set; } =
        new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The cost of a call, or null when the model has no price configured.
    ///
    /// Null is a real answer here and deliberately not zero: "this cost nothing" and "nobody has
    /// said what this costs" are different facts, and a dashboard that shows the second as the
    /// first is worse than one that shows nothing.
    /// </summary>
    public decimal? CostOf(string modelId, long inputTokens, long outputTokens)
    {
        if (!Models.TryGetValue(modelId, out var price))
        {
            return null;
        }

        return (inputTokens * price.InputPerMillion / 1_000_000m)
             + (outputTokens * price.OutputPerMillion / 1_000_000m);
    }
}
