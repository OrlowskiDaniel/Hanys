using Hanys.Domain.Common;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.UnitTests.Domain;

public sealed class BlogPostTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static BlogPost Post(string category = "Programming", string content = "Hello world.") =>
        BlogPost.Create(" A title ", Slug.Create("a-title"), " Summary. ", content, category, Now);

    [Fact]
    public void Create_trims_text_and_starts_as_an_unpinned_draft()
    {
        var post = Post();

        Assert.Equal("A title", post.Title);
        Assert.Equal("Summary.", post.Summary);
        Assert.False(post.IsPublished);
        Assert.Null(post.PublishedAtUtc);
        Assert.False(post.IsPinned);
        Assert.Equal(Now, post.CreatedAtUtc);
        Assert.Equal(Now, post.UpdatedAtUtc);
    }

    [Theory]
    [InlineData("  Home   Lab ", "Home Lab", "home-lab")]
    [InlineData("Gotowanie", "Gotowanie", "gotowanie")]
    [InlineData("Życie & Łódź", "Życie & Łódź", "zycie-lodz")]
    [InlineData("C#/.NET", "C#/.NET", "c-net")]
    public void Category_is_tidied_and_gets_a_slug(string input, string name, string slug)
    {
        var post = Post(category: input);

        Assert.Equal(name, post.Category);
        Assert.Equal(slug, post.CategorySlug.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    public void Category_without_letters_or_digits_is_rejected(string category) =>
        Assert.Throws<DomainValidationException>(() => Post(category: category));

    [Fact]
    public void Category_longer_than_the_limit_is_rejected() =>
        Assert.Throws<DomainValidationException>(() => Post(category: new string('x', BlogPost.CategoryMaxLength + 1)));

    [Fact]
    public void Content_longer_than_the_limit_is_rejected() =>
        Assert.Throws<DomainValidationException>(() => Post(content: new string('x', BlogPost.ContentMaxLength + 1)));

    [Theory]
    [InlineData("", 1)]
    [InlineData("one two three", 1)]
    [InlineData(null, 1)]
    public void Reading_time_is_at_least_a_minute(string? content, int minutes) =>
        Assert.Equal(minutes, BlogPost.EstimateReadingMinutes(content));

    [Fact]
    public void Reading_time_rounds_up_by_words_per_minute()
    {
        var words = string.Join(' ', Enumerable.Repeat("word", (BlogPost.WordsPerMinute * 2) + 1));

        Assert.Equal(3, BlogPost.EstimateReadingMinutes(words));
        Assert.Equal(3, Post(content: words).ReadingMinutes);
    }

    [Fact]
    public void Publishing_sets_the_date_once_and_unpublishing_clears_it()
    {
        var post = Post();

        post.Publish(Now.AddHours(1));
        post.Publish(Now.AddHours(2));
        Assert.Equal(Now.AddHours(1), post.PublishedAtUtc);
        Assert.True(post.IsPublished);

        post.Unpublish(Now.AddHours(3));
        Assert.False(post.IsPublished);
        Assert.Equal(Now.AddHours(3), post.UpdatedAtUtc);

        post.Publish(Now.AddHours(4));
        Assert.Equal(Now.AddHours(4), post.PublishedAtUtc);
    }

    [Fact]
    public void Pinning_does_not_count_as_an_update()
    {
        var post = Post();

        post.SetPinned(true);

        Assert.True(post.IsPinned);
        Assert.Equal(Now, post.UpdatedAtUtc);
    }

    [Fact]
    public void Changes_before_creation_are_rejected()
    {
        var post = Post();

        Assert.Throws<DomainValidationException>(() => post.Publish(Now.AddMinutes(-1)));
        Assert.Throws<DomainValidationException>(() =>
            post.UpdateDetails("T", Slug.Create("t"), "S", "C", "Cat", Now.AddMinutes(-1)));
    }

    [Theory]
    [InlineData("Żurek z grzybami", "zurek-z-grzybami")]
    [InlineData("Crème brûlée, für Straße", "creme-brulee-fur-strasse")]
    [InlineData("  Hello, World!  ", "hello-world")]
    [InlineData("Why I moved to .NET 10", "why-i-moved-to-net-10")]
    public void Slug_from_title_folds_accents(string title, string expected)
    {
        Assert.True(Slug.TryCreateFromTitle(title, out var slug));
        Assert.Equal(expected, slug.Value);
    }

    [Fact]
    public void Slug_from_a_long_title_is_cut_at_a_word_boundary()
    {
        var title = string.Join(' ', Enumerable.Repeat("abcdefghi", 20)); // 199 characters

        Assert.True(Slug.TryCreateFromTitle(title, out var slug));
        Assert.True(slug.Value.Length <= Slug.MaxLength);
        Assert.EndsWith("abcdefghi", slug.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("???")]
    public void Slug_from_a_title_without_letters_fails(string? title) =>
        Assert.False(Slug.TryCreateFromTitle(title, out _));
}
