using System.Text.Json.Nodes;
using FluentAssertions;

namespace DocLensMcp.Tests;

// Typed argument access for every tool. The messages below are the exact text
// a caller sees inside a -32602 response, so they are part of the contract.
public class ToolArgumentsTests
{
    private static ToolArguments Params(string json) => new(JsonNode.Parse(json)!.AsObject(), "t");

    [Fact]
    public void Required_ReturnsThePresentValue()
    {
        Params("""{"x":"v"}""").Required<string>("x").Should().Be("v");
        Params("""{"n":7}""").Required<int>("n").Should().Be(7);
    }

    [Fact]
    public void Required_MissingNamesTheParameterAndTheTool()
    {
        var p = Params("""{"other":"v"}""");

        var act = () => p.Required<string>("x");

        act.Should().Throw<InvalidToolArgumentException>()
            .Which.Message.Should().Be("Missing required parameter 'x' for tool 't'");
    }

    [Fact]
    public void Required_WrongTypeSaysWhichParameterAndTool()
    {
        var p = Params("""{"x":5}""");

        var act = () => p.Required<string>("x");

        act.Should().Throw<InvalidToolArgumentException>()
            .Which.Message.Should().StartWith("Parameter 'x' for tool 't' has wrong type");
    }

    [Fact]
    public void Optional_IsNullWhenAbsentAndTypedWhenPresent()
    {
        Params("""{}""").Optional<string>("x").Should().BeNull();
        Params("""{"other":"v"}""").Optional<string>("x").Should().BeNull();
        Params("""{"x":"v"}""").Optional<string>("x").Should().Be("v");
    }

    [Fact]
    public void OptionalStruct_IsNullWhenAbsentAndTypedWhenPresent()
    {
        Params("""{}""").OptionalStruct<int>("n").Should().BeNull();
        Params("""{"n":7}""").OptionalStruct<int>("n").Should().Be(7);
        Params("""{"n":0}""").OptionalStruct<int>("n").Should().Be(0, "zero is a value, not an absence");

        var p = Params("""{"n":"seven"}""");
        var act = () => p.OptionalStruct<int>("n");
        act.Should().Throw<InvalidToolArgumentException>()
            .Which.Message.Should().StartWith("Parameter 'n' for tool 't' has wrong type");
    }

    [Fact]
    public void OptionalWithFallback_IsTheValueOrTheFallback()
    {
        Params("""{}""").Optional("detail", "concise").Should().Be("concise");
        Params("""{"detail":"full"}""").Optional("detail", "concise").Should().Be("full");
    }

    [Fact]
    public void ToolName_IsTheOneItWasConstructedWith()
    {
        Params("""{}""").ToolName.Should().Be("t");
        new ToolArguments(JsonNode.Parse("""{}""")!.AsObject(), "search").ToolName.Should().Be("search");
    }

    [Fact]
    public void NullArguments_LookLikeEveryParameterIsAbsent()
    {
        var p = new ToolArguments(null, "t");

        p.Optional<string>("x").Should().BeNull();
        p.OptionalStruct<int>("n").Should().BeNull();
        p.Optional("detail", "concise").Should().Be("concise");

        var act = () => p.Required<string>("x");
        act.Should().Throw<InvalidToolArgumentException>()
            .Which.Message.Should().Be("Missing required parameter 'x' for tool 't'");
    }
}
