using System;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-351: an organisation's default language and number format — what may be stored, and the script every page
/// reads it from. Pure: <see cref="OrganizationLocale"/> decides both without a server.
/// </summary>
public sealed class AnOrganisationsDefaultLocaleIsCheckedTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("auto", "auto")]
    [InlineData("", " ")]
    public void The_browsers_own_is_stored_as_nothing_and_the_script_sets_nothing(string? language, string? numbers)
    {
        Assert.Null(OrganizationLocale.Check(language, numbers, out OrganizationLocale.Stored? clean));
        Assert.Null(clean);
        Assert.DoesNotContain("GraticulaOrgLocale", OrganizationLocale.Script(clean), StringComparison.Ordinal);
    }

    [Fact]
    public void A_language_and_a_style_are_kept_and_written_for_the_page()
    {
        Assert.Null(OrganizationLocale.Check("tr", "dot", out OrganizationLocale.Stored? clean));
        Assert.Equal(new OrganizationLocale.Stored("tr", "dot"), clean);
        Assert.Equal(clean, OrganizationLocale.Read(OrganizationLocale.Write(clean!)));
        Assert.Equal("window.GraticulaOrgLocale = {\"language\":\"tr\",\"numbers\":\"dot\"};\n", OrganizationLocale.Script(clean));
    }

    [Fact]
    public void One_without_the_other_leaves_the_other_to_the_browser()
    {
        Assert.Null(OrganizationLocale.Check("auto", "space", out OrganizationLocale.Stored? clean));
        Assert.Equal(new OrganizationLocale.Stored(null, "space"), clean);
        Assert.Contains("\"language\":null", OrganizationLocale.Script(clean), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fr", null, "not a language")]
    [InlineData("tr", "1.234,5", "not a number format")]
    [InlineData("<script>", null, "not a language")]
    public void A_value_that_is_not_one_of_the_choices_is_refused(string? language, string? numbers, string said)
    {
        string? refusal = OrganizationLocale.Check(language, numbers, out OrganizationLocale.Stored? clean);
        Assert.NotNull(refusal);
        Assert.Contains(said, refusal, StringComparison.Ordinal);
        Assert.Null(clean);
    }

    [Theory]
    [InlineData("{\"language\":\"xx\",\"numbers\":\"dot\"}", null, "dot")]
    [InlineData("{\"language\":\"xx\",\"numbers\":\"yy\"}", null, null)]
    [InlineData("not json", null, null)]
    public void A_stored_value_that_no_longer_names_a_choice_is_read_as_the_browsers(string value, string? language, string? numbers)
    {
        OrganizationLocale.Stored? read = OrganizationLocale.Read(value);
        Assert.Equal(language, read?.Language);
        Assert.Equal(numbers, read?.Numbers);
    }
}
