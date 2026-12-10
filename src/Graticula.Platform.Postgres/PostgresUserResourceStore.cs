using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Npgsql;

namespace Graticula.Platform.Postgres;

/// <summary>A member's app resources in the platform store — ADR-321 §5.7, migration 152's <c>user_resource</c>.</summary>
/// <remarks><b>The bytes are read only by <see cref="FindAsync"/></b>: a listing moves names and sizes.</remarks>
public sealed class PostgresUserResourceStore : IUserResourceStore
{
    private const string Columns = "key, client_id, access, media_type, size, created_at";

    private readonly NpgsqlDataSource _root;

    /// <summary>The tenant's connections where the deployment holds several (ADR-204), otherwise the store's own.</summary>
    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Uses the platform store.</summary>
    /// <param name="dataSource">Its data source.</param>
    public PostgresUserResourceStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task<(IReadOnlyList<UserResource> Page, int Total)> ListAsync(
        Guid principal, int start, int count, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns}, count(*) over () from user_resource where principal_id = @p order by key offset @start limit @count");
        command.Parameters.AddWithValue("p", principal);
        command.Parameters.AddWithValue("start", Math.Max(0, start));
        command.Parameters.AddWithValue("count", Math.Clamp(count, 1, 100));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<UserResource> page = [];
        int total = 0;

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            page.Add(Read(reader));
            total = (int)reader.GetInt64(6);
        }

        if (page.Count == 0 && start > 0)
        {
            await using NpgsqlCommand counted = _dataSource.CreateCommand("select count(*) from user_resource where principal_id = @p");
            counted.Parameters.AddWithValue("p", principal);
            total = (int)(long)(await counted.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);
        }

        return (page, total);
    }

    /// <inheritdoc/>
    public async Task<(UserResource Resource, byte[] Content)?> FindAsync(Guid principal, string key, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns}, content from user_resource where principal_id = @p and key = @key");
        command.Parameters.AddWithValue("p", principal);
        command.Parameters.AddWithValue("key", key);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (Read(reader), reader.GetFieldValue<byte[]>(6))
            : null;
    }

    /// <inheritdoc/>
    public async Task<UserResourceWrite> WriteAsync(
        Guid principal, string key, string? clientId, string access, string mediaType, byte[] content, long limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        // One statement, so the room left and the write are one view of the member's resources: the sum leaves out the
        // file being replaced.
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            with held as (
                select coalesce(sum(size) filter (where key <> @key), 0) as others
                  from user_resource where principal_id = @p),
            written as (
                insert into user_resource (principal_id, key, client_id, access, media_type, size, content)
                select @p, @key, @client, @access, @media, octet_length(@content), @content
                  from held
                 where others + octet_length(@content) <= @limit
                on conflict (principal_id, key) do update
                   set client_id = excluded.client_id, access = excluded.access, media_type = excluded.media_type,
                       size = excluded.size, content = excluded.content, modified_at = now()
                returning 1)
            select exists (select 1 from written)
            """);
        command.Parameters.AddWithValue("p", principal);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("client", (object?)clientId ?? DBNull.Value);
        command.Parameters.AddWithValue("access", access);
        command.Parameters.AddWithValue("media", mediaType);
        command.Parameters.AddWithValue("content", content);
        command.Parameters.AddWithValue("limit", limit);

        object? written = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return written is true ? UserResourceWrite.Written : UserResourceWrite.TooLarge;
    }

    /// <inheritdoc/>
    public async Task<bool> RemoveAsync(Guid principal, string key, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "delete from user_resource where principal_id = @p and key = @key");
        command.Parameters.AddWithValue("p", principal);
        command.Parameters.AddWithValue("key", key);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static UserResource Read(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt64(4),
        reader.GetFieldValue<DateTimeOffset>(5));
}
