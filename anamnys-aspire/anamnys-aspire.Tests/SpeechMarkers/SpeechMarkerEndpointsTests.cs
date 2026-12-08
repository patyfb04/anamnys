using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Anamnys.Server.SpeechMarkers;
using Anamnys.Tests.Auth;
using FluentAssertions;

namespace Anamnys.Tests.SpeechMarkers;

// design/specs/2026-12-04-speech-markers-design.md §6: 401 before anything, 400 for an unknown kind or a threshold outside 3..30
// (checked before any read), no-store on every answer, and the shape of each body (the pure mapping functions).
[Collection(SharedAppHostCollection.Name)]
public class SpeechMarkerEndpointsTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Json(object? body) => JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Theory]
    [InlineData("GET", "/api/phi/notes/{0}/speech-markers")]
    [InlineData("GET", "/api/phi/patients/{0}/speech-markers?kind=long_pause_count")]
    [InlineData("GET", "/api/phi/settings/speech")]
    [InlineData("PUT", "/api/phi/settings/speech")]
    public async Task SpeechMarkers_WithoutSession_Return401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);

        // Act
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), string.Format(path, Guid.NewGuid()))
        {
            Content = method == "PUT" ? JsonContent.Create(new { pauseSeconds = 10 }) : null,
        }, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task InvalidKindOrPause_WithSession_Return400WithTheCodeAndNoStore()
    {
        // Arrange
        using var session = await BrowserSession.LoginAsync(
            ProviderBaseAddress, "/provider/", "provider", "dev.provider@anamnys.local", "DevProvider!2026", Ct);
        var requests = new[]
        {
            (new HttpRequestMessage(HttpMethod.Get, $"/api/phi/patients/{Guid.NewGuid()}/speech-markers?kind=anxiety"), "invalid_kind"),
            (new HttpRequestMessage(HttpMethod.Get, $"/api/phi/patients/{Guid.NewGuid()}/speech-markers"), "invalid_kind"),
            (new HttpRequestMessage(HttpMethod.Put, "/api/phi/settings/speech") { Content = JsonContent.Create(new { pauseSeconds = 2 }) }, "invalid_pause"),
            (new HttpRequestMessage(HttpMethod.Put, "/api/phi/settings/speech") { Content = JsonContent.Create(new { pauseSeconds = 31 }) }, "invalid_pause"),
            (new HttpRequestMessage(HttpMethod.Put, "/api/phi/settings/speech") { Content = JsonContent.Create(new { }) }, "invalid_pause"),
        };

        foreach (var (request, code) in requests)
        {
            // Act
            using var response = await session.SendAsync(request, Ct);

            // Assert
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, request.RequestUri!.ToString());
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString().Should().Be(code);
        }
    }

    [Fact]
    public void NoteResponse_RowsWithAndWithoutBaseline_HaveTheContractShape()
    {
        // Arrange
        var markers = new NoteSpeechMarkers(
            [
                new NoteSpeechMarker(SpeechMarkerKinds.LongPauseCount, 7m, SpeechAttribution.None, 8, new SpeechBaseline(2m, 5)),
                new NoteSpeechMarker(SpeechMarkerKinds.SpeechRateWpm, 140.5m, SpeechAttribution.Channels, 8, null),
            ], null);

        // Act
        var response = SpeechMarkerEndpoints.NoteResponse(markers);

        // Assert
        response.Status.Should().Be(200);
        Json(response.Body).Should().Be(
            """{"items":[{"kind":"long_pause_count","value":7,"attribution":"none","thresholdSeconds":8,"baseline":{"mean":2,"count":5}},"""
            + """{"kind":"speech_rate_wpm","value":140.5,"attribution":"channels","thresholdSeconds":8,"baseline":null}],"reason":null}""");
    }

    [Fact]
    public void NoteResponse_WithoutRowsOrForeign_ReasonOr404()
    {
        // Act
        var empty = SpeechMarkerEndpoints.NoteResponse(new NoteSpeechMarkers([], "too_short"));
        var foreign = SpeechMarkerEndpoints.NoteResponse(null);

        // Assert
        Json(empty.Body).Should().Be("""{"items":[],"reason":"too_short"}""");
        foreign.Should().Be((404, (object?)null));
    }

    [Fact]
    public void SeriesAndSettingsResponses_HaveTheContractShape()
    {
        // Arrange
        var note = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var at = new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.Zero);

        // Act
        var series = SpeechMarkerEndpoints.SeriesResponse(new SpeechSeries([new SpeechSeriesPoint(note, at, 3m, SpeechPlaces.Online, SpeechAttribution.Channels)]));
        var foreign = SpeechMarkerEndpoints.SeriesResponse(null);
        var settings = SpeechMarkerEndpoints.SettingsResponse(8);

        // Assert
        Json(series.Body).Should().Be(
            """{"items":[{"noteId":"11111111-1111-1111-1111-111111111111","measuredAt":"2026-12-01T14:00:00+00:00","value":3,"place":"online","attribution":"channels"}]}""");
        foreign.Status.Should().Be(404);
        Json(settings.Body).Should().Be("""{"pauseSeconds":8}""");
    }
}
