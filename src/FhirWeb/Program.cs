using FhirData;
using FhirWeb.Components;

// Nur lesende Web-UI für die FHIR-Akte: statisches SSR mit Stream-Rendering, nur localhost (launchSettings), kein Login.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();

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

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.MapStaticAssets();
app.MapRazorComponents<App>();

app.Run();
