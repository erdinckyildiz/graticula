using System;
using Graticula.Platform.Tenancy;
using Xunit;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// The AI-client switch is kept per organisation — ADR-344 §5.4.1, condition 4. It was stored under one name for the
/// deployment until the two-organisation conformance test set two different switches and read the first one changed.
/// </summary>
public sealed class TheMcpSwitchIsAnOrganisationsOwnTests
{
    private static readonly Guid Venture = new("20000000-0000-0000-0000-0000000002c6");

    [Fact]
    public void An_organisation_other_than_the_default_keeps_its_own_mcp_row_and_the_default_keeps_the_name_it_had()
    {
        using (TenantScope.Enter(TenantScope.DefaultTenant))
        {
            Assert.Equal("mcp", PostgresServerSettingStore.Scoped("mcp"));
        }

        using (TenantScope.Enter(Venture))
        {
            Assert.Equal($"t:{Venture:N}:mcp", PostgresServerSettingStore.Scoped("mcp"));
        }

        // A setting about the machine stays one per deployment.
        using (TenantScope.Enter(Venture))
        {
            Assert.Equal("page_size", PostgresServerSettingStore.Scoped("page_size"));
        }
    }
}
