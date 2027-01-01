using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Tenancy;
using Npgsql;

namespace Graticula.Platform.Postgres;

/// <summary>
/// Server settings in the platform store's <c>server_setting</c> table â€” migration 54, ADR-084.
/// </summary>
public sealed class PostgresServerSettingStore : IServerSettingStore
{
    private readonly NpgsqlDataSource _root;

    /// <summary>The tenant's connections where the deployment holds several (ADR-204), otherwise the store's own.</summary>
    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Reads and writes settings in a platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresServerSettingStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        _root = dataSource;
    }

    /// <summary>
    /// The settings an organisation makes for itself rather than the system for the machine â€” ADR-204 Â§5d: kept per
    /// tenant, under a name that carries the tenant, for every tenant but the default, whose rows keep the names they
    /// always had. The rest are the system's and are one per deployment.
    /// </summary>
    /// <remarks>
    /// <b><c>mcp</c> joined on 2026-12-11 (ADR-344 Â§5.4.1).</b> The switch for AI clients â€” which tiers <c>/mcp</c> offers and which
    /// ways of signing in a connector may use â€” is an organisation's decision, and ADR-344 called it per organisation "already".
    /// It was not: it was missing from this list, so one organisation's administrator turning the edit tier on or <c>/mcp</c> off
    /// did so for every organisation of the deployment. Found by the two-organisation conformance test that sets different
    /// switches at two hosts. A non-default organisation that had written it reads the default again (read tier) until it
    /// sets its own; the default organisation's row keeps its name.
    /// <para>
    /// <b><c>locator_order</c> joined the same day, for the same reason</b>: <c>/admin/settings/locators</c> is on the tenant
    /// administrator's allowlist (<c>TenantRouting.OrganisationOwn</c>), so each organisation's administrator orders its
    /// own geocoders, and the order was stored once for the deployment. Found by asking, after <c>mcp</c>, which other
    /// allowlisted setting was missing here (D-46).
    /// </para>
    /// <para>
    /// <b><c>assistant</c> joined on 2026-12-12 (ADR-346 §5.3)</b>, before it was ever released: the setting holds an
    /// organisation's own sealed provider key, so stored once it would have spent one organisation's key on every
    /// organisation's members. CI found it through <c>AnOrganisationsSettingIsKeptPerOrganisationTests</c>.
    /// </para>
    /// </remarks>
    private static readonly HashSet<string> Organisational = new(StringComparer.Ordinal)
    {
        "basemap_gallery", "default_basemap", "secondFactor.required", "item_comments", "mcp", "locator_order", "assistant", "theme", "theme_logo", "locale", "notices", "field",
    };

    /// <summary>The name a setting is stored under for the tenant of the work in progress.</summary>
    /// <param name="name">The setting's own name.</param>
    /// <returns>The stored name.</returns>
    public static string Scoped(string name) =>
        Organisational.Contains(name) && TenantScope.Current is { } tenant && tenant != TenantScope.DefaultTenant
            ? $"t:{tenant:N}:{name}"
            : name;

    /// <inheritdoc/>
    public async Task<StoredSetting?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = Scoped(name);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select value, changed_at from server_setting where name = @name");
        command.Parameters.AddWithValue("name", name);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new StoredSetting(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1))
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>One statement each way, returning what was there</b>, so the audit record's *before* is the row
    /// this write replaced rather than a read that another writer could have raced.
    /// </remarks>
    public async Task<StoredSetting?> WriteAsync(
        string name, string? value, Guid? changedBy, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = Scoped(name);

        await using NpgsqlConnection connection =
            await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        StoredSetting? before = null;

        await using (NpgsqlCommand read = new(
            "select value, changed_at from server_setting where name = @name for update", connection, transaction))
        {
            read.Parameters.AddWithValue("name", name);

            await using NpgsqlDataReader reader =
                await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                before = new StoredSetting(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1));
            }
        }

        await using (NpgsqlCommand write = new(
            value is null
                ? "delete from server_setting where name = @name"
                : """
                  insert into server_setting (name, value, changed_at, changed_by)
                  values (@name, @value, now(), @by)
                  on conflict (name) do update
                     set value = excluded.value, changed_at = excluded.changed_at, changed_by = excluded.changed_by
                  """,
            connection,
            transaction))
        {
            write.Parameters.AddWithValue("name", name);

            if (value is not null)
            {
                write.Parameters.AddWithValue("value", value);
                write.Parameters.AddWithValue("by", (object?)changedBy ?? DBNull.Value);
            }

            await write.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return before;
    }
}
