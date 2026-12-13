using FluentAssertions;
using Log4YM.Server.Services;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services;

[Trait("Category", "Unit")]
public class ThinkBlockFilterTests
{
    [Theory]
    [InlineData("Plain answer", "Plain answer")]
    [InlineData("<think>hmm</think>Answer", "Answer")]
    [InlineData("<think>\nhmm\n</think>\n\nAnswer", "Answer")]
    [InlineData("<THINK>hmm</Think> Answer", "Answer")]
    [InlineData("Before <think>x</think>after", "Before after")]
    [InlineData("<think>unfinished reasoning", "")]
    [InlineData("a < b and c <t", "a < b and c <t")]
    [InlineData("", "")]
    public void Strip_RemovesThinkBlocks(string input, string expected)
    {
        ThinkBlockFilter.Strip(input).Should().Be(expected);
    }

    [Fact]
    public void Push_HandlesTagsSplitAcrossEveryCharacter()
    {
        const string text = "<think>reasoning</think>\n\nThe answer is <b>42</b>.";
        var filter = new ThinkBlockFilter();

        var output = string.Concat(text.Select(c => filter.Push(c.ToString()))) + filter.Flush();

        output.Should().Be("The answer is <b>42</b>.");
    }

    [Fact]
    public void Push_HoldsBackOnlyAPossibleTagStart()
    {
        var filter = new ThinkBlockFilter();

        filter.Push("Hello <thi").Should().Be("Hello ");
        filter.Push("s is fine").Should().Be("<this is fine");
        filter.Flush().Should().BeEmpty();
    }
}
