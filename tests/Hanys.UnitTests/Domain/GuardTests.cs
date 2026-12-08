using Hanys.Domain.Common;

namespace Hanys.UnitTests.Domain;

/// <summary>The shared validation every entity and value object goes through.</summary>
public sealed class GuardTests
{
    [Theory]
    [InlineData("  text  ", "text")]
    [InlineData("a", "a")]
    public void RequiredText_trims(string input, string expected) =>
        Assert.Equal(expected, Guard.RequiredText(input, 10, "Name"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void RequiredText_rejects_missing_text_with_the_field_name(string? input)
    {
        var exception = Assert.Throws<DomainValidationException>(() => Guard.RequiredText(input, 10, "Name"));

        Assert.Equal("Name is required.", exception.Message);
    }

    [Fact]
    public void RequiredText_checks_the_length_after_trimming()
    {
        Assert.Equal("abc", Guard.RequiredText("   abc   ", 3, "Name"));

        var exception = Assert.Throws<DomainValidationException>(() => Guard.RequiredText("abcd", 3, "Name"));
        Assert.Equal("Name must be at most 3 characters.", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void OptionalText_turns_blank_into_null(string? input) =>
        Assert.Null(Guard.OptionalText(input, 10, "Note"));

    [Fact]
    public void OptionalText_trims_and_still_limits_length()
    {
        Assert.Equal("note", Guard.OptionalText(" note ", 4, "Note"));
        Assert.Throws<DomainValidationException>(() => Guard.OptionalText("notes", 4, "Note"));
    }

    [Theory]
    [InlineData("https://example.com/repo")]
    [InlineData("http://example.com")]
    public void OptionalHttpUrl_accepts_absolute_http_urls(string url)
    {
        var uri = new Uri(url);

        Assert.Same(uri, Guard.OptionalHttpUrl(uri, 200, "Url"));
    }

    [Fact]
    public void OptionalHttpUrl_allows_none() =>
        Assert.Null(Guard.OptionalHttpUrl(null, 200, "Url"));

    [Theory]
    [InlineData("ftp://example.com/file")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/html,hi")]
    public void OptionalHttpUrl_rejects_other_schemes(string url) =>
        Assert.Throws<DomainValidationException>(() => Guard.OptionalHttpUrl(new Uri(url), 200, "Url"));

    [Fact]
    public void OptionalHttpUrl_rejects_relative_urls() =>
        Assert.Throws<DomainValidationException>(() => Guard.OptionalHttpUrl(new Uri("/relative", UriKind.Relative), 200, "Url"));

    [Fact]
    public void OptionalHttpUrl_limits_the_length_of_the_full_url() =>
        Assert.Throws<DomainValidationException>(() =>
            Guard.OptionalHttpUrl(new Uri("https://example.com/" + new string('a', 50)), 40, "Url"));

    [Fact]
    public void Utc_converts_any_offset_to_utc()
    {
        var local = new DateTimeOffset(2026, 12, 8, 14, 30, 0, TimeSpan.FromHours(2));

        var utc = Guard.Utc(local, "When");

        Assert.Equal(TimeSpan.Zero, utc.Offset);
        Assert.Equal(local.UtcDateTime, utc.UtcDateTime);
    }

    [Fact]
    public void Utc_rejects_the_default_timestamp() =>
        Assert.Throws<DomainValidationException>(() => Guard.Utc(default, "When"));

    [Fact]
    public void NotEmpty_rejects_the_empty_guid()
    {
        var id = Guid.NewGuid();

        Assert.Equal(id, Guard.NotEmpty(id, "Id"));
        Assert.Throws<DomainValidationException>(() => Guard.NotEmpty(Guid.Empty, "Id"));
    }
}
