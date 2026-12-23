using Microsoft.Extensions.Configuration;

namespace UniversalAIWorkbench.Infrastructure;

internal static class ProviderSetting
{
    /// <summary>
    /// Reads a provider choice, failing at startup when the name is not one of the options.
    ///
    /// Fails rather than falling back, which is the opposite of what Research:Provider does, and
    /// deliberately so. An unrecognised search provider means no web search, which is a visible
    /// absence. An unrecognised vector store would mean silently using an empty local one - and
    /// what an operator sees then is retrieval that finds nothing, which reads as poor RAG rather
    /// than as a typo in a settings file.
    ///
    /// The default binder already throws here. This exists for the message: it names the key, the
    /// value, and the options, because an error that does not say what was allowed sends someone
    /// to the source to find out.
    /// </summary>
    public static TProvider Read<TProvider>(
        IConfiguration configuration, string key, TProvider fallback)
        where TProvider : struct, Enum
    {
        var raw = configuration[key];

        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (Enum.TryParse<TProvider>(raw, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        throw new InvalidOperationException(
            $"'{raw}' is not a valid value for {key}. Valid values are: "
            + string.Join(", ", Enum.GetNames<TProvider>()) + ".");
    }
}
