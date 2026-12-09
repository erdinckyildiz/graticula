using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Postgres;
using Npgsql;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// D-495: a session that is not a pool's — the two that <c>LISTEN</c>, and a restore's writes — gets ADR-319 §5.3's
/// check too. Before, they opened <c>new NpgsqlConnection(…)</c> with <c>Target Session Attributes=read-write</c> and no
/// check, so in the second between an old primary's return and its fence a listener could attach to it and hear nothing.
/// </summary>
/// <remarks>
/// <b>One PostgreSQL named twice</b> — <c>127.0.0.1</c> and <c>localhost</c> — is a store of two read-write hosts, which is
/// what a returned, unfenced old primary beside the new one looks like to a connection. The first is held out the way
/// this node holds out a host it voted down (§5.4); the refusal is the same exception, in the same check, as a primary on
/// an older timeline gets, so this proves the path without making a timeline. Needs <c>GRATICULA_TEST_PG</c>.
/// </remarks>
public sealed class AListeningSessionIsEpochCheckedTests
{
    [Fact]
    public async Task A_listening_session_passes_over_a_held_out_host_where_a_plain_connection_did_not()
    {
        (string twoHosts, string first) = TwoNamesForOneServer();
        StoreEpoch.Suspect(first, TimeSpan.FromSeconds(30));

        try
        {
            // What the listeners did before: the first read-write host, held out or not.
            await using (NpgsqlConnection plain = new(twoHosts))
            {
                await plain.OpenAsync();
                Assert.Equal("127.0.0.1", plain.Host);
            }

            await using NpgsqlConnection session = await StoreHosts.OpenSessionAsync(twoHosts, CancellationToken.None);
            Assert.Equal("localhost", session.Host);
            await using NpgsqlCommand ask = new("select 1", session);
            Assert.Equal(1, await ask.ExecuteScalarAsync());
        }
        finally
        {
            StoreEpoch.Clear(first);
        }
    }

    [Fact]
    public async Task A_session_that_outlived_its_host_is_told_so_at_its_next_check()
    {
        (string twoHosts, string first) = TwoNamesForOneServer();

        try
        {
            await using NpgsqlConnection session = await StoreHosts.OpenSessionAsync(twoHosts, CancellationToken.None);
            Assert.Equal("127.0.0.1", session.Host);
            await StoreHosts.StillCurrentAsync(session, twoHosts);

            StoreEpoch.Suspect(first, TimeSpan.FromSeconds(30));
            await Assert.ThrowsAsync<StoreEpoch.StalePrimaryException>(() => StoreHosts.StillCurrentAsync(session, twoHosts));
        }
        finally
        {
            StoreEpoch.Clear(first);
        }
    }

    [Fact]
    public async Task One_host_opens_as_before_and_has_nothing_to_check()
    {
        string one = new NpgsqlConnectionStringBuilder(Shared()) { Pooling = false }.ConnectionString;

        await using NpgsqlConnection session = await StoreHosts.OpenSessionAsync(one, CancellationToken.None);
        Assert.Equal(System.Data.ConnectionState.Open, session.State);
        await StoreHosts.StillCurrentAsync(session, one);
    }

    private static string Shared() =>
        Environment.GetEnvironmentVariable("GRATICULA_TEST_PG") is { Length: > 0 } pg
            ? pg
            : throw new InvalidOperationException("GRATICULA_TEST_PG is not set, so these tests FAIL rather than skip.");

    /// <summary>The test server as two hosts, unpooled as a listener's session is, and the first host's address.</summary>
    private static (string TwoHosts, string First) TwoNamesForOneServer()
    {
        NpgsqlConnectionStringBuilder shared = new(Shared());
        int port = shared.Port;
        NpgsqlConnectionStringBuilder two = new(shared.ConnectionString)
        {
            Host = string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{port},localhost:{port}"),
            Pooling = false,

            // A string of each test's own: StoreHosts builds one source per string, and Npgsql remembers in it which
            // host refused last.
            ApplicationName = "d495-" + Guid.NewGuid().ToString("N")[..8],
        };

        return (StoreHosts.ForConnection(two.ConnectionString), StoreHosts.Address("127.0.0.1", port));
    }
}
