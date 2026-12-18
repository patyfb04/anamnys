using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-11-19-transcript-source.sql against the previous schema and the bootstrap script, the guarded
// drop of the legacy Transcripts table and the new constraints (design/specs/2026-11-19-transcript-source-design.md §2).
[Collection(SharedAppHostCollection.Name)]
public class TranscriptSourceMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-11-19-transcript-source.sql";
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
        "2026-11-17-pseudonymization.sql",
    ];

    private static readonly string[] Tables = ["Providers", "Notes"];

    [Fact]
    public async Task TranscriptSourceMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema_DropsTheEmptyTable_AndStartsTheTransition()
    {
        // Arrange: a provider and a signed note with a transcript written before the migration.
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        var provider = Guid.NewGuid();
        var note = Guid.NewGuid();
        DateTimeOffset before;
        await using (var db = await old.OpenAsync(Ct))
        {
            foreach (var file in PreviousMigrations)
            {
                await RunMigrationAsync(db, file);
            }
            await ExecuteAsync(db,
                """
                INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Teste');
                INSERT INTO "Patients" ("Id","ProviderId","FirstName","LastName") VALUES (@pa, @p, 'Ana', 'Silva');
                INSERT INTO "Notes" ("Id","ProviderId","PatientId","Status","InputMode","Format","RawTranscript","SignedAt","SignedByCrp")
                VALUES (@n, @p, @pa, 'Signed', 'Text', 'DAP', 'Texto antigo.', now(), '123456/06');
                """, ("p", provider), ("pa", Guid.NewGuid()), ("n", note));
            before = DateTimeOffset.UtcNow;
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, "2026-11-21-own-room.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-27-session-marks.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-28-tiss-guides.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-02-insurer-authorizations.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-02-pre-submission-checks.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-03-denial-history.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-12-04-speech-markers.sql"); // the bootstrap script already includes it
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
        int? days;
        DateTimeOffset startsAt;
        string? transcript;
        bool oldTable, freshTable;
        await using (var db = await old.OpenAsync(Ct))
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT p."TranscriptRetentionDays", p."TranscriptPurgeStartsAt", n."RawTranscript"
                  FROM "Providers" p JOIN "Notes" n ON n."ProviderId" = p."Id" WHERE p."Id" = @p
                """, db);
            command.Parameters.AddWithValue("p", provider);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            await reader.ReadAsync(Ct);
            days = reader.IsDBNull(0) ? null : reader.GetInt32(0);
            startsAt = reader.GetFieldValue<DateTimeOffset>(1);
            transcript = reader.IsDBNull(2) ? null : reader.GetString(2);
            await reader.DisposeAsync();
            oldTable = await TableExistsAsync(db, "Transcripts");
        }
        await using (var db = await fresh.OpenAsync(Ct))
        {
            freshTable = await TableExistsAsync(db, "Transcripts");
        }

        // Assert
        oldShape.Should().BeEquivalentTo(freshShape);
        oldTable.Should().BeFalse();
        freshTable.Should().BeFalse();
        // Existing providers: 90 days, and nothing deleted for 30 days (the re-run did not move the date).
        days.Should().Be(90);
        startsAt.Should().BeOnOrAfter(before.AddDays(30).AddMinutes(-1)).And.BeOnOrBefore(DateTimeOffset.UtcNow.AddDays(30).AddMinutes(1));
        transcript.Should().Be("Texto antigo.");
        freshShape.Should().Contain("Providers.TranscriptRetentionDays integer YES 90");
        freshShape.Should().Contain("Providers.TranscriptPurgeStartsAt timestamp with time zone NO now()");
        freshShape.Should().Contain("Notes.TranscriptPurgedAt timestamp with time zone YES ");
        freshShape.Should().Contain(s => s.StartsWith("Providers_TranscriptRetentionDays_ck"));
        freshShape.Should().Contain(s => s.StartsWith("Notes_TranscriptPurged_ck"));
        freshShape.Should().Contain(s => s.Contains("Notes_Provider_SignedAt_transcript_idx"));
        freshShape.Should().Contain(s => s.StartsWith("AuditEntries_subject_ck") && s.Contains("transcript_retention_changed")
            && s.Contains("pseudonymization_backfill_started"));
    }

    [Fact]
    public async Task TranscriptSourceMigration_TranscriptsTableWithRows_StopsWithAnError_AndChangesNothing()
    {
        // Arrange: a legacy Transcripts row.
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using (var db = await old.OpenAsync(Ct))
        {
            foreach (var file in PreviousMigrations)
            {
                await RunMigrationAsync(db, file);
            }
            await ExecuteAsync(db,
                """
                INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Teste');
                INSERT INTO "Patients" ("Id","ProviderId","FirstName","LastName") VALUES (@pa, @p, 'Ana', 'Silva');
                INSERT INTO "Sessions" ("Id","PatientId","ProviderId") VALUES (@s, @pa, @p);
                INSERT INTO "Transcripts" ("SessionId","Text") VALUES (@s, 'Texto legado.');
                """, ("p", Guid.NewGuid()), ("pa", Guid.NewGuid()), ("s", Guid.NewGuid()));
        }

        // Act
        var act = async () =>
        {
            await using var db = await old.OpenAsync(Ct);
            await RunMigrationAsync(db, MigrationFile);
        };

        // Assert: the error names the table; the table, its row and the old Providers columns are as they were.
        await act.Should().ThrowAsync<PostgresException>().WithMessage("*\"Transcripts\" table holds rows*");
        await using var check = await old.OpenAsync(Ct);
        (await ScalarAsync<long>(check, """SELECT count(*) FROM "Transcripts" """)).Should().Be(1);
        (await ScalarAsync<long>(check,
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'Providers' AND column_name LIKE 'Transcript%'""")).Should().Be(0);
    }

    [Fact]
    public async Task Constraints_RejectOtherPeriodsAndAPurgeMarkOnAnUnsignedNote_AndANewProviderStartsAtCreation()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var draft = await s.AddNoteAsync(provider, patient, DateTimeOffset.UtcNow, Ct);
        var signed = await s.AddNoteAsync(provider, patient, DateTimeOffset.UtcNow, Ct, signedAt: DateTimeOffset.UtcNow);

        // Act
        var period45 = async () => await s.ExecuteAsync("""UPDATE "Providers" SET "TranscriptRetentionDays" = 45 WHERE "Id" = @p""", Ct, ("p", provider));
        var purgedDraft = async () => await s.ExecuteAsync("""UPDATE "Notes" SET "TranscriptPurgedAt" = now() WHERE "Id" = @n""", Ct, ("n", draft));
        var purgedWithText = async () => await s.ExecuteAsync(
            """UPDATE "Notes" SET "RawTranscript" = 'x', "TranscriptPurgedAt" = now() WHERE "Id" = @n""", Ct, ("n", signed));
        await s.ExecuteAsync("""UPDATE "Providers" SET "TranscriptRetentionDays" = NULL WHERE "Id" = @p""", Ct, ("p", provider));
        await s.ExecuteAsync("""UPDATE "Notes" SET "RawTranscript" = NULL, "TranscriptPurgedAt" = now() WHERE "Id" = @n""", Ct, ("n", signed));
        await s.ExecuteAsync(
            """INSERT INTO "AuditEntries" ("ActorId","Action","FieldChanged","PreviousValue","NewValue","At") VALUES (@p, 'transcript_retention_changed', 'transcript_retention', '90', 'record', now())""",
            Ct, ("p", provider));

        // Assert
        await period45.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_TranscriptRetentionDays_ck*");
        await purgedDraft.Should().ThrowAsync<PostgresException>().WithMessage("*Notes_TranscriptPurged_ck*");
        await purgedWithText.Should().ThrowAsync<PostgresException>().WithMessage("*Notes_TranscriptPurged_ck*");
        (await s.CountAsync(
            """SELECT count(*) FROM "Providers" WHERE "Id" = @p AND "TranscriptPurgeStartsAt" <= now() AND "TranscriptPurgeStartsAt" > now() - interval '1 hour'""",
            Ct, ("p", provider))).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'transcript_retention_changed'""", Ct)).Should().Be(1);
    }

    private static async Task<bool> TableExistsAsync(NpgsqlConnection db, string table)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass('public.\"' || @t || '\"') IS NOT NULL", db);
        command.Parameters.AddWithValue("t", table);
        return (bool)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task RunMigrationAsync(NpgsqlConnection db, string file)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", file), Ct);
        await using var command = new NpgsqlCommand(sql, db);
        await command.ExecuteNonQueryAsync(Ct);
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

    private static async Task<List<string>> ShapeAsync(ScratchDatabase scratch)
    {
        await using var db = await scratch.OpenAsync(Ct);
        var tables = string.Join(", ", Tables.Select(t => $"'{t}'"));
        var regclasses = string.Join(", ", Tables.Append("AuditEntries").Select(t => $"'\"{t}\"'::regclass"));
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
