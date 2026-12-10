using System.Net;
using System.Text;
using AurionCal.Api.Services;
using Microsoft.Extensions.Configuration;

namespace AurionCal.Tests.Mauria;

public class MauriaClientTests
{
    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static MauriaClient Client(StubHandler handler) => new(
        new HttpClient(handler),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiSettings:BaseUrl"] = "http://mauria.test" }).Build());

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    public async Task AServerError_IsATechnicalFailure(int status)
    {
        var client = Client(new StubHandler((HttpStatusCode)status, "<html>Bad gateway</html>"));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetPlanningAsync(TestData.School(), "a@junia.com", "pw"));
    }

    [Fact]
    public async Task SuccessFalse_IsReturnedAsAnAnswer_NotThrown()
    {
        var client = Client(new StubHandler(HttpStatusCode.OK, "{\"success\":false,\"data\":null}"));

        var result = await client.GetPlanningAsync(TestData.School(), "a@junia.com", "pw");

        Assert.False(result.Success);
    }

    [Fact]
    public async Task AClientErrorWithAJsonBody_IsStillAnAnswerAboutTheCredentials()
    {
        var client = Client(new StubHandler(HttpStatusCode.Unauthorized, "{\"success\":false}"));

        var result = await client.GetPlanningAsync(TestData.School(), "a@junia.com", "pw");

        Assert.False(result.Success);
    }

    [Fact]
    public async Task APlanning_IsParsed_AndTheSchoolUrlIsSentToMauria()
    {
        var handler = new StubHandler(HttpStatusCode.OK,
            "{\"success\":true,\"data\":[{\"id\":\"e1\",\"title\":\"Salle A1\",\"start\":\"2026-12-11T08:00:00+0100\"," +
            "\"end\":\"2026-12-11T10:00:00+0100\",\"allDay\":false,\"editable\":false,\"className\":\"TD\"}]}");
        var client = Client(handler);

        var result = await client.GetPlanningAsync(TestData.School(), "a@junia.com", "pw");

        var evt = Assert.Single(result.Data!);
        Assert.Equal("e1", evt.Id);
        Assert.Equal(TimeSpan.FromHours(1), evt.Start.Offset);
        Assert.Contains("\"baseUrl\":\"https://aurion.example.com\"", handler.LastRequestBody);
    }
}
