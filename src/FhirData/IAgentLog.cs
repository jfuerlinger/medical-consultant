namespace FhirData;

/// <summary>
/// Ereignisse des Agent-Loops (z. B. für die Konsole). Der Loop übergibt immer die vollen Texte;
/// Kürzen ist Sache der Implementierung.
/// </summary>
public interface IAgentLog
{
    void Header(string text);
    void Llm(string text);
    void Thinking(string text);
    void ToolCall(string text);
    void ToolResult(string output);
    void Answer(string text);
    void Warn(string text);
}

/// <summary>Standard: verwirft alle Ereignisse.</summary>
public sealed class NullAgentLog : IAgentLog
{
    public static readonly NullAgentLog Instance = new();

    public void Header(string text) { }
    public void Llm(string text) { }
    public void Thinking(string text) { }
    public void ToolCall(string text) { }
    public void ToolResult(string output) { }
    public void Answer(string text) { }
    public void Warn(string text) { }
}
