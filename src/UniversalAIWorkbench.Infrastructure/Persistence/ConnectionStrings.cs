using System.Text;
using Npgsql;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Accepts the connection strings managed database providers actually hand out.
///
/// Every hosted PostgreSQL — Neon, Supabase, Render, Heroku, Railway — gives you a URI:
///
///     postgres://user:password@host/database?sslmode=require
///
/// Npgsql does not accept that. It wants key/value pairs. So deploying against a managed database
/// meant translating the URI by hand into the right keywords, getting SSL and the channel binding
/// right, and doing it again for every environment. That is a step nobody documents and everybody
/// gets wrong once, usually with a confusing error about authentication rather than about format.
///
/// The same applies to Redis, where Upstash and friends give a rediss:// URI and
/// StackExchange.Redis wants "host:port,password=...,ssl=True".
///
/// So both are accepted here. A native connection string is passed through untouched — this only
/// converts what is unambiguously a URI, and a value that is already in the provider's own format
/// is left exactly as it was.
/// </summary>
public static class ConnectionStrings
{
    /// <summary>
    /// Normalises a PostgreSQL connection string, converting a URI if it is one.
    ///
    /// SSL is required for any URI that names a remote host, whether or not the query string says
    /// so. A managed provider always wants TLS, and defaulting to plaintext because a parameter
    /// was missing would be a quiet downgrade rather than a loud failure.
    /// </summary>
    public static string Postgres(string value)
    {
        if (!IsUri(value, "postgres", "postgresql"))
        {
            return value;
        }

        var uri = new Uri(value);
        var userInfo = uri.UserInfo.Split(':', 2);

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
        };

        var sslSpecified = false;

        foreach (var (key, parameter) in Query(uri))
        {
            // Anything the provider put in the query string wins, so a deployment can still ask
            // for a specific pooling or timeout setting.
            builder[key] = parameter;

            if (key == "SSL Mode")
            {
                sslSpecified = true;
            }
        }

        // Tracked explicitly rather than asked of the builder. DbConnectionStringBuilder.ContainsKey
        // answers "is this a keyword I recognise", not "was it set" - so it returns true for
        // "SSL Mode" on an untouched builder, and this default would never have applied. A test
        // caught that; inspection did not.
        if (!sslSpecified && !IsLocal(uri.Host))
        {
            builder.SslMode = SslMode.Require;
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// Normalises a Redis connection string, converting a redis:// or rediss:// URI if it is one.
    ///
    /// rediss:// means TLS, which StackExchange.Redis expresses as ssl=True rather than in the
    /// scheme - the single most common reason a hosted Redis "refuses to connect" with a URI that
    /// looks perfectly correct.
    /// </summary>
    public static string Redis(string value)
    {
        if (!IsUri(value, "redis", "rediss"))
        {
            return value;
        }

        var uri = new Uri(value);
        var userInfo = uri.UserInfo.Split(':', 2);
        var port = uri.IsDefaultPort ? 6379 : uri.Port;

        var builder = new StringBuilder($"{uri.Host}:{port}");

        // The password is the second half of the user info; hosted Redis often supplies a user
        // name too, which StackExchange.Redis takes separately.
        if (userInfo.Length > 1 && userInfo[1].Length > 0)
        {
            builder.Append(",password=").Append(Uri.UnescapeDataString(userInfo[1]));
        }
        else if (userInfo.Length == 1 && userInfo[0].Length > 0)
        {
            builder.Append(",password=").Append(Uri.UnescapeDataString(userInfo[0]));
        }

        if (userInfo.Length > 1 && userInfo[0].Length > 0 && userInfo[0] != "default")
        {
            builder.Append(",user=").Append(Uri.UnescapeDataString(userInfo[0]));
        }

        if (uri.Scheme.Equals("rediss", StringComparison.OrdinalIgnoreCase))
        {
            builder.Append(",ssl=True");
        }

        return builder.ToString();
    }

    private static bool IsUri(string value, params string[] schemes)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The query string as key/value pairs, with the names a provider uses mapped onto Npgsql's.
    /// </summary>
    private static IEnumerable<(string Key, string Value)> Query(Uri uri)
    {
        if (uri.Query.Length <= 1)
        {
            yield break;
        }

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);

            if (parts.Length != 2)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(parts[0]);
            var value = Uri.UnescapeDataString(parts[1]);

            // libpq spellings that Npgsql does not accept as written. Providers put both of these in
            // the URI they hand out.
            yield return key.ToLowerInvariant() switch
            {
                // verify-ca and verify-full are VerifyCA and VerifyFull to Npgsql.
                "sslmode" => ("SSL Mode", value.Replace("-", string.Empty, StringComparison.Ordinal)),
                "channel_binding" => ("Channel Binding", value),
                _ => (key, value)
            };
        }
    }

    private static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host == "127.0.0.1"
        || host == "::1"
        // A compose service name. Traffic never leaves the Docker network, and the container image
        // has no certificate to present.
        || !host.Contains('.', StringComparison.Ordinal);
}
