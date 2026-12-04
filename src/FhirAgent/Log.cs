namespace FhirAgent;

/// <summary>Farbige, gut lesbare Konsolen-Ausgabe für Agent-Loop, Tool-Calls und FHIR-Requests.</summary>
public static class Log
{
    static readonly Lock Gate = new();

    public static bool Verbose { get; set; }

    public static void Header(string text) => Write(ConsoleColor.White, $"\n══════ {text} ══════");
    public static void Llm(string text) => Write(ConsoleColor.Cyan, $"  [LLM]        {text}");
    public static void Thinking(string text) => Write(ConsoleColor.DarkGray, $"  [THINKING]   {Indent(text)}");
    public static void ToolCall(string text) => Write(ConsoleColor.Yellow, $"  [TOOL CALL]  {text}");
    public static void Fhir(string text) => Write(ConsoleColor.Magenta, $"    [FHIR]     {text}");
    public static void ToolResult(string text) => Write(ConsoleColor.DarkYellow, $"  [TOOL RES]   {text}");
    public static void Answer(string text) => Write(ConsoleColor.Green, $"\n[ANTWORT]\n{text}\n");
    public static void Warn(string text) => Write(ConsoleColor.Red, $"  [WARN]       {text}");
    public static void Info(string text) => Write(ConsoleColor.Gray, text);

    /// <summary>Kürzt lange Texte für die Konsole, außer im Verbose-Modus.</summary>
    public static string Preview(string text, int max = 300) =>
        Verbose || text.Length <= max ? text : text[..max] + $" … (+{text.Length - max} Zeichen)";

    static string Indent(string text) => text.Trim().Replace("\n", "\n               ");

    static void Write(ConsoleColor color, string text)
    {
        lock (Gate)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ResetColor();
        }
    }
}
