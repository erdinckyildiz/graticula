using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Postgres;
using Graticula.Platform.Secrets;
using Npgsql;

namespace Graticula.Host.Notifications;

/// <summary>A mail this node claimed.</summary>
internal sealed record ClaimedMail(Guid Id, Guid Tenant, byte[] Body, int KeyVersion, int Attempts);

/// <summary>A mail as an administrator sees it: whom and why, never what it says.</summary>
internal sealed record MailSent(Guid Id, string Purpose, string? Member, string Status, int Attempts, string? Error, DateTimeOffset Created, DateTimeOffset? Finished);

/// <summary>What a link proves.</summary>
internal sealed record LinkHeld(Guid Member, string Name, string Purpose, string Email);

/// <summary>A member as the account's mails need them.</summary>
internal sealed record MailMember(Guid Id, Guid Tenant, string Name, string? FullName, string? Email, bool Verified, bool HasPassword);

/// <summary>The mail that waits, and the links that are in it — ADR-400 §5.1 and §5.2, migration 180.</summary>
internal sealed class MailStore(NpgsqlDataSource root, SecretProtector protector)
{
    private NpgsqlCommand Command(string sql, params (string Name, object? Value)[] values)
    {
        NpgsqlCommand command = TenantDataSources.Route(root).CreateCommand(sql);

        foreach ((string name, object? value) in values)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    // ------------------------------------------------------------------------------------------------------ the outbox

    /// <summary>Puts a mail in the outbox, sealed: its text may hold a link that signs somebody in.</summary>
    public async Task QueueAsync(Guid member, string purpose, Mail mail, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            insert into mail_outbox (id, tenant_id, principal_id, purpose, body, key_version)
            select @id, tenant_id, id, @purpose, @body, @version from principal where id = @member
            """, ("id", Guid.NewGuid()), ("member", member), ("purpose", purpose), ("body", protector.Protect(JsonSerializer.Serialize(mail))),
            ("version", protector.KeyVersion));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Puts a mail in the outbox to somebody who is no member here.</summary>
    public async Task QueueOutsideAsync(string purpose, Mail mail, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "insert into mail_outbox (id, tenant_id, purpose, body, key_version) values (@id, @tenant, @purpose, @body, @version)",
            ("id", Guid.NewGuid()), ("tenant", Graticula.Platform.Tenancy.TenantScope.Effective), ("purpose", purpose),
            ("body", protector.Protect(JsonSerializer.Serialize(mail))), ("version", protector.KeyVersion));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Claims mails that are due, for two minutes, after which another node may.</summary>
    public async Task<List<ClaimedMail>> ClaimAsync(int most, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            update mail_outbox set attempts = attempts + 1, next_at = now() + interval '2 minutes'
             where id in (select id from mail_outbox where status = 'pending' and next_at <= now() order by next_at limit @most for update skip locked)
            returning id, tenant_id, body, key_version, attempts
            """, ("most", most));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<ClaimedMail> mails = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            mails.Add(new ClaimedMail(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<byte[]>(2), r.GetInt32(3), r.GetInt32(4)));
        }

