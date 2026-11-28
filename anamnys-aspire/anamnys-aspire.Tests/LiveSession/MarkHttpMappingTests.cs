using System.Text.Json;
using Anamnys.Server.Excerpts;
using Anamnys.Server.LiveSession;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Anamnys.Tests.LiveSession;

public class MarkHttpMappingTests
{
    private static readonly Guid NoteId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ExcerptId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static string Json(object? body) => JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Theory]
    [InlineData(MarkEditOutcome.Ok, 204)]
    [InlineData(MarkEditOutcome.NotFound, 404)]
    [InlineData(MarkEditOutcome.NoteSigned, 409)]
    [InlineData(MarkEditOutcome.InvalidLabel, 400)]
    public void EditResponse_Outcome_MapsToTheStatus(MarkEditOutcome outcome, int status)
    {
        // Act
        var response = MarkEndpoints.EditResponse(outcome);

        // Assert
        response.Status.Should().Be(status);
        (response.Body is null).Should().Be(status is 204 or 404);
    }

    [Fact]
    public void EditResponse_SignedAndInvalidLabel_CarryTheirCodes()
    {
        // Act
        var signed = Json(MarkEndpoints.EditResponse(MarkEditOutcome.NoteSigned).Body);
        var invalid = Json(MarkEndpoints.EditResponse(MarkEditOutcome.InvalidLabel).Body);

        // Assert
        JsonDocument.Parse(signed).RootElement.GetProperty("code").GetString().Should().Be("note_signed");
        JsonDocument.Parse(invalid).RootElement.GetProperty("code").GetString().Should().Be("invalid_label");
    }

    [Fact]
    public void Send_StatusAndBody_BecomeTheMatchingResult()
    {
        // Act
        var noContent = MarkEndpoints.Send(MarkEndpoints.EditResponse(MarkEditOutcome.Ok));
        var notFound = MarkEndpoints.Send(MarkEndpoints.EditResponse(MarkEditOutcome.NotFound));
        var conflict = MarkEndpoints.Send(MarkEndpoints.EditResponse(MarkEditOutcome.NoteSigned));

        // Assert
        noContent.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(204);
        notFound.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(404);
        conflict.Should().BeAssignableTo<IStatusCodeHttpResult>().Which.StatusCode.Should().Be(409);
    }

    [Fact]
    public void ListResponse_Marks_HaveTheCamelCaseShapeWithAndWithoutExcerpt()
    {
        // Arrange
        var list = new[]
        {
            new SessionMarkView(NoteId, 1000, null, null),
            new SessionMarkView(ExcerptId, 5000, "Rótulo", new SessionMarkExcerptView(ExcerptId, "Bom dia.")),
        };

        // Act
        var response = MarkEndpoints.ListResponse(list);

        // Assert
        response.Status.Should().Be(200);
        var items = JsonDocument.Parse(Json(response.Body)).RootElement.EnumerateArray().ToList();
        items[0].EnumerateObject().Select(p => p.Name).Should().Equal("id", "atMs", "label", "excerpt");
        items[0].GetProperty("label").ValueKind.Should().Be(JsonValueKind.Null);
        items[0].GetProperty("excerpt").ValueKind.Should().Be(JsonValueKind.Null);
        items[1].GetProperty("atMs").GetInt32().Should().Be(5000);
        items[1].GetProperty("excerpt").EnumerateObject().Select(p => p.Name).Should().Equal("id", "quote");
        items[1].GetProperty("excerpt").GetProperty("quote").GetString().Should().Be("Bom dia.");
    }

    [Fact]
    public void ListResponse_UnknownNote_Is404WithoutBody()
    {
        // Act
        var response = MarkEndpoints.ListResponse(null);

        // Assert
        response.Should().Be((404, (object?)null));
    }

    [Fact]
    public void PassageBody_TranscriptAndPurgedTranscript_HaveTheirShapes()
    {
        // Arrange
        var normal = new ExcerptPassage(ExcerptId, "exact", NoteId, Guid.NewGuid(), null, DateTimeOffset.UtcNow, null, null,
            "Bom dia. Tudo bem.", 0, 8, "transcript", Quote: "Bom dia.");
        var purged = new ExcerptPassage(ExcerptId, "exact", NoteId, Guid.NewGuid(), null, DateTimeOffset.UtcNow, null, null, null,
            null, null, "transcript", Quote: "Bom dia.", Purged: true);

        // Act
        var normalJson = JsonDocument.Parse(Json(ExcerptEndpoints.PassageBody(normal))).RootElement;
        var purgedJson = JsonDocument.Parse(Json(ExcerptEndpoints.PassageBody(purged))).RootElement;

        // Assert
        normalJson.EnumerateObject().Select(p => p.Name).Should().Equal("sourceType", "noteId", "quote", "start", "end", "text");
        normalJson.GetProperty("sourceType").GetString().Should().Be("transcript");
        normalJson.GetProperty("text").GetString().Should().Be("Bom dia. Tudo bem.");
        (normalJson.GetProperty("start").GetInt32(), normalJson.GetProperty("end").GetInt32()).Should().Be((0, 8));
        purgedJson.EnumerateObject().Select(p => p.Name).Should().Equal("sourceType", "noteId", "quote", "purged");
        purgedJson.GetProperty("purged").GetBoolean().Should().BeTrue();
        purgedJson.GetProperty("quote").GetString().Should().Be("Bom dia.");
    }

    [Fact]
    public void PassageBody_NoteAndDocument_KeepTheirExistingShapes()
    {
        // Arrange
        var note = new ExcerptPassage(ExcerptId, "exact", NoteId, Guid.NewGuid(), null, DateTimeOffset.UtcNow, "s", "Título", "texto", 0, 2);
        var document = new ExcerptPassage(ExcerptId, "exact", null, Guid.NewGuid(), null, DateTimeOffset.UtcNow, null, null, null, 0, 2,
            "document", Guid.NewGuid(), "laudo", 1, "texto");

        // Act
        var noteNames = JsonDocument.Parse(Json(ExcerptEndpoints.PassageBody(note))).RootElement.EnumerateObject().Select(p => p.Name);
        var documentNames = JsonDocument.Parse(Json(ExcerptEndpoints.PassageBody(document))).RootElement.EnumerateObject().Select(p => p.Name);

        // Assert
        noteNames.Should().Contain(["sectionKey", "sectionText", "sessionStartsAt"]);
        documentNames.Should().Contain(["documentId", "pageText", "pageNumber"]);
    }

    [Fact]
    public void NoStore_OnMarksAndPassageResponses_SetsCacheControl()
    {
        // Arrange
        var marks = new DefaultHttpContext();
        var passage = new DefaultHttpContext();

        // Act
        MarkEndpoints.NoStore(marks);
        ExcerptEndpoints.NoStore(passage);

        // Assert
        marks.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        passage.Response.Headers.CacheControl.ToString().Should().Be("no-store");
    }
}
