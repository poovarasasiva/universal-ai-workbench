using FluentAssertions;
using UniversalAIWorkbench.Infrastructure.Persistence;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Persistence;

/// <summary>
/// Connection strings, as managed providers actually hand them out.
///
/// This exists because every hosted PostgreSQL gives a URI and Npgsql does not accept one. The
/// failure without this conversion is not a clear "wrong format" error - it is a confusing
/// authentication or host error, at deployment time, when the person reading it has the least
/// context.
///
/// The tests are written against the real shapes the providers emit, because the point is to work
/// with what they actually send rather than what their documentation implies.
/// </summary>
public class ConnectionStringsTests
{
    public class Postgres
    {
        [Fact]
        public void LeavesANativeConnectionStringAlone()
        {
            // Anything already in Npgsql's own format must pass through untouched. Rewriting it
            // would risk changing a deliberate setting.
            const string native = "Host=localhost;Port=5432;Database=workbench;Username=workbench;Password=workbench";

            ConnectionStrings.Postgres(native).Should().Be(native);
        }

        [Theory]
        [InlineData("postgres://user:secret@db.example.com/workbench")]
        [InlineData("postgresql://user:secret@db.example.com/workbench")]
        public void ConvertsEitherSchemeAProviderMightUse(string uri)
        {
            // Both spellings are in the wild; Heroku uses one, some tools emit the other.
            var result = ConnectionStrings.Postgres(uri);

            result.Should().Contain("Host=db.example.com");
            result.Should().Contain("Database=workbench");
        }

        [Fact]
        public void CarriesAcrossEveryPartOfTheUri()
        {
            var result = ConnectionStrings.Postgres(
                "postgres://alice:s3cret@db.example.com:6543/workbench");

            result.Should().Contain("Host=db.example.com");
            result.Should().Contain("Port=6543");
            result.Should().Contain("Database=workbench");
            result.Should().Contain("Username=alice");
            result.Should().Contain("Password=s3cret");
        }

        [Fact]
        public void DefaultsToThePostgresPortWhenTheUriOmitsIt()
        {
            ConnectionStrings.Postgres("postgres://user:secret@db.example.com/workbench")
                .Should().Contain("Port=5432");
        }

        [Fact]
        public void RequiresSslForARemoteHostEvenWhenTheUriDoesNotSaySo()
        {
            // The quiet-downgrade case. A managed provider always wants TLS, and defaulting to
            // plaintext because a query parameter was missing would be a silent weakening rather
            // than a loud failure.
            ConnectionStrings.Postgres("postgres://user:secret@db.example.com/workbench")
                .Should().Contain("SSL Mode=Require");
        }

        [Fact]
        public void DoesNotRequireSslForLocalhost()
        {
            // Local PostgreSQL has no certificate. Requiring TLS here would break every
            // development machine to satisfy a rule that only applies across a network.
            ConnectionStrings.Postgres("postgres://workbench:workbench@localhost:5432/workbench")
                .Should().NotContain("SSL Mode=Require");
        }

        [Fact]
        public void DoesNotRequireSslForADockerServiceName()
        {
            // Traffic never leaves the compose network, and the image has no certificate to offer.
            ConnectionStrings.Postgres("postgres://workbench:workbench@postgres:5432/workbench")
                .Should().NotContain("SSL Mode=Require");
        }

        [Fact]
        public void HonoursAnSslModeTheProviderAskedFor()
        {
            // sslmode is the parameter every provider sends and the one Npgsql spells differently.
            var result = ConnectionStrings.Postgres(
                "postgres://user:secret@db.example.com/workbench?sslmode=VerifyFull");

            result.Should().Contain("SSL Mode=VerifyFull");
        }

        [Fact]
        public void KeepsOtherQueryParametersTheProviderSent()
        {
            // A deployment may pin pooling or a timeout, and losing that silently would be a
            // performance problem with no visible cause.
            ConnectionStrings.Postgres(
                    "postgres://user:secret@db.example.com/workbench?sslmode=require&Timeout=30")
                .Should().Contain("Timeout=30");
        }

        [Fact]
        public void DecodesCredentialsThatWerePercentEncoded()
        {
            // Generated passwords contain @ : / and # often enough that this is the normal case,
            // not an edge case. Getting it wrong produces an authentication failure that looks
            // like a wrong password.
            var result = ConnectionStrings.Postgres(
                "postgres://user:p%40ss%3Aword@db.example.com/workbench");

            result.Should().Contain("p@ss:word");
        }

        [Fact]
        public void HandlesAUriWithNoPassword()
        {
            // Trust authentication, or a provider that supplies the password separately.
            var act = () => ConnectionStrings.Postgres("postgres://user@db.example.com/workbench");

            act.Should().NotThrow();
        }

        [Fact]
        public void AcceptsTheLibpqSpellingsAProviderPutsInItsUri()
        {
            var result = ConnectionStrings.Postgres(
                "postgresql://u:p@db.example.com/workbench?sslmode=verify-full&channel_binding=require");

            var builder = new Npgsql.NpgsqlConnectionStringBuilder(result);
            builder.SslMode.Should().Be(Npgsql.SslMode.VerifyFull);
            builder.ChannelBinding.Should().Be(Npgsql.ChannelBinding.Require);
        }
    }

    public class Redis
    {
        [Fact]
        public void LeavesANativeConfigurationAlone()
        {
            ConnectionStrings.Redis("localhost:6379").Should().Be("localhost:6379");
        }

        [Fact]
        public void ConvertsAPlainRedisUri()
        {
            var result = ConnectionStrings.Redis("redis://cache.example.com:6380");

            result.Should().StartWith("cache.example.com:6380");
            result.Should().NotContain("ssl=True");
        }

        [Fact]
        public void TurnsTheSecureSchemeIntoTheSslSetting()
        {
            // The single most common reason a hosted Redis "refuses to connect" with a URI that
            // looks perfectly correct: StackExchange.Redis expresses TLS as a setting, not a
            // scheme, and silently tries plaintext otherwise.
            ConnectionStrings.Redis("rediss://default:secret@cache.upstash.io:6379")
                .Should().Contain("ssl=True");
        }

        [Fact]
        public void CarriesThePassword()
        {
            ConnectionStrings.Redis("rediss://default:s3cret@cache.upstash.io:6379")
                .Should().Contain("password=s3cret");
        }

        [Fact]
        public void CarriesANonDefaultUserName()
        {
            // Redis 6 ACL users. "default" is the implicit user and adding it changes nothing.
            ConnectionStrings.Redis("rediss://alice:s3cret@cache.example.com:6379")
                .Should().Contain("user=alice");
        }

        [Fact]
        public void DoesNotAddTheDefaultUser()
        {
            ConnectionStrings.Redis("rediss://default:s3cret@cache.example.com:6379")
                .Should().NotContain("user=default");
        }

        [Fact]
        public void DefaultsToTheRedisPort()
        {
            ConnectionStrings.Redis("redis://cache.example.com").Should().StartWith("cache.example.com:6379");
        }

        [Fact]
        public void HandlesAnEmptyValue()
        {
            // Redis is optional - its absence selects the in-memory cache - so an empty string
            // must not throw on the way to that decision.
            ConnectionStrings.Redis(string.Empty).Should().BeEmpty();
        }
    }
}
