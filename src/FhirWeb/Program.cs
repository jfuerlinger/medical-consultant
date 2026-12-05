using FhirData;
using FhirWeb;
using FhirWeb.Components;
using Microsoft.EntityFrameworkCore;

// Nur lesende Web-UI für die FHIR-Akte: statisches SSR mit Stream-Rendering, nur das Chat-Panel läuft interaktiv (Server).
// Nur localhost (launchSettings), kein Login.
var builder = WebApplication.CreateBuilder(args);

// Statische Assets (app.css, blazor.web.js) auch ohne Development-Umgebung aus dem Build-Output ausliefern,
// z. B. bei `dotnet run --no-launch-profile`; sonst fehlen sie bzw. kommen komprimiert leer an
builder.WebHost.UseStaticWebAssets();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// Basis-URL aus FHIR_URL (setzt der App Host), sonst der lokale HAPI. Ohne "/" am Ende fiele "fhir/" bei relativen URLs weg.
var fhirUrl = builder.Configuration["FHIR_URL"] is { Length: > 0 } configured ? configured : "http://localhost:8080/fhir/";
if (!fhirUrl.EndsWith('/')) fhirUrl += "/";

builder.Services.AddHttpClient("fhir", http =>
    {
        http.BaseAddress = new Uri(fhirUrl);
        http.Timeout = TimeSpan.FromSeconds(30);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/fhir+json");
    })
    .AddTypedClient((http, services) =>
    {
        var logger = services.GetRequiredService<ILogger<FhirClient>>();
        return new FhirClient(http, message => logger.LogInformation("{FhirRequest}", message));
    });
builder.Services.AddScoped<FhirRecords>();

// Chat-Panel: Ollama aus OLLAMA_URL (setzt der App Host); Timeout wie beim Konsolen-Agent.
// Agent:Model ist nur der Standard, solange auf der Einstellungsseite kein Modell gespeichert ist
var ollamaUrl = builder.Configuration["OLLAMA_URL"] is { Length: > 0 } ollamaConfigured ? ollamaConfigured : "http://localhost:11434";
var defaultModel = builder.Configuration["Agent:Model"] is { Length: > 0 } modelConfigured ? modelConfigured : "medgemma2:e4b";

builder.Services.AddHttpClient<OllamaClient>(http =>
{
    http.BaseAddress = new Uri(ollamaUrl);
    http.Timeout = TimeSpan.FromMinutes(10);
});
builder.Services.AddSingleton(new ChatSettings(ollamaUrl));
// Verlauf und Modellwahl in der Datenbank chat (ConnectionStrings:chatdb setzt der App Host), ohne Connection String
// im Arbeitsspeicher. Das Schema folgt den EF-Core-Migrations (src/FhirWeb/Migrations), angewendet beim ersten Zugriff
if (builder.Configuration.GetConnectionString("chatdb") is { Length: > 0 } chatDb)
{
    builder.Services.AddDbContextFactory<ChatDbContext>(o => o.UseNpgsql(chatDb));
    builder.Services.AddSingleton<IChatStore>(services =>
        new EfChatStore(services.GetRequiredService<IDbContextFactory<ChatDbContext>>(), db => db.Migrate()));
    builder.Services.AddSingleton<ISettingsStore>(services =>
        new EfSettingsStore(services.GetRequiredService<IDbContextFactory<ChatDbContext>>(), db => db.Migrate()));
}
else
{
    builder.Services.AddSingleton<IChatStore, InMemoryChatStore>();
    builder.Services.AddSingleton<ISettingsStore, InMemorySettingsStore>();
}
builder.Services.AddSingleton(services => new ModelSettings(
    services.GetRequiredService<ISettingsStore>(), defaultModel, services.GetRequiredService<ILogger<ModelSettings>>()));

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// Prüft das Antiforgery-Token des Formulars auf /settings (einziger schreibender Endpunkt, Schutz gegen CSRF)
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
