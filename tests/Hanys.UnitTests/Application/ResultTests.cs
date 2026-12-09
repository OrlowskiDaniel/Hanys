using Hanys.Application.Common;

namespace Hanys.UnitTests.Application;

public sealed class ResultTests
{
    [Fact]
    public void Success_exposes_the_value()
    {
        Result<int> result = 42;

        Assert.True(result.IsSuccess);
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public void Failure_exposes_the_error_and_guards_the_value()
    {
        Result<int> result = Error.NotFound("thing.not_found", "Missing.");

        Assert.False(result.IsSuccess);
        Assert.Equal("thing.not_found", result.Error.Code);
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }

    [Fact]
    public void Failure_requires_an_error() =>
        Assert.Throws<ArgumentNullException>(() => Result.Failure(null!));
}
