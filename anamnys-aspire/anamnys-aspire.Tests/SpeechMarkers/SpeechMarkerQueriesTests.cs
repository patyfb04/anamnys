using Anamnys.Server.Data.Entities;
using Anamnys.Server.LiveSession;
using Anamnys.Server.SpeechMarkers;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.SpeechMarkers;

// design/specs/2026-12-04-speech-markers-design.md §6 on a scratch database (the bootstrap script carries the migration): the
// baseline (last 5 earlier rows of the same patient, place and kind; same threshold for pauses; whole-session rates only against
// whole-session rates; null below 3; recomputed when an earlier note goes), the patient series, the reasons, the case analysis
// section, provider scoping.
[Collection(SharedAppHostCollection.Name)]
public class SpeechMarkerQueriesTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset Day0 = new(2026, 9, 1, 14, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(RetentionScratch Scratch, Guid Provider, Guid Patient);

    private async Task<Scene> SceneAsync()
    {
        var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        return new Scene(s, provider, patient);
    }

    // A note of the scene's patient (week weeks after Day0) with one marker row; returns the note.
    private static async Task<Guid> MarkerAsync(
        Scene x, int week, decimal value, string kind = SpeechMarkerKinds.LongPauseCount, string source = RecordingSources.InPerson,
        string attribution = SpeechAttribution.None, int threshold = 8, Guid? note = null)
    {
        var at = Day0.AddDays(7 * week);
        var noteId = note ?? await x.Scratch.AddNoteAsync(x.Provider, x.Patient, at, Ct);
        await using var db = x.Scratch.CreateDbContext();
        db.SpeechMarkers.Add(new SpeechMarker
        {
            Id = Guid.NewGuid(), ProviderId = x.Provider, PatientId = x.Patient, NoteId = noteId, RecordingSource = source,
            Place = SpeechPlaces.Of(source), Attribution = attribution, Kind = kind, Value = value, PauseThresholdSeconds = threshold,
            MeasuredAt = at,
        });
        await db.SaveChangesAsync(Ct);
        return noteId;
    }

    private static async Task<NoteSpeechMarker> ItemAsync(Scene x, Guid note, string kind = SpeechMarkerKinds.LongPauseCount)
    {
        await using var db = x.Scratch.CreateDbContext();
        var markers = await SpeechMarkerQueries.ForNoteAsync(db, x.Provider, note, Ct);
        return markers!.Items.Single(i => i.Kind == kind);
    }

    [Fact]
    public async Task ForNote_SevenEarlierSessions_BaselineIsTheMeanOfTheLastFiveOfTheSamePlace()
    {
        // Arrange: seven earlier in-person sessions (1..7), one online session (100) in between, one later in-person session.
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        for (var week = 1; week <= 7; week++)
        {
            await MarkerAsync(scene, week, week);
        }
        await MarkerAsync(scene, 6, 100m, source: RecordingSources.Room);
        var note = await MarkerAsync(scene, 8, 10m);
        await MarkerAsync(scene, 9, 50m);

        // Act
        var item = await ItemAsync(scene, note);

        // Assert
        item.Value.Should().Be(10m);
        item.Attribution.Should().Be(SpeechAttribution.None);
        item.ThresholdSeconds.Should().Be(8);
        item.Baseline.Should().Be(new SpeechBaseline(5m, 5));
    }

    [Fact]
    public async Task ForNote_FewerThanThreeEarlierSessions_HasNoBaseline()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await MarkerAsync(scene, 1, 1m);
        await MarkerAsync(scene, 2, 2m);
        var note = await MarkerAsync(scene, 3, 3m);

        // Act
        var item = await ItemAsync(scene, note);

        // Assert
        item.Baseline.Should().BeNull();
    }

    [Fact]
    public async Task ForNote_PauseKinds_AreComparedOnlyWithTheSameThreshold()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        for (var week = 1; week <= 3; week++)
        {
            await MarkerAsync(scene, week, 2m, threshold: 8);
            await MarkerAsync(scene, week, 6m, threshold: 5);
        }
        var note = await MarkerAsync(scene, 4, 1m, threshold: 5);

        // Act
        var item = await ItemAsync(scene, note);

        // Assert
        item.Baseline.Should().Be(new SpeechBaseline(6m, 3));
    }

    [Fact]
    public async Task ForNote_RateKinds_WholeSessionRatesOnlyAgainstWholeSessionRates()
    {
        // Arrange: three patient rates (channels) and three whole-session rates (none), all from the room.
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        for (var week = 1; week <= 3; week++)
        {
            await MarkerAsync(scene, week, 100m, SpeechMarkerKinds.SpeechRateWpm, RecordingSources.Room, SpeechAttribution.Channels);
            await MarkerAsync(scene, week, 150m, SpeechMarkerKinds.SpeechRateWpm, RecordingSources.Room, SpeechAttribution.None);
        }
        var whole = await MarkerAsync(scene, 4, 140m, SpeechMarkerKinds.SpeechRateWpm, RecordingSources.Room, SpeechAttribution.None);
        var patient = await MarkerAsync(scene, 5, 110m, SpeechMarkerKinds.SpeechRateWpm, RecordingSources.Room, SpeechAttribution.Channels);

        // Act
        var wholeItem = await ItemAsync(scene, whole, SpeechMarkerKinds.SpeechRateWpm);
        var patientItem = await ItemAsync(scene, patient, SpeechMarkerKinds.SpeechRateWpm);

        // Assert
        wholeItem.Baseline.Should().Be(new SpeechBaseline(150m, 3));
        patientItem.Baseline.Should().Be(new SpeechBaseline(100m, 3));
    }

    [Fact]
    public async Task ForNote_AnEarlierNoteIsDeleted_TheBaselineIsRecomputed()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        var first = await MarkerAsync(scene, 1, 1m);
        await MarkerAsync(scene, 2, 2m);
        await MarkerAsync(scene, 3, 3m);
        var note = await MarkerAsync(scene, 4, 4m);
        var before = await ItemAsync(scene, note);

        // Act
        await scene.Scratch.ExecuteAsync("""DELETE FROM "Notes" WHERE "Id" = @n""", Ct, ("n", first));
        var after = await ItemAsync(scene, note);

        // Assert
        before.Baseline.Should().Be(new SpeechBaseline(2m, 3));
        after.Baseline.Should().BeNull();
    }

    [Fact]
    public async Task ForNote_ForeignProviderOrUnknownNote_IsNull()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        var note = await MarkerAsync(scene, 1, 1m);
        var other = await scene.Scratch.AddProviderAsync(Ct);
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var foreign = await SpeechMarkerQueries.ForNoteAsync(db, other, note, Ct);
        var unknown = await SpeechMarkerQueries.ForNoteAsync(db, scene.Provider, Guid.NewGuid(), Ct);

        // Assert
        foreign.Should().BeNull();
        unknown.Should().BeNull();
    }

    [Fact]
    public async Task ForNote_WithoutRows_ExplainsDictationTooShortOrNone()
    {
        // Arrange: a dictation (its destruction record), a session measured as too short (its audit entry), a typed note.
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        var dictation = await scene.Scratch.AddNoteAsync(scene.Provider, scene.Patient, Day0, Ct);
        var tooShort = await scene.Scratch.AddNoteAsync(scene.Provider, scene.Patient, Day0, Ct);
        var typed = await scene.Scratch.AddNoteAsync(scene.Provider, scene.Patient, Day0, Ct);
        await using var db = scene.Scratch.CreateDbContext();
        var meta = new RecordingMeta(scene.Provider, scene.Patient, null, "DAP", "pt", Day0, LiveRecordings.DictationMode, [RecordingSources.InPerson]);
        await AudioDestruction.RecordAsync(db, Guid.NewGuid(), meta, dictation, AudioDestruction.Transcribed, Day0, Ct);
        Anamnys.Server.Notes.NoteAudit.Add(db, tooShort, scene.Provider, SpeechMarkerService.MeasuredAction, SpeechMarkerService.MeasuredField,
            null, SpeechMarkerService.TooShortCode, Day0);
        await db.SaveChangesAsync(Ct);

        // Act
        var reasons = new List<string?>();
        foreach (var note in new[] { dictation, tooShort, typed })
        {
            var markers = await SpeechMarkerQueries.ForNoteAsync(db, scene.Provider, note, Ct);
            markers!.Items.Should().BeEmpty();
            reasons.Add(markers.Reason);
        }

        // Assert
        reasons.Should().Equal("dictation", "too_short", "none");
    }

    [Fact]
    public async Task ForNote_WithRows_ListsThemInKindOrderWithoutAReason()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        var note = await MarkerAsync(scene, 1, 140m, SpeechMarkerKinds.SpeechRateWpm, RecordingSources.Room, SpeechAttribution.Channels);
        await MarkerAsync(scene, 1, 0.4m, SpeechMarkerKinds.PatientSpeechShare, RecordingSources.Room, SpeechAttribution.Channels, note: note);
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var markers = await SpeechMarkerQueries.ForNoteAsync(db, scene.Provider, note, Ct);

        // Assert
        markers!.Reason.Should().BeNull();
        markers.Items.Select(i => i.Kind).Should().Equal(SpeechMarkerKinds.PatientSpeechShare, SpeechMarkerKinds.SpeechRateWpm);
    }

    [Fact]
    public async Task ForPatient_ReturnsTheKindsSeriesOldestFirst_AndNullForAForeignPatient()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        var second = await MarkerAsync(scene, 2, 3m, source: RecordingSources.Room);
        var first = await MarkerAsync(scene, 1, 2m);
        await MarkerAsync(scene, 3, 9m, SpeechMarkerKinds.LongPauseSeconds);
        var other = await scene.Scratch.AddProviderAsync(Ct);
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var series = await SpeechMarkerQueries.ForPatientAsync(db, scene.Provider, scene.Patient, SpeechMarkerKinds.LongPauseCount, Ct);
        var foreign = await SpeechMarkerQueries.ForPatientAsync(db, other, scene.Patient, SpeechMarkerKinds.LongPauseCount, Ct);

        // Assert
        series!.Items.Should().Equal(
            new SpeechSeriesPoint(first, Day0.AddDays(7), 2m, SpeechPlaces.InPerson, SpeechAttribution.None),
            new SpeechSeriesPoint(second, Day0.AddDays(14), 3m, SpeechPlaces.Online, SpeechAttribution.None));
        foreign.Should().BeNull();
    }

    [Fact]
    public async Task CaseSection_EachKindsLastValueWithItsBaselineAndDirection()
    {
        // Arrange: pauses 4, 4, 4 then 5 (within 10 % of nothing: up); share 0.5 three times then 0.52 (same).
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        for (var week = 1; week <= 3; week++)
        {
            var n = await MarkerAsync(scene, week, 4m);
            await MarkerAsync(scene, week, 0.5m, SpeechMarkerKinds.PatientSpeechShare, RecordingSources.Room, SpeechAttribution.Channels, note: n);
        }
        var last = await MarkerAsync(scene, 4, 5m);
        await MarkerAsync(scene, 4, 0.52m, SpeechMarkerKinds.PatientSpeechShare, RecordingSources.Room, SpeechAttribution.Channels, note: last);
        await using var db = scene.Scratch.CreateDbContext();

        // Act
        var section = await SpeechMarkerQueries.CaseSectionAsync(db, scene.Provider, scene.Patient, Ct);

        // Assert
        section.Select(s => s.Kind).Should().Equal(SpeechMarkerKinds.PatientSpeechShare, SpeechMarkerKinds.LongPauseCount);
        section[0].Should().BeEquivalentTo(new { NoteId = last, Value = 0.52m, Baseline = new SpeechBaseline(0.5m, 3), Direction = "same" });
        section[1].Should().BeEquivalentTo(new { NoteId = last, Value = 5m, Baseline = new SpeechBaseline(4m, 3), Direction = "up" });
    }

    [Theory]
    [InlineData(110, 100, "same")]
    [InlineData(90, 100, "same")]
    [InlineData(111, 100, "up")]
    [InlineData(89, 100, "down")]
    [InlineData(0, 0, "same")]
    [InlineData(1, 0, "up")]
    public void Direction_TenPercentBandAroundTheBaseline(int value, int mean, string direction)
    {
        // Act
        var result = SpeechMarkerQueries.Direction(value, mean);

        // Assert
        result.Should().Be(direction);
    }

    [Fact]
    public async Task SavePauseSeconds_ChangesAndAuditsOnlyAChange()
    {
        // Arrange
        var scene = await SceneAsync();
        await using var _ = scene.Scratch;
        await using var db = scene.Scratch.CreateDbContext();
        var initial = await SpeechMarkerService.PauseSecondsAsync(db, scene.Provider, Ct);

        // Act
        await SpeechMarkerService.SavePauseSecondsAsync(db, scene.Provider, 12, Day0, Ct);
        await SpeechMarkerService.SavePauseSecondsAsync(db, scene.Provider, 12, Day0, Ct);
        var saved = await SpeechMarkerService.PauseSecondsAsync(db, scene.Provider, Ct);

        // Assert
        initial.Should().Be(8);
        saved.Should().Be(12);
        var audit = await db.AuditEntries.AsNoTracking().Where(a => a.Action == SpeechMarkerService.SettingsChangedAction && a.ActorId == scene.Provider)
            .ToListAsync(Ct);
        audit.Should().ContainSingle().Which.Should().BeEquivalentTo(new { PreviousValue = "8", NewValue = "12", FieldChanged = "speech_pause", NoteId = (Guid?)null });
        (await SpeechMarkerService.PauseSecondsAsync(db, Guid.NewGuid(), Ct)).Should().BeNull();
    }
}
