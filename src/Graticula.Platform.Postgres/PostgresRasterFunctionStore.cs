using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>Registered raster functions in the platform store — ADR-395, migration 175.</summary>
public sealed class PostgresRasterFunctionStore : IRasterFunctionStore
{
    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresRasterFunctionStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public IReadOnlyList<RegisteredRasterFunction> List()
    {
        using NpgsqlCommand command = _dataSource.CreateCommand(
            "select f.id, f.name, f.description, f.module, f.package_name, f.template_name, f.parameters::text, f.owner_principal_id, p.name, "
            + "f.revision, f.created_at, f.updated_at from raster_function f left join principal p on p.id = f.owner_principal_id order by lower(f.name)");
        using NpgsqlDataReader reader = command.ExecuteReader();
        List<RegisteredRasterFunction> found = [];

        while (reader.Read())
        {
            found.Add(new RegisteredRasterFunction(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetGuid(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetInt32(9), reader.GetFieldValue<DateTimeOffset>(10), reader.GetFieldValue<DateTimeOffset>(11)));
        }

        return found;
    }

    /// <inheritdoc/>
    public byte[]? Package(Guid id, int? revision)
    {
        using NpgsqlCommand command = _dataSource.CreateCommand(
            "select package from raster_function where id = @id and (@revision is null or revision = @revision)");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("revision", NpgsqlDbType.Integer, (object?)revision ?? DBNull.Value);
        return command.ExecuteScalar() as byte[];
    }

    /// <inheritdoc/>
    public async Task<Guid?> CreateAsync(RegisteredRasterFunction registered, byte[] package, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registered);
        Guid id = Guid.NewGuid();

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into raster_function (id, name, description, module, package_name, template_name, package, parameters, owner_principal_id) "
            + "values (@id, @name, @description, @module, @file, @template, @package, @parameters, @owner) on conflict do nothing");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", registered.Name);
        command.Parameters.AddWithValue("owner", NpgsqlDbType.Uuid, (object?)registered.Owner ?? DBNull.Value);
        Files(command, registered, package);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1 ? id : null;
    }

    /// <inheritdoc/>
    public async Task<bool> ReplaceAsync(RegisteredRasterFunction registered, byte[] package, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registered);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update raster_function set description = @description, module = @module, package_name = @file, template_name = @template, "
            + "package = @package, parameters = @parameters, revision = revision + 1, updated_at = now() where id = @id and revision = @revision");
        command.Parameters.AddWithValue("id", registered.Id);
        command.Parameters.AddWithValue("revision", registered.Revision);
        Files(command, registered, package);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("delete from raster_function where id = @id");
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static void Files(NpgsqlCommand command, RegisteredRasterFunction registered, byte[] package)
    {
        command.Parameters.AddWithValue("description", registered.Description);
        command.Parameters.AddWithValue("module", registered.Module);
        command.Parameters.AddWithValue("file", registered.PackageName);
        command.Parameters.AddWithValue("template", registered.TemplateName);
        command.Parameters.AddWithValue("package", NpgsqlDbType.Bytea, package);
        command.Parameters.AddWithValue("parameters", NpgsqlDbType.Jsonb, registered.Parameters);
    }
}
