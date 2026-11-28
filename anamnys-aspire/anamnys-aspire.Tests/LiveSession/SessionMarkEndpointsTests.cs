using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.LiveSession;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.LiveSession;

[Collection(SharedAppHostCollection.Name)]
public class SessionMarkEndpointsTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 14, 0, 0, TimeSpan.Zero);
    private const string Secret = "Rotulo-Confidencial";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(RetentionScratch Scratch, Guid Provider, Guid Note, Guid Mark, Guid Excerpt);

    // A note with two marks: the one at 5 s labelled and resolved to a transcript passage, one at 1 s in silence.
    private async Task<Scene> SceneAsync(DateTimeOffset? signedAt = null)
    {
        var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, Now, Ct, signedAt: signedAt);
        await using var db = s.CreateDbContext();
        var excerpt = Guid.NewGuid();
        db.ExcerptRefs.Add(new ExcerptRef
        {
            Id = excerpt, ProviderId = provider, SourceType = "transcript", SourceId = note, Kind = "exact",
            OffsetStart = 0, OffsetEnd = 8, Quote = "Bom dia.", DatedAt = Now,
        });
        await db.SaveChangesAsync(Ct);
        var mark = Guid.NewGuid();
        db.SessionMarks.AddRange(
            new SessionMark { Id = mark, ProviderId = provider, NoteId = note, RecordingId = Guid.NewGuid(), AtMs = 5000, Label = Secret, ExcerptRefId = excerpt, CreatedAt = Now },
            new SessionMark { Id = Guid.NewGuid(), ProviderId = provider, NoteId = note, RecordingId = Guid.NewGuid(), AtMs = 1000, CreatedAt = Now });
        await db.SaveChangesAsync(Ct);
        return new Scene(s, provider, note, mark, excerpt);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Marks_WithoutSession_Return401(string method)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        var path = $"/api/phi/notes/{Guid.NewGuid()}/marks" + (method == "GET" ? "" : $"/{Guid.NewGuid()}");

        // Act
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = method == "PATCH" ? JsonContent.Create(new { label = "x" }) : null,
        }, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task List_OwnNote_ReturnsMarksByAtMsWithTheQuote()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var list = await SessionMarkService.ListAsync(db, scene.Provider, scene.Note, Ct);

        // Assert
        list.Should().HaveCount(2);
        list![0].Should().BeEquivalentTo(new { AtMs = 1000, Label = (string?)null, Excerpt = (object?)null });
        list[1].Should().BeEquivalentTo(new { Id = scene.Mark, AtMs = 5000, Label = Secret, Excerpt = new { Id = scene.Excerpt, Quote = "Bom dia." } });
    }

    [Fact]
    public async Task List_ForeignProviderOrUnknownNote_IsNull()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var foreign = await SessionMarkService.ListAsync(db, Guid.NewGuid(), scene.Note, Ct);
        var unknown = await SessionMarkService.ListAsync(db, scene.Provider, Guid.NewGuid(), Ct);

        // Assert
        foreign.Should().BeNull();
        unknown.Should().BeNull();
    }

    [Fact]
    public async Task Relabel_OwnMark_ChangesTheLabelAndAuditsWithoutIt()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var outcome = await SessionMarkService.RelabelAsync(db, scene.Provider, scene.Note, scene.Mark, "  Novo rótulo ", Now, Ct);
        var cleared = await SessionMarkService.RelabelAsync(db, scene.Provider, scene.Note, scene.Mark, " ", Now, Ct);

        // Assert
        outcome.Should().Be(MarkEditOutcome.Ok);
        cleared.Should().Be(MarkEditOutcome.Ok);
        await using var check = scene.Scratch.CreateDbContext();
        (await check.SessionMarks.AsNoTracking().SingleAsync(m => m.Id == scene.Mark, Ct)).Label.Should().BeNull();
        var audit = await check.AuditEntries.AsNoTracking().Where(a => a.NoteId == scene.Note && a.Action == "session_mark_relabelled").ToListAsync(Ct);
        audit.Should().HaveCount(2).And.OnlyContain(a => a.NewValue == scene.Mark.ToString() && a.ActorId == scene.Provider);
        AuditText(audit).Should().NotContain("rótulo").And.NotContain(Secret);
    }

    [Fact]
    public async Task Relabel_TooLongLabel_IsInvalidAndChangesNothing()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var outcome = await SessionMarkService.RelabelAsync(db, scene.Provider, scene.Note, scene.Mark, new string('a', 81), Now, Ct);

        // Assert
        outcome.Should().Be(MarkEditOutcome.InvalidLabel);
        await using var check = scene.Scratch.CreateDbContext();
        (await check.SessionMarks.AsNoTracking().SingleAsync(m => m.Id == scene.Mark, Ct)).Label.Should().Be(Secret);
        (await check.AuditEntries.AsNoTracking().AnyAsync(a => a.NoteId == scene.Note, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Remove_OwnMark_DeletesItAndItsPassageAndAuditsWithoutTheLabel()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var outcome = await SessionMarkService.RemoveAsync(db, scene.Provider, scene.Note, scene.Mark, Now, Ct);

        // Assert
        outcome.Should().Be(MarkEditOutcome.Ok);
        await using var check = scene.Scratch.CreateDbContext();
        (await check.SessionMarks.AsNoTracking().CountAsync(m => m.NoteId == scene.Note, Ct)).Should().Be(1);
        (await check.ExcerptRefs.AsNoTracking().AnyAsync(r => r.Id == scene.Excerpt, Ct)).Should().BeFalse();
        var audit = await check.AuditEntries.AsNoTracking().SingleAsync(a => a.NoteId == scene.Note && a.Action == "session_mark_removed", Ct);
        audit.PreviousValue.Should().Be(scene.Mark.ToString());
        AuditText([audit]).Should().NotContain(Secret);
    }

    [Fact]
    public async Task RelabelAndRemove_SignedNote_AreNoteSignedAndChangeNothing()
    {
        // Arrange
        var scene = await SceneAsync(signedAt: Now);
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var relabel = await SessionMarkService.RelabelAsync(db, scene.Provider, scene.Note, scene.Mark, "x", Now, Ct);
        var remove = await SessionMarkService.RemoveAsync(db, scene.Provider, scene.Note, scene.Mark, Now, Ct);

        // Assert
        relabel.Should().Be(MarkEditOutcome.NoteSigned);
        remove.Should().Be(MarkEditOutcome.NoteSigned);
        await using var check = scene.Scratch.CreateDbContext();
        (await check.SessionMarks.AsNoTracking().SingleAsync(m => m.Id == scene.Mark, Ct)).Label.Should().Be(Secret);
        (await check.AuditEntries.AsNoTracking().AnyAsync(a => a.NoteId == scene.Note, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Relabel_NoteSignedAfterTheFirstEdit_IsNoteSigned()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();
        var first = await SessionMarkService.RelabelAsync(db, scene.Provider, scene.Note, scene.Mark, "antes", Now, Ct);
        await scene.Scratch.ExecuteAsync(
            """UPDATE "Notes" SET "Status" = 'Signed', "SignedAt" = now(), "SignedByCrp" = '123456/06' WHERE "Id" = @n""", Ct, ("n", scene.Note));

        // Act
        var second = await SessionMarkService.RelabelAsync(db, scene.Provider, scene.Note, scene.Mark, "depois", Now, Ct);

        // Assert
        first.Should().Be(MarkEditOutcome.Ok);
        second.Should().Be(MarkEditOutcome.NoteSigned);
        await using var check = scene.Scratch.CreateDbContext();
        (await check.SessionMarks.AsNoTracking().SingleAsync(m => m.Id == scene.Mark, Ct)).Label.Should().Be("antes");
    }

    [Fact]
    public async Task Remove_Twice_SecondIsNotFound()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var first = await SessionMarkService.RemoveAsync(db, scene.Provider, scene.Note, scene.Mark, Now, Ct);
        var second = await SessionMarkService.RemoveAsync(db, scene.Provider, scene.Note, scene.Mark, Now, Ct);

        // Assert
        first.Should().Be(MarkEditOutcome.Ok);
        second.Should().Be(MarkEditOutcome.NotFound);
    }

    [Fact]
    public async Task List_ReferenceOfAnotherProvider_IsNotShown()
    {
        // Arrange: the mark points at a reference that is not its provider's (the foreign key does not enforce it).
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        var stranger = await scene.Scratch.AddProviderAsync(Ct);
        await scene.Scratch.ExecuteAsync("""UPDATE "ExcerptRefs" SET "ProviderId" = @p WHERE "Id" = @r""", Ct, ("p", stranger), ("r", scene.Excerpt));
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var list = await SessionMarkService.ListAsync(db, scene.Provider, scene.Note, Ct);

        // Assert
        list!.Single(m => m.Id == scene.Mark).Excerpt.Should().BeNull();
    }

    [Fact]
    public async Task RelabelAndRemove_ForeignProviderOrUnknownIds_AreNotFound()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();
        var stranger = Guid.NewGuid();

        // Act
        var foreignRelabel = await SessionMarkService.RelabelAsync(db, stranger, scene.Note, scene.Mark, "x", Now, Ct);
        var foreignRemove = await SessionMarkService.RemoveAsync(db, stranger, scene.Note, scene.Mark, Now, Ct);
        var unknownMark = await SessionMarkService.RemoveAsync(db, scene.Provider, scene.Note, Guid.NewGuid(), Now, Ct);
        var wrongNote = await SessionMarkService.RelabelAsync(db, scene.Provider, Guid.NewGuid(), scene.Mark, "x", Now, Ct);

        // Assert
        new[] { foreignRelabel, foreignRemove, unknownMark, wrongNote }.Should().OnlyContain(o => o == MarkEditOutcome.NotFound);
        await using var check = scene.Scratch.CreateDbContext();
        (await check.SessionMarks.AsNoTracking().CountAsync(m => m.NoteId == scene.Note, Ct)).Should().Be(2);
    }

    private static string AuditText(IEnumerable<AuditEntry> rows) =>
        string.Join('|', rows.SelectMany(a => new[] { a.Action, a.FieldChanged, a.PreviousValue, a.NewValue }));
}
