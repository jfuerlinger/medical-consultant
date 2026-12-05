using System.Net;
using System.Text;
using System.Text.Json;

namespace FhirAgent.Tests;

/// <summary>Tests für die Modellliste von Ollama (GET /api/tags) gegen einen gefälschten Server.</summary>
public class OllamaModelListTests
{
    /// <summary>Gefälschtes Ollama für GET /api/tags: fester Statuscode und Body oder nicht erreichbar.</summary>
    sealed class FakeTagsHandler(HttpStatusCode status, string body, bool unreachable = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/tags", request.RequestUri!.AbsolutePath);
            if (unreachable) throw new HttpRequestException("Connection refused (ollama.test:11434)");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static OllamaClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://ollama.test:11434") });

    [Fact]
    public async Task ListModels_ParsesNames()
    {
        var client = Client(new FakeTagsHandler(HttpStatusCode.OK, """
            {"models":[
              {"name":"medgemma2:e4b","model":"medgemma2:e4b","size":123},
              {"name":"llama3.2:latest","model":"llama3.2:latest","size":456}
            ]}
            """));

        Assert.Equal(["medgemma2:e4b", "llama3.2:latest"], await client.ListModelsAsync(default));
    }

    [Fact]
    public async Task ListModels_NoModels_IsEmpty()
    {
        var client = Client(new FakeTagsHandler(HttpStatusCode.OK, """{"models":[]}"""));

        Assert.Empty(await client.ListModelsAsync(default));
    }

    [Fact]
    public async Task ListModels_Unreachable_Throws()
    {
        var client = Client(new FakeTagsHandler(HttpStatusCode.OK, "", unreachable: true));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.ListModelsAsync(default));
    }

    [Fact]
    public async Task ListModels_ServerError_ThrowsOllamaException()
    {
        var client = Client(new FakeTagsHandler(HttpStatusCode.InternalServerError, """{"error":"kaputt"}"""));

        var ex = await Assert.ThrowsAsync<OllamaException>(() => client.ListModelsAsync(default));
        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
    }

    [Fact]
    public async Task ListModels_ResponseWithoutModels_ThrowsJsonException()
    {
        var client = Client(new FakeTagsHandler(HttpStatusCode.OK, "{}"));

        await Assert.ThrowsAsync<JsonException>(() => client.ListModelsAsync(default));
    }
}
