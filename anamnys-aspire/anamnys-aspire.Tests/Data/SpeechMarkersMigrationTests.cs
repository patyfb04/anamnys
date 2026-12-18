using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-04-speech-markers.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-04-speech-markers-design.md §5): SpeechMarkers becomes one measure of a note inside its provider (composite
// keys to the patient and the note, cascade from the note), SessionId and PatientBaseline go, Providers gain SpeechPauseSeconds,
// the audit action speech_settings_changed is accepted.
[Collection(SharedAppHostCollection.Name)]
public class SpeechMarkersMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-04-speech-markers.sql";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] PreviousMigrations =
    [
        "2026-10-03-patient-accounts.sql", "2026-10-04-patient-invitations.sql", "2026-10-07-appointment-notifications.sql",
        "2026-10-10-live-session.sql", "2026-10-12-note-structuring.sql", "2026-10-13-note-review.sql", "2026-10-17-note-pdf.sql",
        "2026-10-18-scales.sql", "2026-10-19-documents.sql", "2026-10-20-documents-team.sql", "2026-10-21-theme-vocabulary.sql",
        "2026-10-23-account-export.sql", "2026-10-24-excerpt-refs.sql", "2026-10-25-external-documents.sql", "2026-10-26-document-facts.sql",
        "2026-10-27-medication-timeline.sql", "2026-10-28-retention-panel.sql", "2026-10-29-theme-absence.sql", "2026-10-30-plan-adherence.sql",
        "2026-10-30-patient-quotes.sql", "2026-10-31-record-search.sql", "2026-11-01-protected-sharing.sql", "2026-11-03-integrity-chain.sql",
        "2026-11-04-patient-dossier.sql", "2026-11-05-backup-runs.sql", "2026-11-09-availability.sql", "2026-11-10-appointment-series.sql",
        "2026-11-12-structured-intake.sql", "2026-11-15-recording-consent.sql", "2026-11-16-transient-audio.sql",
        "2026-11-17-pseudonymization.sql", "2026-11-19-transcript-source.sql", "2026-11-21-own-room.sql", "2026-11-27-session-marks.sql",
        "2026-11-28-tiss-guides.sql", "2026-12-02-insurer-authorizations.sql", "2026-12-02-pre-submission-checks.sql",
        "2026-12-03-denial-history.sql",
    ];

    private static readonly string[] Tables = ["SpeechMarkers", "Providers", "AuditEntries"];

    [Fact]
    public async Task SpeechMarkersMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
    {
        // Arrange
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using (var db = await old.OpenAsync(Ct))
        {
            foreach (var file in PreviousMigrations)
            {
                await RunMigrationAsync(db, file);
            }
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, "2026-12-06-phi-read-logging.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-12-safety-plan.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-13-plan-entitlements.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-15-session-finance.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-17-session-receipts.sql"); // the bootstrap script already includes it
        }
        await using var fresh = await ScratchDatabase.CreateAsync(fixture, Ct, "anamnys-db-script.sql");
        await using (var db = await fresh.OpenAsync(Ct))
        {
            await RunMigrationAsync(db, MigrationFile);
        }

        // Act
        var oldShape = await ShapeAsync(old);
        var freshShape = await ShapeAsync(fresh);

        // Assert
        oldShape.Should().BeEquivalentTo(freshShape);
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers.ProviderId uuid NO"));
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers.PatientId uuid NO"));
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers.NoteId uuid NO"));
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers.Place text NO"));
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers.PauseThresholdSeconds integer NO"));
        freshShape.Should().NotContain(x => x.StartsWith("SpeechMarkers.SessionId"));
        freshShape.Should().NotContain(x => x.StartsWith("SpeechMarkers.PatientBaseline"));
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers_Note_fk") && x.Contains("ON DELETE CASCADE"));
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers_Patient_fk") && x.Contains("ON DELETE CASCADE"));
        freshShape.Should().Contain(x => x.StartsWith("SpeechMarkers_NoteId_Kind_key"));
        freshShape.Should().Contain(x => x.Contains("SpeechMarkers_Baseline_idx"));
        freshShape.Should().Contain(x => x.StartsWith("Providers.SpeechPauseSeconds integer NO 8"));
    }

    [Fact]
    public async Task SpeechMarkersMigration_RowsInTheOldShape_StopsWithAnErrorAndChangesNothing()
    {
        // Arrange
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using var db = await old.OpenAsync(Ct);
        foreach (var file in PreviousMigrations)
        {
            await RunMigrationAsync(db, file);
        }
        var (provider, patient, session) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(db,
            """
            INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Ana');
            INSERT INTO "Patients" ("Id","ProviderId","FirstName","LastName") VALUES (@pa, @p, 'Ana', 'Silva');
            INSERT INTO "Sessions" ("Id","ProviderId","PatientId") VALUES (@s, @p, @pa);
            INSERT INTO "SpeechMarkers" ("SessionId","Kind","Value") VALUES (@s, 'x', 1);
            """, ("p", provider), ("pa", patient), ("s", session));

        // Act
        var run = async () => await RunMigrationAsync(db, MigrationFile);

        // Assert
        await run.Should().ThrowAsync<PostgresException>().WithMessage("*SpeechMarkers has rows*");
        await ExecuteAsync(db, "ROLLBACK");
        await using var columns = new NpgsqlCommand(
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'SpeechMarkers' AND column_name IN ('NoteId', 'SessionId')""", db);
        ((long)(await columns.ExecuteScalarAsync(Ct))!).Should().Be(1);
        await using var setting = new NpgsqlCommand(
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'Providers' AND column_name = 'SpeechPauseSeconds'""", db);
        ((long)(await setting.ExecuteScalarAsync(Ct))!).Should().Be(0);
    }

    private sealed record Seeded(Guid Provider, Guid Patient, Guid Note);

    private static async Task<Seeded> SeedAsync(RetentionScratch s)
    {
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, DateTimeOffset.UtcNow, Ct);
        return new Seeded(provider, patient, note);
    }

    private static Task InsertAsync(
        RetentionScratch s, Seeded x, string kind = "long_pause_count", decimal value = 2m, string source = "in_person", string place = "in_person",
        string attribution = "none", int threshold = 8, Guid? provider = null, Guid? patient = null, Guid? note = null) =>
        s.ExecuteAsync(
            """
            INSERT INTO "SpeechMarkers" ("ProviderId","PatientId","NoteId","RecordingSource","Place","Attribution","Kind","Value","PauseThresholdSeconds")
            VALUES (@p, @pa, @n, @source, @place, @attribution, @kind, @value, @threshold)
            """, Ct, ("p", provider ?? x.Provider), ("pa", patient ?? x.Patient), ("n", note ?? x.Note), ("source", source), ("place", place),
            ("attribution", attribution), ("kind", kind), ("value", value), ("threshold", threshold));

    [Fact]
    public async Task Constraints_SpeechMarkers_RejectBadValuesAndForeignRows()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        var other = await SeedAsync(s);

        // Act
        await InsertAsync(s, x, threshold: 3);
        await InsertAsync(s, x, kind: "patient_speech_share", value: 1m, source: "room", place: "online", attribution: "channels", threshold: 30);
        await InsertAsync(s, x, kind: "speech_rate_wpm", value: 140.5m, source: "online_speaker", place: "online");
        var duplicate = async () => await InsertAsync(s, x);
        var unknownKind = async () => await InsertAsync(s, x, kind: "anxiety");
        var unknownSource = async () => await InsertAsync(s, x, kind: "long_pause_seconds", source: "phone", place: "online");
        var wrongPlace = async () => await InsertAsync(s, x, kind: "long_pause_seconds", place: "online");
        var onlineAsInPerson = async () => await InsertAsync(s, x, kind: "long_pause_seconds", source: "room");
        var unknownAttribution = async () => await InsertAsync(s, x, kind: "long_pause_seconds", attribution: "guess");
        var negative = async () => await InsertAsync(s, x, kind: "long_pause_seconds", value: -1m);
        var shareAboveOne = async () => await InsertAsync(s, other, kind: "patient_speech_share", value: 1.01m);
        var thresholdLow = async () => await InsertAsync(s, x, kind: "long_pause_seconds", threshold: 2);
        var thresholdHigh = async () => await InsertAsync(s, x, kind: "long_pause_seconds", threshold: 31);
        var foreignNote = async () => await InsertAsync(s, x, kind: "long_pause_seconds", note: other.Note);
        var foreignPatient = async () => await InsertAsync(s, x, kind: "long_pause_seconds", patient: other.Patient);

        // Assert
        await duplicate.Should().ThrowAsync<PostgresException>("duplicate").WithMessage("*SpeechMarkers_NoteId_Kind_key*");
        await unknownKind.Should().ThrowAsync<PostgresException>("unknownKind").WithMessage("*SpeechMarkers_Kind_ck*");
        await unknownSource.Should().ThrowAsync<PostgresException>("unknownSource").WithMessage("*SpeechMarkers_RecordingSource_ck*");
        await wrongPlace.Should().ThrowAsync<PostgresException>("wrongPlace").WithMessage("*SpeechMarkers_Place_ck*");
        await onlineAsInPerson.Should().ThrowAsync<PostgresException>("onlineAsInPerson").WithMessage("*SpeechMarkers_Place_ck*");
        await unknownAttribution.Should().ThrowAsync<PostgresException>("unknownAttribution").WithMessage("*SpeechMarkers_Attribution_ck*");
        await negative.Should().ThrowAsync<PostgresException>("negative").WithMessage("*SpeechMarkers_Value_ck*");
        await shareAboveOne.Should().ThrowAsync<PostgresException>("shareAboveOne").WithMessage("*SpeechMarkers_Value_ck*");
        await thresholdLow.Should().ThrowAsync<PostgresException>("thresholdLow").WithMessage("*SpeechMarkers_PauseThresholdSeconds_ck*");
        await thresholdHigh.Should().ThrowAsync<PostgresException>("thresholdHigh").WithMessage("*SpeechMarkers_PauseThresholdSeconds_ck*");
        await foreignNote.Should().ThrowAsync<PostgresException>("foreignNote").WithMessage("*SpeechMarkers_Note_fk*");
        await foreignPatient.Should().ThrowAsync<PostgresException>("foreignPatient").WithMessage("*SpeechMarkers_Patient_fk*");
        (await s.CountAsync("""SELECT count(*) FROM "SpeechMarkers" """, Ct)).Should().Be(3);
    }

    [Fact]
    public async Task Constraints_DeletingTheNote_DeletesItsMarkers()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        await InsertAsync(s, x);
        await InsertAsync(s, x, kind: "long_pause_seconds", value: 20m);

        // Act
        await s.ExecuteAsync("""DELETE FROM "Notes" WHERE "Id" = @n""", Ct, ("n", x.Note));

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "SpeechMarkers" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Providers_SpeechPauseSeconds_DefaultsToEightAndAcceptsOnlyThreeToThirty()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);

        // Act
        var stored = await s.CountAsync("""SELECT "SpeechPauseSeconds"::bigint FROM "Providers" WHERE "Id" = @p""", Ct, ("p", provider));
        await s.ExecuteAsync("""UPDATE "Providers" SET "SpeechPauseSeconds" = 30 WHERE "Id" = @p""", Ct, ("p", provider));
        var low = async () => await s.ExecuteAsync("""UPDATE "Providers" SET "SpeechPauseSeconds" = 2 WHERE "Id" = @p""", Ct, ("p", provider));
        var high = async () => await s.ExecuteAsync("""UPDATE "Providers" SET "SpeechPauseSeconds" = 31 WHERE "Id" = @p""", Ct, ("p", provider));

        // Assert
        stored.Should().Be(8);
        await low.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_SpeechPauseSeconds_ck*");
        await high.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_SpeechPauseSeconds_ck*");
    }

    [Fact]
    public async Task Audit_SpeechSettingsChanged_IsAccepted()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);

        // Act
        await s.ExecuteAsync(
            """INSERT INTO "AuditEntries" ("Id","ActorId","Action","FieldChanged","At") VALUES (gen_random_uuid(), gen_random_uuid(), 'speech_settings_changed', 'speech_pause', now())""",
            Ct);

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'speech_settings_changed'""", Ct)).Should().Be(1);
    }

    private static async Task ExecuteAsync(NpgsqlConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, db);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task RunMigrationAsync(NpgsqlConnection db, string file)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", file), Ct);
        await using var command = new NpgsqlCommand(sql, db);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<List<string>> ShapeAsync(ScratchDatabase scratch)
    {
        await using var db = await scratch.OpenAsync(Ct);
        var tables = string.Join(", ", Tables.Select(t => $"'{t}'"));
        var regclasses = string.Join(", ", Tables.Select(t => $"'\"{t}\"'::regclass"));
        await using var command = new NpgsqlCommand($"""
            SELECT table_name || '.' || column_name || ' ' || data_type || ' ' || is_nullable || ' ' || coalesce(column_default, '')
              FROM information_schema.columns
             WHERE table_schema = 'public' AND table_name IN ({tables})
            UNION ALL
            SELECT conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid IN ({regclasses})
            UNION ALL
            SELECT indexdef FROM pg_indexes WHERE schemaname = 'public' AND tablename IN ({tables})
            UNION ALL
            SELECT 'trigger ' || tgname FROM pg_trigger WHERE tgrelid IN ({regclasses}) AND NOT tgisinternal
            """, db);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var shape = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            shape.Add(reader.GetString(0));
        }
        return shape;
    }
}
