using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-06-phi-read-logging.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-06-phi-read-logging-design.md §3): AccessLogs gains the patient, the item read, the 15-minute window,
// the counter and the last read, one row per window (NULLS NOT DISTINCT); AppointmentHistory is new; both cascade from Patients.
[Collection(SharedAppHostCollection.Name)]
public class PhiReadLoggingMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-06-phi-read-logging.sql";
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
        "2026-12-03-denial-history.sql", "2026-12-04-speech-markers.sql",
    ];

    private static readonly string[] Tables = ["AccessLogs", "AppointmentHistory"];

    [Fact]
    public async Task PhiReadLoggingMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs.PatientId uuid YES"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs.Resource text NO") && x.Contains("'record'"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs.ResourceId uuid YES"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs.WindowStart timestamp with time zone NO"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs.Count integer NO") && x.EndsWith(" 1"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs.LastAt timestamp with time zone NO"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs_Patient_fk") && x.Contains("ON DELETE CASCADE"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs_Resource_ck") && x.Contains("speech_markers"));
        freshShape.Should().Contain(x => x.StartsWith("CREATE UNIQUE INDEX \"AccessLogs_Window_key\"") && x.Contains("NULLS NOT DISTINCT"));
        freshShape.Should().Contain(x => x.StartsWith("CREATE INDEX \"AccessLogs_ProviderId_PatientId_LastAt_idx\""));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory.AppointmentId uuid YES"));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory.Action text NO"));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory_Patient_fk") && x.Contains("ON DELETE CASCADE"));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory_Action_ck") && x.Contains("block_cancelled") && x.Contains("status_changed"));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory_ActorType_ck") && x.Contains("system"));
        freshShape.Should().NotContain(x => x.Contains("AppointmentHistory_AppointmentId_fkey"));
    }

    [Fact]
    public async Task AccessLogs_SameWindowWithNullResourceId_ConflictsOnTheWindowKey()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var window = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        const string upsert =
            """
            INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Resource","ResourceId","WindowStart","At","LastAt")
            VALUES (@p, 'provider', @p::text, 'record', @pa, 'record', NULL, @w, @w, @w)
            ON CONFLICT ("ProviderId","ActorType","Actor","PatientId","Resource","ResourceId","WindowStart")
            DO UPDATE SET "Count" = "AccessLogs"."Count" + 1
            """;

        // Act
        await s.ExecuteAsync(upsert, Ct, ("p", provider), ("pa", patient), ("w", window));
        await s.ExecuteAsync(upsert, Ct, ("p", provider), ("pa", patient), ("w", window));

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "AccessLogs" WHERE "PatientId" = @pa""", Ct, ("pa", patient))).Should().Be(1);
        (await s.CountAsync("""SELECT sum("Count") FROM "AccessLogs" WHERE "PatientId" = @pa""", Ct, ("pa", patient))).Should().Be(2);
    }

    [Fact]
    public async Task Checks_RefuseUnknownKindsActionsAndActors()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);

        // Act
        var badResource = () => s.ExecuteAsync(
            """INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Resource") VALUES (@p, 'provider', 'x', 'x', @pa, 'diary')""",
            Ct, ("p", provider), ("pa", patient));
        var zeroCount = () => s.ExecuteAsync(
            """INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Count") VALUES (@p, 'provider', 'x', 'x', @pa, 0)""",
            Ct, ("p", provider), ("pa", patient));
        var badAction = () => s.ExecuteAsync(
            """INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","ActorType","Action") VALUES (@p, @pa, 'provider', 'moved')""",
            Ct, ("p", provider), ("pa", patient));
        var badActor = () => s.ExecuteAsync(
            """INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","ActorType","Action") VALUES (@p, @pa, 'staff', 'created')""",
            Ct, ("p", provider), ("pa", patient));
        var badStatus = () => s.ExecuteAsync(
            """INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","ActorType","Action","ToStatus") VALUES (@p, @pa, 'provider', 'attended', 'done')""",
            Ct, ("p", provider), ("pa", patient));

        // Assert
        foreach (var act in new[] { badResource, zeroCount, badAction, badActor, badStatus })
        {
            (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        }
    }

    [Fact]
    public async Task ForeignPatient_IsRefused_AndDeletingThePatient_RemovesBothTables()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var stranger = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await s.ExecuteAsync(
            """
            INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Resource") VALUES (@p, 'provider', @p::text, 'note', @pa, 'note');
            INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","AppointmentId","ActorType","Action") VALUES (@p, @pa, gen_random_uuid(), 'provider', 'created');
            """, Ct, ("p", provider), ("pa", patient));
        var foreign = () => s.ExecuteAsync(
            """INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","ActorType","Action") VALUES (@p, @pa, 'provider', 'created')""",
            Ct, ("p", stranger), ("pa", patient));

        // Act
        (await foreign.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
        await s.ExecuteAsync("""DELETE FROM "Patients" WHERE "Id" = @pa""", Ct, ("pa", patient));

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "AccessLogs" WHERE "PatientId" = @pa""", Ct, ("pa", patient))).Should().Be(0);
        (await s.CountAsync("""SELECT count(*) FROM "AppointmentHistory" WHERE "PatientId" = @pa""", Ct, ("pa", patient))).Should().Be(0);
    }

    [Fact]
    public async Task PhiReadLoggingMigration_RunAgainWithRows_KeepsThem()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await s.ExecuteAsync(
            """
            INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Resource","Count") VALUES (@p, 'provider', @p::text, 'note', @pa, 'note', 3);
            INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","ActorType","Action") VALUES (@p, @pa, 'system', 'created');
            """, Ct, ("p", provider), ("pa", patient));
        await using var db = await s.OpenAsync(Ct);

        // Act
        await RunMigrationAsync(db, MigrationFile);

        // Assert
        (await s.CountAsync("""SELECT sum("Count") FROM "AccessLogs" """, Ct)).Should().Be(3);
        (await s.CountAsync("""SELECT count(*) FROM "AppointmentHistory" """, Ct)).Should().Be(1);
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
