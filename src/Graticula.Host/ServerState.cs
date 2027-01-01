using System;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host;

/// <summary>
/// Whether the server is still waiting to be set up.
/// </summary>
/// <remarks>
/// <para>
/// ADR-015 §6: on first start with no administrator, the server refuses
/// everything except the setup endpoint. This holds that one bit.
/// </para>
/// <para>
/// <b>In memory, and it is the right place for exactly one reason:</b> the
/// authoritative answer is in the database — a user principal either exists or
/// does not — and asking it per request would be a query on every request to
/// answer a question that changes once, ever. This is a cache of a durable fact,
/// which is why it can only ever move in one direction.
/// </para>
/// <para>
/// <b>The failure mode of a stale value is the safe one</b>, and it lasts seconds. If another machine completes setup, this
/// one goes on refusing until <see cref="LearnAsync"/> asks the store again. It went on until a restart before ADR-396: a
/// machine for notebooks, which nobody sets up, would have refused every notebook of a new site. The opposite arrangement —
/// assuming setup is done when it is not — would leave the setup endpoint open, and that is the race ADR-015 §6 rejected
/// an unauthenticated setup window to avoid.
/// </para>
/// </remarks>
internal sealed class ServerState
{
    private volatile bool _setupPending;

    /// <summary>Whether setup is still required.</summary>
    public bool IsSetupPending => _setupPending;

    /// <summary>Records that the server has no administrator yet.</summary>
    public void RequireSetup() => _setupPending = true;

    /// <summary>Records that an administrator now exists.</summary>
    public void SetupCompleted() => _setupPending = false;

    /// <summary>Asks, while setup is pending, whether an administrator was made at another machine; ends when one was.</summary>
    /// <param name="anyUser">Whether the store has a user.</param>
    /// <param name="stopping">The server is stopping.</param>
    /// <param name="every">How often; two seconds when null.</param>
    public async Task LearnAsync(Func<CancellationToken, Task<bool>> anyUser, CancellationToken stopping, TimeSpan? every = null)
    {
        ArgumentNullException.ThrowIfNull(anyUser);

        while (_setupPending && !stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every ?? TimeSpan.FromSeconds(2), stopping).ConfigureAwait(false);

                if (await anyUser(stopping).ConfigureAwait(false))
                {
                    SetupCompleted();
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure) when (StoreOutage.Is(failure) || failure is InvalidOperationException)
            {
                // The store is away; the next round asks again, and until then the answer stays the safe one.
            }
        }
    }
}