        return mails;
    }

    /// <summary>The mail that was claimed, opened.</summary>
    public Mail Open(ClaimedMail claimed) => JsonSerializer.Deserialize<Mail>(protector.Unprotect(claimed.Body, claimed.KeyVersion))!;

    /// <summary>Records how it went. What a mail said is deleted when it is sent or given up.</summary>
    public async Task DoneAsync(Guid id, string? error, DateTimeOffset? again, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            update mail_outbox set error = @error::text, status = @status, next_at = coalesce(@again::timestamptz, next_at),
                   body = case when @status = 'pending' then body end, finished_at = case when @status <> 'pending' then now() end
             where id = @id
            """, ("id", id), ("error", error), ("status", error is null ? "sent" : again is null ? "failed" : "pending"), ("again", again?.ToUniversalTime()));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>The newest mails, for the settings screen.</summary>
    public async Task<List<MailSent>> RecentAsync(int most, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            select m.id, m.purpose, p.name, m.status, m.attempts, m.error, m.created_at, m.finished_at
              from mail_outbox m left join principal p on p.id = m.principal_id order by m.created_at desc limit @most
            """, ("most", most));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<MailSent> mails = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            mails.Add(new MailSent(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.GetInt32(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.GetFieldValue<DateTimeOffset>(6), r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7)));
        }

        return mails;
    }

    // ------------------------------------------------------------------------------------------------------ the members

    private const string MemberColumns =
        """
        p.id, p.tenant_id, p.name, p.display_name, p.email, coalesce(lower(p.email) = lower(p.email_verified), false),
        exists (select 1 from local_credential c where c.principal_id = p.id)
        """;

    private static async Task<List<MailMember>> MembersAsync(NpgsqlCommand command, CancellationToken cancellation)
    {
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<MailMember> members = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            members.Add(new MailMember(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
                r.GetBoolean(5), r.GetBoolean(6)));
        }

        return members;
    }

    /// <summary>A member of this organisation by name.</summary>
    public async Task<MailMember?> MemberAsync(string name, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"select {MemberColumns} from principal p where p.kind = 'user' and p.id = graticula_principal_named(@name)", ("name", name));
        return (await MembersAsync(command, cancellation).ConfigureAwait(false)) is [var member] ? member : null;
    }

    /// <summary>
    /// Who a link to a new password may be sent to for what somebody typed: a user name, or an address that answered. They keep a password
    /// here and are not disabled; anybody else is not in the answer, and the page says the same either way.
    /// </summary>
    public async Task<List<MailMember>> ForgottenAsync(string typed, Guid tenant, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            select {MemberColumns} from principal p
             where p.kind = 'user' and p.disabled_at is null and p.tenant_id = @tenant and (lower(p.name) = lower(@typed) or lower(p.email_verified) = lower(@typed))
               and lower(p.email) = lower(p.email_verified) and exists (select 1 from local_credential c where c.principal_id = p.id)
             order by p.name limit 5
            """, ("typed", typed), ("tenant", tenant));
        return await MembersAsync(command, cancellation).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------------ the links

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));

    /// <summary>
    /// Makes a link for a member, unless they were sent as many as an hour allows. An earlier one of the same kind stops working.
    /// </summary>
    /// <returns>The token, which is kept nowhere; or null.</returns>
    public async Task<string?> LinkAsync(Guid member, string purpose, string email, TimeSpan life, CancellationToken cancellation)
    {
        string token = RandomNumberGenerator.GetHexString(64, lowercase: true);
        await using NpgsqlCommand command = Command(
            """
            with many as (select count(*) as n from mail_outbox where principal_id = @member and purpose = @purpose and created_at > now() - interval '1 hour'),
            gone as (delete from account_link where principal_id = @member and purpose = @purpose and (select n from many) < 5)
            insert into account_link (token_hash, tenant_id, principal_id, purpose, email, expires_at)
            select @hash, tenant_id, id, @purpose, @email, now() + @life from principal where id = @member and (select n from many) < 5
            """, ("hash", Hash(token)), ("member", member), ("purpose", purpose), ("email", email), ("life", life));
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false) > 0 ? token : null;
    }

    private const string Live =
        """
        from account_link l join principal p on p.id = l.principal_id
         where l.token_hash = @hash and l.expires_at > now() and p.disabled_at is null and lower(p.email) = lower(l.email)
        """;

    /// <summary>Whose a link is, while it works: its address is still the member's, and it was not used.</summary>
    public async Task<LinkHeld?> HeldAsync(string token, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command($"select p.id, p.name, l.purpose, l.email {Live}", ("hash", Hash(token)));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? new LinkHeld(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)) : null;
    }

    /// <summary>Uses a link, once: of two at the same moment one gets it. The address has then answered.</summary>
    public async Task<LinkHeld?> UseAsync(string token, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            with held as (select p.id, p.name, l.purpose, l.email {Live} for update of l),
            gone as (delete from account_link l using held where l.principal_id = held.id and (l.token_hash = @hash or held.purpose <> 'verify') returning l.token_hash),
            said as (update principal p set email_verified = held.email from held where p.id = held.id returning p.id)
            select held.id, held.name, held.purpose, held.email from held join said on said.id = held.id where exists (select 1 from gone where token_hash = @hash)
            """, ("hash", Hash(token)));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? new LinkHeld(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)) : null;
    }
}
