using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// Schema⇄operation parity: for every published tool, the set of parameters the operation READS must
// exactly equal the set its schema DECLARES. Each tool is handed arguments that record every name it
// asks for and answer nothing; an operation reads its arguments before the sync gate runs, so the
// recorded read set is complete even though the unloaded session fails fast.
public class ToolSchemaParityTests
{
    [Fact]
    public async Task EveryTool_ReadsExactlyTheParametersItsSchemaDeclares()
    {
        using var tools = new TestTools(new DocLensConfig());
        var registry = new ToolRegistry(tools.ToolSet.Operations);
        var schemas = TestCorpus.ParseJsonArray(JsonSerializer.Serialize(registry.BuildToolSchemas(), Json.WireOptions));
        schemas.Count.Should().Be(registry.Definitions.Count, "every published tool must be probed");

        var failures = new List<string>();

        foreach (var tool in schemas)
        {
            var name = tool["name"]!.Value<string>()!;
            // A tool that publishes no inputSchema.properties fails here by name rather than being
            // compared against an empty set.
            tool["inputSchema"].Should().NotBeNull($"tool '{name}' must publish an inputSchema");
            var properties = tool["inputSchema"]!["properties"];
            properties.Should().NotBeNull($"tool '{name}' must publish inputSchema.properties");
            var declared = ((JObject)properties!).Properties().Select(prop => prop.Name).ToHashSet(StringComparer.Ordinal);

            var probe = new RecordingArguments(name);
            try
            {
                using var budget = new CallBudget(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan, TimeProvider.System);
                await registry.DispatchAsync(name, probe, budget);
            }
            catch
            {
                // Expected: an unloaded session rejects the call after the read-set is recorded.
            }
            var recorded = probe.Read;

            var undeclared = recorded.Except(declared).OrderBy(n => n).ToList();
            var unread = declared.Except(recorded).OrderBy(n => n).ToList();
            if (undeclared.Count > 0)
                failures.Add($"{name}: dispatcher reads parameters the schema does not declare: {string.Join(", ", undeclared)}");
            if (unread.Count > 0)
                failures.Add($"{name}: schema declares parameters the dispatcher never reads: {string.Join(", ", unread)}");
        }

        failures.Should().BeEmpty("every tool's schema and dispatch arm must agree on the parameter set:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void EveryDefinition_NameMatchesItsSchemaName()
    {
        foreach (var definition in TestRegistry.Definitions)
        {
            var schema = TestCorpus.ParseJson(JsonSerializer.Serialize(definition.Schema, Json.WireOptions));
            schema["name"]!.Value<string>().Should().Be(definition.Name,
                "the record's dispatch name and its schema's published name must be the same tool");
        }
    }

    [Fact]
    public void ReadOnlyFlags_MatchWhatTheToolsDo()
    {
        var byName = TestRegistry.Definitions.ToDictionary(d => d.Name, d => d.ReadOnly);
        byName.Keys.Should().BeEquivalentTo(new[] { "map", "search", "load_corpus", "get", "health_check" });
        byName["load_corpus"].Should().BeFalse("it creates or updates the index");
        foreach (var readOnly in new[] { "map", "search", "get", "health_check" })
            byName[readOnly].Should().BeTrue(readOnly);
    }

    [Fact]
    public void EverySchema_DeclaresRequiredParametersThatExist()
    {
        foreach (var definition in TestRegistry.Definitions)
        {
            var schema = TestCorpus.ParseJson(JsonSerializer.Serialize(definition.Schema, Json.WireOptions));
            var properties = (schema["inputSchema"]!["properties"] as JObject)!.Properties().Select(p => p.Name).ToHashSet();
            var required = schema["inputSchema"]!["required"]?.Values<string>().Select(v => v!).ToList() ?? new List<string>();
            required.Should().BeSubsetOf(properties, $"{definition.Name} must not require an undeclared parameter");
            schema["description"]!.Value<string>()!.Length.Should().BeInRange(40, 400,
                $"{definition.Name}'s description must be a terse agent-facing sentence or two");
        }
    }
}
