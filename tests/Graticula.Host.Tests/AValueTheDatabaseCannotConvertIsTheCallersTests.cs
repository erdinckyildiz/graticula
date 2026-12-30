using System;
using Npgsql;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// 2026-12-26: <c>CAST(nufus AS INTEGER) &gt; 100000</c> over a text column holding "" was answered 503, *a database this
/// server depends on is unreachable*, while /healthz/ready said ready. A data exception (class 22) is the caller's.
/// </summary>
public sealed class AValueTheDatabaseCannotConvertIsTheCallersTests
{
    [Theory]
    [InlineData("22P02", "invalid input syntax for type integer: \"\"")]
    [InlineData("22012", "division by zero")]
    [InlineData("22007", "invalid input syntax for type date: \"soon\"")]
    public void A_data_exception_is_a_400_that_names_the_value_and_not_an_outage(string state, string text)
    {
        (int status, string message) = ErrorResponse.Classify(new PostgresException(text, "ERROR", "ERROR", state));
        (int anonymousStatus, string anonymous) = ErrorResponse.Classify(new PostgresException(text, "ERROR", "ERROR", state), detailed: false);

        Assert.Equal(400, status);
        Assert.Equal(400, anonymousStatus);
        Assert.Contains(text, message, StringComparison.Ordinal);
        Assert.Contains(text, anonymous, StringComparison.Ordinal);
        Assert.DoesNotContain("unreachable", message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ErrorResponse.RetryAfterFor(new PostgresException(text, "ERROR", "ERROR", state)));
    }
}
