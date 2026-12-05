using FhirData;

namespace FhirAgent;

/// <summary>Bildet die Ereignisse des Agent-Loops auf die Konsolen-Ausgabe ab, inkl. Kürzung (außer mit --verbose).</summary>
public sealed class ConsoleAgentLog : IAgentLog
{
    public void Header(string text) => Log.Header(text);
    public void Llm(string text) => Log.Llm(text);
    public void Thinking(string text) => Log.Thinking(Log.Preview(text, 600));
    public void ToolCall(string text) => Log.ToolCall(text);
    public void ToolResult(string output) => Log.ToolResult($"{output.Length} Zeichen: {Log.Preview(output)}");
    public void Answer(string text) => Log.Answer(text);
    public void Warn(string text) => Log.Warn(text);
}
