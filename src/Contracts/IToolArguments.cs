namespace DocLensMcp.Contracts;

/// <summary>
/// One tool call's arguments as an operation reads them: by name, typed, and nothing else.
/// <see cref="ToolArguments"/> is the production implementation; the interface lets a test supply
/// its own, such as the schema-parity test that records every name an operation asks for.
/// </summary>
internal interface IToolArguments
{
    string ToolName { get; }

    T Required<T>(string name);

    T? Optional<T>(string name) where T : class;

    T? OptionalStruct<T>(string name) where T : struct;

    string Optional(string name, string fallback);
}
