using Bazaar.Server.Gateway.Policy;
using Xunit;

namespace Bazaar.Contracts.Tests.Validation;

/// <summary>A validator anchored with <c>$</c> accepts a value with one trailing newline. These tests pin the <c>\z</c> anchor.</summary>
public sealed class TrailingNewlineTests
{
    [Fact]
    public void A_model_ref_with_a_trailing_newline_is_refused()
    {
        Assert.True(ModelRef.TryParse("openai:gpt-5", out _));
        Assert.False(ModelRef.TryParse("openai:gpt-5\n", out _));
    }
}
