namespace FhirWeb;

/// <summary>Einheitlicher Umgang mit FHIR-Fehlern: generischer Text auf der Seite, Details nur im Server-Log.</summary>
public static class FhirErrors
{
    public const string Message = "Daten konnten nicht geladen werden (FHIR-Server nicht erreichbar oder Fehler).";

    /// <summary>Server nicht erreichbar, Nicht-2xx-Antwort (InvalidOperationException aus FhirClient) oder Timeout.</summary>
    public static bool IsFhirError(Exception ex) =>
        ex is HttpRequestException or InvalidOperationException or TaskCanceledException;
}
