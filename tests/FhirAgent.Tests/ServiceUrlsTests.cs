namespace FhirAgent.Tests;

/// <summary>Tests für die Vorrangregel der Basis-URLs: CLI vor Umgebungsvariable vor Default.</summary>
public class ServiceUrlsTests
{
    const string Default = "http://localhost:8080/fhir/";
    const string Env = "http://hapi.env:8080/fhir/";
    const string Cli = "http://hapi.cli:8080/fhir/";

    [Fact]
    public void Resolve_NothingSet_ReturnsDefault() =>
        Assert.Equal(Default, ServiceUrls.Resolve(null, null, Default));

    [Fact]
    public void Resolve_EnvSet_EnvBeatsDefault() =>
        Assert.Equal(Env, ServiceUrls.Resolve(null, Env, Default));

    [Fact]
    public void Resolve_CliAndEnvSet_CliBeatsEnv() =>
        Assert.Equal(Cli, ServiceUrls.Resolve(Cli, Env, Default));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_EmptyEnv_ReturnsDefault(string env) =>
        Assert.Equal(Default, ServiceUrls.Resolve(null, env, Default));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_EmptyCli_FallsBackToEnv(string cli) =>
        Assert.Equal(Env, ServiceUrls.Resolve(cli, Env, Default));
}
