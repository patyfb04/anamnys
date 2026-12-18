using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-11-27-session-marks.sql against the previous schema and the bootstrap script, and the constraints
// of SessionMarks (design/specs/2026-11-27-instrumented-room-design.md §2).
[Collection(SharedAppHostCollection.Name)]
public class SessionMarksMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-11-27-session-marks.sql";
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
        "2026-11-17-pseudonymization.sql", "2026-11-19-transcript-source.sql", "2026-11-21-own-room.sql",
    ];

    private static readonly string[] Tables = ["SessionMarks", "Notes", "ExcerptRefs"];

    [Fact]
    public async Task SessionMarksMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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

        // Assert
        oldShape.Should().BeEquivalentTo(freshShape);
        freshShape.Should().Contain("SessionMarks.AtMs integer NO ");
        freshShape.Should().Contain("SessionMarks.Label text YES ");
        freshShape.Should().Contain("SessionMarks.ExcerptRefId uuid YES ");
        freshShape.Should().Contain("SessionMarks.CreatedAt timestamp with time zone NO now()");
        freshShape.Should().Contain(s => s.StartsWith("SessionMarks_Note_fk") && s.Contains("\"Notes\"(\"Id\", \"ProviderId\")") && s.Contains("CASCADE"));
        freshShape.Should().Contain(s => s.StartsWith("SessionMarks_ExcerptRefId_fkey") && s.Contains("SET NULL"));
        freshShape.Should().Contain(s => s.Contains("SessionMarks_ProviderId_NoteId_idx"));
        freshShape.Should().Contain(s => s.StartsWith("AuditEntries_subject_ck") && s.Contains("session_mark_created")
            && s.Contains("session_mark_removed") && s.Contains("session_mark_relabelled") && s.Contains("room_settings_changed"));
    }

    [Fact]
    public async Task Constraints_RejectALongLabelANegativeTimeAForeignNote_AcceptTranscriptExcerpts_CascadeAndSetNull()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var other = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, DateTimeOffset.UtcNow, Ct);
        Task Mark(Guid p, Guid n, int atMs, string? label, Guid? excerpt = null) => s.ExecuteAsync(
            """
            INSERT INTO "SessionMarks" ("ProviderId","NoteId","RecordingId","AtMs","Label","ExcerptRefId")
            VALUES (@p, @n, gen_random_uuid(), @at, @label, @e)
            """, Ct, ("p", p), ("n", n), ("at", atMs), ("label", (object?)label ?? DBNull.Value), ("e", (object?)excerpt ?? DBNull.Value));
        Task Excerpt(Guid id, string sourceType, string kind) => s.ExecuteAsync(
            """
            INSERT INTO "ExcerptRefs" ("Id","ProviderId","SourceType","SourceId","Kind","OffsetStart","OffsetEnd","Quote","DatedAt")
            VALUES (@id, @p, @t, @n, @k, 10, 20, 'trecho', now())
            """, Ct, ("id", id), ("p", provider), ("t", sourceType), ("n", note), ("k", kind));
        var excerptId = Guid.NewGuid();

        // Act
        await Mark(provider, note, 0, new string('a', 80));
        var longLabel = async () => await Mark(provider, note, 1000, new string('a', 81));
        var negative = async () => await Mark(provider, note, -1, null);
        var foreignNote = async () => await Mark(other, note, 1000, null);
        await Excerpt(excerptId, "transcript", "exact");
        var unknownSource = async () => await Excerpt(Guid.NewGuid(), "audio", "exact");
        await Mark(provider, note, 5000, "momento", excerptId);
        await s.ExecuteAsync("""DELETE FROM "ExcerptRefs" WHERE "Id" = @e""", Ct, ("e", excerptId));
        var nulled = await s.CountAsync("""SELECT count(*) FROM "SessionMarks" WHERE "AtMs" = 5000 AND "ExcerptRefId" IS NULL""", Ct);
        foreach (var action in new[] { "session_mark_created", "session_mark_removed", "session_mark_relabelled" })
        {
            await s.ExecuteAsync(
                """INSERT INTO "AuditEntries" ("ActorId","Action","FieldChanged","NewValue","At") VALUES (@p, @action, 'session_mark', @n::text, now())""",
                Ct, ("p", provider), ("action", action), ("n", note));
        }
        await s.ExecuteAsync("""DELETE FROM "Notes" WHERE "Id" = @n""", Ct, ("n", note));

        // Assert
        await longLabel.Should().ThrowAsync<PostgresException>().WithMessage("*SessionMarks_Label_ck*");
        await negative.Should().ThrowAsync<PostgresException>().WithMessage("*SessionMarks_AtMs_ck*");
        await foreignNote.Should().ThrowAsync<PostgresException>().WithMessage("*SessionMarks_Note_fk*");
        await unknownSource.Should().ThrowAsync<PostgresException>().WithMessage("*ExcerptRefs_SourceType_ck*");
        nulled.Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "SessionMarks" """, Ct)).Should().Be(0);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" LIKE 'session\_mark\_%'""", Ct)).Should().Be(3);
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
