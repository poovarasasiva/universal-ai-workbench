using FluentAssertions;
using UniversalAIWorkbench.Domain.Common;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Common;

public class ResultTests
{
    [Fact]
    public void Success_ExposesValue()
    {
        Result<int> result = 42;

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(42);
        result.Error.Should().BeNull();
    }

    [Fact]
    public void Failure_ThrowsOnValueAccess()
    {
        Result<int> result = Error.Forbidden("tool.denied", "Not allowed.");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.Forbidden);

        var act = () => result.Value;
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Map_SkipsProjection_OnFailure()
    {
        Result<int> result = Error.NotFound("order.missing", "No such order.");

        var mapped = result.Map(value => value * 2);

        mapped.IsSuccess.Should().BeFalse();
        mapped.Error!.Code.Should().Be("order.missing");
    }
}
