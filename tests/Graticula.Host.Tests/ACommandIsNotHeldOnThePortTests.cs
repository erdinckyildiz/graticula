using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-318 §5.3 holds a configuration refusal on the port so that a restart policy has no exit to loop on — but only for
/// the server. The verbs read after configuration run and exit, and are held by nothing but the person or script that
/// waits for them (found 2026-12-08: <c>migrate --apply</c> with a bad key never returned).
/// </summary>
public sealed class ACommandIsNotHeldOnThePortTests
{
    [Theory]
    [InlineData("migrate")]
    [InlineData("migrate", "--apply", "--no-backup")]
    [InlineData("store", "promote")]
    [InlineData("backup")]
    [InlineData("restore", "a-backup")]
    public void A_verb_read_after_configuration_is_a_command(params string[] args) =>
        Assert.True(Program.IsCommand(args));

    [Theory]
    [InlineData]
    [InlineData("--urls", "https://0.0.0.0:8443")]
    [InlineData("Graticula:Port=8443")]
    public void Serving_is_not_a_command(params string[] args) =>
        Assert.False(Program.IsCommand(args));
}
