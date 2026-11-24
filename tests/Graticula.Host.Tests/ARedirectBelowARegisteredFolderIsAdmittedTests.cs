using Graticula.Host;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// Which requested redirects a registered folder admits — ADR-321 §5.1, the rule in isolation.
/// </summary>
/// <remarks>
/// The end-to-end walk is <c>OAuthConformanceTests.Experience_Builder_signs_in_below_the_folder_it_was_registered_with</c>;
/// this pins the edges a running server is slow to enumerate.
/// </remarks>
public sealed class ARedirectBelowARegisteredFolderIsAdmittedTests
{
    private const string Folder = "https://localhost:3001/";

    [Theory]
    [InlineData("https://localhost:3001/jimu-core/oauth-callback.html?clientId=x&portal=https://p/sharing/rest")]
    [InlineData("https://localhost:3001/experience/0/")]
    [InlineData("https://localhost:3001/experience/0/?draft=true")]
    public void What_the_Developer_Edition_sends_is_admitted(string requested) =>
        Assert.True(OAuthEndpoints.BelowRegistered(Folder, requested), requested);

    [Theory]
    [InlineData("https://localhost:3001/")] // itself is the exact match's, not this rule's
    [InlineData("https://localhost:3001/a/../../elsewhere")]
    [InlineData("https://localhost:3001/./x")]
    [InlineData("https://localhost:3001/%2e%2e/x")]
    [InlineData("https://localhost:3001/a%2F..%2Fx")]
    [InlineData("https://localhost:3001/a%5c..")]
    [InlineData("https://localhost:3001/a\\..\\x")]
    [InlineData("https://localhost:3001/page#frag")]
    [InlineData("https://localhost:3002/page")]
    [InlineData("http://localhost:3001/page")]
    [InlineData("https://localhost:3001.evil.example/page")]
    [InlineData("https://localhost:3001@evil.example/page")]
    public void A_way_out_of_the_folder_is_refused(string requested) =>
        Assert.False(OAuthEndpoints.BelowRegistered(Folder, requested), requested);

    [Theory]
    [InlineData("https://app.example/cb", "https://app.example/cb/x")] // no trailing slash: exact only
    [InlineData("http://app.example/", "http://app.example/x")] // plain http to another machine
    [InlineData("my-app://auth/", "my-app://auth/x")] // a custom scheme keeps its exact match
    [InlineData("https://app.example/?a=1", "https://app.example/x")] // a registered query
    public void Only_a_web_folder_admits_anything_below_it(string registered, string requested) =>
        Assert.False(OAuthEndpoints.BelowRegistered(registered, requested), $"{registered} admitted {requested}");

    [Fact]
    public void A_loopback_http_folder_admits_below_it_as_https_does() =>
        Assert.True(OAuthEndpoints.BelowRegistered("http://localhost:3000/", "http://localhost:3000/experience/1/"));
}
