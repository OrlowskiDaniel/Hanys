using Hanys.Application.Common;
using Hanys.Domain.ValueObjects;

namespace Hanys.UnitTests.Application;

/// <summary>How expected failures are described before the presentation layer maps them to HTTP.</summary>
public sealed class ErrorTests
{
    [Fact]
    public void Each_factory_sets_its_error_type()
    {
        Assert.Equal(ErrorType.NotFound, Error.NotFound("x.not_found", "Missing.").Type);
        Assert.Equal(ErrorType.Conflict, Error.Conflict("x.conflict", "Taken.").Type);
        Assert.Equal(ErrorType.Unavailable, Error.Unavailable("x.unavailable", "Down.").Type);
    }

    [Fact]
    public void A_validation_error_has_a_fixed_code_and_carries_the_fields()
    {
        var fields = new Dictionary<string, string[]> { ["name"] = ["Name is required."] };

        var error = Error.Validation(fields);

        Assert.Equal("validation_failed", error.Code);
        Assert.Equal(ErrorType.Validation, error.Type);
        Assert.Same(fields, error.Fields);
    }

    [Fact]
    public void Non_validation_errors_carry_no_fields() =>
        Assert.Null(Error.NotFound("x", "y").Fields);

    [Fact]
    public void Errors_compare_by_value()
    {
        // Records: tests and callers can compare a returned error with the expected one.
        Assert.Equal(Error.Conflict("x", "y"), Error.Conflict("x", "y"));
        Assert.NotEqual(Error.Conflict("x", "y"), Error.NotFound("x", "y"));
    }
}

public sealed class ResultConversionTests
{
    [Fact]
    public void A_plain_result_can_succeed_or_fail()
    {
        var success = Result.Success();
        Result failure = Error.Conflict("x", "y");

        Assert.True(success.IsSuccess);
        Assert.False(failure.IsSuccess);
        Assert.Equal("x", failure.Error.Code);
    }

    [Fact]
    public void A_typed_failure_requires_an_error() =>
        Assert.Throws<ArgumentNullException>(() => Result<int>.Failure(null!));

    [Fact]
    public void Reading_a_failed_value_names_the_error_code()
    {
        Result<string> result = Error.NotFound("project.not_found", "Missing.");

        var exception = Assert.Throws<InvalidOperationException>(() => result.Value);

        Assert.Contains("project.not_found", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_reference_value_is_still_a_success()
    {
        var result = Result<string?>.Success(null);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value);
    }
}

public sealed class ValidationErrorsTests
{
    [Fact]
    public void Starts_without_errors() =>
        Assert.False(new ValidationErrors().HasErrors);

    [Fact]
    public void Collects_every_message_per_field()
    {
        var errors = new ValidationErrors();

        errors.Add("name", "Name is required.");
        errors.Add("name", "Name is odd.");
        errors.Add("slug", "Slug is taken.");

        var fields = errors.ToError().Fields!;
        Assert.True(errors.HasErrors);
        Assert.Equal(["Name is required.", "Name is odd."], fields["name"]);
        Assert.Equal(["Slug is taken."], fields["slug"]);
    }

    [Fact]
    public void Field_names_are_case_sensitive()
    {
        // Keys are camelCase request properties; "Name" and "name" are different fields.
        var errors = new ValidationErrors();
        errors.Add("name", "a");
        errors.Add("Name", "b");

        Assert.Equal(2, errors.ToError().Fields!.Count);
    }

    [Theory]
    [InlineData(null, "Name is required.")]
    [InlineData("   ", "Name is required.")]
    [InlineData("abcdef", "Name must be at most 5 characters.")]
    public void RequiredText_reports_missing_or_overlong_text(string? value, string expected)
    {
        var errors = new ValidationErrors();

        errors.RequiredText("name", value, 5, "Name");

        Assert.Equal([expected], errors.ToError().Fields!["name"]);
    }

    [Fact]
    public void RequiredText_measures_the_trimmed_text()
    {
        var errors = new ValidationErrors();

        errors.RequiredText("name", "  abcde  ", 5, "Name");

        Assert.False(errors.HasErrors);
    }

    [Fact]
    public void Capture_turns_a_domain_rule_violation_into_a_field_error()
    {
        var errors = new ValidationErrors();

        var slug = errors.Capture("slug", () => (object)Slug.Create("Not a slug!"));

        Assert.Null(slug);
        Assert.Single(errors.ToError().Fields!["slug"]);
    }

    [Fact]
    public void Capture_returns_the_value_when_the_rule_holds()
    {
        var errors = new ValidationErrors();

        var slug = errors.Capture("slug", () => (object)Slug.Create("home-server"));

        Assert.Equal(Slug.Create("home-server"), slug);
        Assert.False(errors.HasErrors);
    }

    [Fact]
    public void Capture_lets_programming_errors_through()
    {
        // Only domain rule violations are the caller's fault; anything else is a bug.
        var errors = new ValidationErrors();

        Assert.Throws<InvalidOperationException>(() => errors.Capture<object>("slug", () => throw new InvalidOperationException()));
        Assert.False(errors.HasErrors);
    }

    [Fact]
    public void The_error_is_a_snapshot()
    {
        var errors = new ValidationErrors();
        errors.Add("name", "a");
        var error = errors.ToError();

        errors.Add("name", "b");

        Assert.Equal(["a"], error.Fields!["name"]);
    }
}
