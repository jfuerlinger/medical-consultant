using System.Text;
using FhirAgent;
using FhirData;

// ─── Kommandozeile ───────────────────────────────────────────────────────────
// dotnet run -- --question "Welche Diagnosen hat Maria Huber?"
// dotnet run -- --patient "Maria Huber" --models medgemma2:e4b,medgemma2:26b,gemma4:26b
// dotnet run                                   (interaktiv)
var opts = ParseArgs(args);
if (opts.ContainsKey("help")) { PrintHelp(); return 0; }

var models = Get("models", Get("model", "medgemma2:e4b")).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
var agentOptions = new AgentOptions(
    MaxIterations: int.Parse(Get("max-iterations", "8")),
    NumCtx: int.Parse(Get("num-ctx", "16384")),
    Temperature: double.Parse(Get("temperature", "0.1"), System.Globalization.CultureInfo.InvariantCulture),
    Think: opts.ContainsKey("think"));
Log.Verbose = opts.ContainsKey("verbose");

using var fhirHttp = new HttpClient { BaseAddress = new Uri(Url("fhir", "FHIR_URL", "http://localhost:8080/fhir/")), Timeout = TimeSpan.FromSeconds(60) };
fhirHttp.DefaultRequestHeaders.Accept.ParseAdd("application/fhir+json");
using var ollamaHttp = new HttpClient { BaseAddress = new Uri(Url("ollama", "OLLAMA_URL", "http://localhost:11434")), Timeout = TimeSpan.FromMinutes(10) };

var agent = new AgentLoop(new OllamaClient(ollamaHttp), new FhirTools(new FhirClient(fhirHttp, Log.Fhir)), agentOptions, new ConsoleAgentLog());
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// ─── Modi ────────────────────────────────────────────────────────────────────
List<string> questions;
if (opts.TryGetValue("patient", out var patient))
{
    questions =
    [
        $"Welche Diagnosen hat Patient {patient}?",
        $"Wie hat sich der HbA1c und der Blutdruck von Patient {patient} im letzten Jahr entwickelt?",
        $"Welche Medikamente nimmt Patient {patient} aktuell und passt das zu den Diagnosen?",
    ];
}
else if (opts.TryGetValue("question", out var question))
{
    questions = [question];
}
else
{
    // Interaktiver Modus mit dem ersten Modell
    Log.Info($"Interaktiver Modus mit {models[0]} (leere Eingabe beendet).");
    while (!cts.IsCancellationRequested)
    {
        Console.Write("\nFrage> ");
        var line = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(line)) break;
        await agent.RunAsync(models[0], line, cts.Token);
    }
    return 0;
}

var runs = new List<AgentRun>();
foreach (var model in models)
    foreach (var q in questions)
    {
        if (cts.IsCancellationRequested) break;
        runs.Add(await agent.RunAsync(model, q, cts.Token));
    }

PrintSummary(runs);
if (runs.Count > 1) WriteReport(runs, agentOptions);
return runs.All(r => r.Error is null) ? 0 : 1;

// ─── Helfer ──────────────────────────────────────────────────────────────────
string Get(string key, string fallback) => opts.TryGetValue(key, out var v) ? v : fallback;
string Url(string key, string envVar, string fallback) =>
    ServiceUrls.Resolve(opts.GetValueOrDefault(key), Environment.GetEnvironmentVariable(envVar), fallback);

static Dictionary<string, string> ParseArgs(string[] args)
{
    var result = new Dictionary<string, string>();
    for (var i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--")) continue;
        var key = args[i][2..];
        var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--");
        result[key] = hasValue ? args[++i] : "true";
    }
    return result;
}

static void PrintSummary(List<AgentRun> runs)
{
    Log.Header("Zusammenfassung");
    Log.Info($"{"Modell",-20} {"Iter",4} {"Tools",5} {"Tok in",7} {"Tok out",7} {"Zeit",7}  Frage / Status");
    foreach (var r in runs)
        Log.Info($"{r.Model,-20} {r.Iterations,4} {r.ToolCalls,5} {r.PromptTokens,7} {r.OutputTokens,7} {r.Duration.TotalSeconds,6:F0}s  " +
                 $"{Short(r.Question, 50)}{(r.Error is null ? "" : "  ⚠ " + r.Error)}");
}

static void WriteReport(List<AgentRun> runs, AgentOptions options)
{
    var dir = Path.Combine(FindRepoRoot(), "results");
    Directory.CreateDirectory(dir);
    var path = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}.md");

    var sb = new StringBuilder();
    sb.AppendLine($"# Modellvergleich {DateTime.Now:yyyy-MM-dd HH:mm}");
    sb.AppendLine($"\nOptionen: {options}\n");
    sb.AppendLine("| Modell | Frage | Iterationen | Tool-Calls | Tokens in/out | Zeit |");
    sb.AppendLine("|---|---|---|---|---|---|");
    foreach (var r in runs)
        sb.AppendLine($"| {r.Model} | {Short(r.Question, 60)} | {r.Iterations} | {r.ToolCalls} | {r.PromptTokens}/{r.OutputTokens} | {r.Duration.TotalSeconds:F0} s |");

    foreach (var group in runs.GroupBy(r => r.Question))
    {
        sb.AppendLine($"\n## {group.Key}");
        foreach (var r in group)
            sb.AppendLine($"\n### {r.Model}\n\n{r.Answer ?? $"**Fehler:** {r.Error}"}");
    }

    File.WriteAllText(path, sb.ToString());
    Log.Info($"\nReport: {path}");
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) dir = dir.Parent;
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}

static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

static void PrintHelp() => Console.WriteLine("""
    FhirAgent – MedGemma Tool-Calling gegen HAPI FHIR

      --question "<text>"        Einzelne Frage stellen
      --patient "<name>"         Die 3 Standard-Testfragen für diesen Patienten
      --model <name>             Modell (Default: medgemma2:e4b)
      --models a,b,c             Mehrere Modelle nacheinander (Vergleich + Markdown-Report in results/)
      --max-iterations <n>       Schutz gegen Endlosschleifen (Default: 8)
      --num-ctx <n>              Kontextfenster für Ollama (Default: 16384)
      --temperature <x>          Default: 0.1
      --think                    Thinking-Modus des Modells aktivieren
      --verbose                  Tool-Ergebnisse ungekürzt loggen
      --fhir <url>               Env: FHIR_URL, Default: http://localhost:8080/fhir/
      --ollama <url>             Env: OLLAMA_URL, Default: http://localhost:11434
    Ohne --question/--patient: interaktiver Modus.
    """);
