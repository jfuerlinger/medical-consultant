// Aspire App Host: PostgreSQL + HAPI FHIR (R4) als Container, Ollama extern auf dem Host,
// FhirWeb automatisch, FhirAgent auf Knopfdruck im Dashboard. Start: `aspire run` im Repo-Root.
// DashboardApplicationName: Anzeigename in Kopfzeile und Browser-Tab des Dashboards
var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
{
    Args = args,
    DashboardApplicationName = "Medical Consultant"
});

// DB-Zugangsdaten aus user-secrets (Parameters:postgres-user / Parameters:postgres-password)
var dbUser = builder.AddParameter("postgres-user", secret: true);
var dbPassword = builder.AddParameter("postgres-password", secret: true);

var postgres = builder.AddPostgres("postgres", dbUser, dbPassword)
    .WithDataVolume("medical-consultant-pgdata")
    // pgAdmin zum Nachsehen in den Datenbanken, Link im Dashboard bei der Ressource postgres
    .WithPgAdmin();
var hapiDb = postgres.AddDatabase("hapidb", databaseName: "hapi");
// Chat-Verlauf der Web-UI, eigene Datenbank neben hapi
var chatDb = postgres.AddDatabase("chatdb", databaseName: "chat");

var hapi = builder.AddContainer("hapi", "hapiproject/hapi", "latest")
    .WithHttpEndpoint(port: 8080, targetPort: 8080, name: "http")
    .WithHttpHealthCheck("/fhir/metadata", endpointName: "http")
    .WithEnvironment("SPRING_DATASOURCE_URL", hapiDb.Resource.JdbcConnectionString)
    .WithEnvironment("SPRING_DATASOURCE_USERNAME", dbUser)
    .WithEnvironment("SPRING_DATASOURCE_PASSWORD", dbPassword)
    .WithEnvironment("SPRING_DATASOURCE_DRIVER_CLASS_NAME", "org.postgresql.Driver")
    .WithEnvironment("SPRING_JPA_PROPERTIES_HIBERNATE_DIALECT", "ca.uhn.fhir.jpa.model.dialect.HapiFhirPostgresDialect")
    .WithEnvironment("SPRING_JPA_PROPERTIES_HIBERNATE_SEARCH_ENABLED", "false")
    .WithEnvironment("HAPI_FHIR_FHIR_VERSION", "R4")
    .WaitFor(hapiDb);

// Ollama läuft nativ auf dem Host (Metal), nicht als Container
var ollama = builder.AddExternalService("ollama", "http://localhost:11434");

// Ohne Konsole: stellt die Frage aus Parameters:agent-question (appsettings.json) und beendet sich
var agentQuestion = builder.AddParameter("agent-question");

builder.AddDotnetProject("fhir-agent", "../FhirAgent/FhirAgent.csproj")
    .WithExplicitStart()
    .WithReference(ollama)
    .WaitFor(hapi)
    .WithEnvironment("FHIR_URL", ReferenceExpression.Create($"{hapi.GetEndpoint("http")}/fhir/"))
    .WithEnvironment("OLLAMA_URL", ollama)
    .WithArgs("--question", agentQuestion);

// Nur lesende Web-UI (http://localhost:5280 laut launchSettings), startet, sobald HAPI healthy ist.
// Kein WaitFor(ollama): fehlt Ollama, meldet das Chat-Panel den Fehler. Der Verlauf liegt in chatdb (ConnectionStrings__chatdb)
builder.AddDotnetProject("fhir-web", "../FhirWeb/FhirWeb.csproj")
    .WithReference(ollama)
    .WithReference(chatDb)
    .WaitFor(hapi)
    .WaitFor(chatDb)
    .WithEnvironment("FHIR_URL", ReferenceExpression.Create($"{hapi.GetEndpoint("http")}/fhir/"))
    .WithEnvironment("OLLAMA_URL", ollama);

builder.Build().Run();
