using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-11-21-own-room.sql against the previous schema and the bootstrap script, the guarded recreation
// of the legacy RoomSessions table and the new constraints (design/specs/2026-11-21-own-room-call-design.md §2).
[Collection(SharedAppHostCollection.Name)]
public class OwnRoomMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-11-21-own-room.sql";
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
        "2026-11-17-pseudonymization.sql", "2026-11-19-transcript-source.sql",
    ];

    private static readonly string[] Tables = ["RoomSessions", "Providers", "Appointments", "AudioDestructionLogs"];

    [Fact]
    public async Task OwnRoomMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema_AndRecreatesTheEmptyTable()
    {
        // Arrange: a provider written before the migration.
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        var provider = Guid.NewGuid();
        await using (var db = await old.OpenAsync(Ct))
        {
            foreach (var file in PreviousMigrations)
            {
                await RunMigrationAsync(db, file);
            }
            await ExecuteAsync(db,
                """INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Teste')""",
                ("p", provider));
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, MigrationFile);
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
        bool offer;
        await using (var db = await old.OpenAsync(Ct))
        {
            offer = await ScalarAsync<bool>(db, $"""SELECT "OfferOwnRoom" FROM "Providers" WHERE "Id" = '{provider}'""");
        }

        // Assert
        oldShape.Should().BeEquivalentTo(freshShape);
        offer.Should().BeFalse();
        freshShape.Should().Contain("Providers.OfferOwnRoom boolean NO false");
        freshShape.Should().Contain("RoomSessions.ProviderId uuid NO ");
        freshShape.Should().Contain("RoomSessions.EntryTokenHash bytea YES ");
        freshShape.Should().Contain("RoomSessions.EntryTokenProtected bytea YES ");
        freshShape.Should().Contain(s => s.StartsWith("RoomSessions_Token_ck") && s.Contains("EntryTokenProtected"));
        freshShape.Should().Contain("RoomSessions.TokenIssuedAt timestamp with time zone YES ");
        freshShape.Should().Contain("RoomSessions.FailedBirthDateCount integer NO 0");
        freshShape.Should().Contain("RoomSessions.PatientJoinedAt timestamp with time zone YES ");
        freshShape.Should().Contain("RoomSessions.AdmittedAt timestamp with time zone YES ");
        freshShape.Should().Contain("RoomSessions.StartedAt timestamp with time zone YES ");
        freshShape.Should().Contain("RoomSessions.EndedAt timestamp with time zone YES ");
        freshShape.Should().Contain("RoomSessions.RejoinCount integer NO 0");
        freshShape.Should().Contain("RoomSessions.RelayUsed boolean NO false");
        freshShape.Should().Contain("RoomSessions.CreatedAt timestamp with time zone NO now()");
        freshShape.Should().Contain(s => s.StartsWith("RoomSessions_Appointment_fk") && s.Contains("\"Appointments\"(\"Id\", \"ProviderId\")")
            && s.Contains("CASCADE"));
        freshShape.Should().Contain(s => s.StartsWith("RoomSessions_EntryTokenHash_key UNIQUE"));
        freshShape.Should().Contain(s => s.StartsWith("RoomSessions_FailedBirthDateCount_ck"));
        freshShape.Should().NotContain(s => s.StartsWith("RoomSessions_AppointmentId_fkey"));
        freshShape.Should().Contain(s => s.StartsWith("Appointments_Id_ProviderId_key UNIQUE"));
        freshShape.Should().Contain(s => s.StartsWith("AudioDestructionLogs_Sources_ck") && s.Contains("'room'::text"));
        freshShape.Should().Contain(s => s.StartsWith("AuditEntries_subject_ck") && s.Contains("room_link_issued") && s.Contains("room_patient_joined")
            && s.Contains("room_patient_admitted") && s.Contains("room_ended") && s.Contains("room_settings_changed")
            && s.Contains("transcript_retention_changed"));
    }

    [Fact]
    public async Task OwnRoomMigration_LegacyRoomSessionsWithRows_StopsWithAnError_AndChangesNothing()
    {
        // Arrange: a legacy RoomSessions row.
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
                INSERT INTO "Appointments" ("Id","ProviderId","PatientId","StartsAt","EndsAt") VALUES (@a, @p, @pa, now(), now() + interval '50 minutes');
                INSERT INTO "RoomSessions" ("AppointmentId") VALUES (@a);
                """, ("p", Guid.NewGuid()), ("pa", Guid.NewGuid()), ("a", Guid.NewGuid()));
        }

        // Act
        var act = async () =>
        {
            await using var db = await old.OpenAsync(Ct);
            await RunMigrationAsync(db, MigrationFile);
        };

        // Assert: the error names the table; the row and the old columns are as they were, and nothing else changed.
        await act.Should().ThrowAsync<PostgresException>().WithMessage("*\"RoomSessions\" table holds rows*");
        await using var check = await old.OpenAsync(Ct);
        (await ScalarAsync<long>(check, """SELECT count(*) FROM "RoomSessions" """)).Should().Be(1);
        (await ScalarAsync<long>(check,
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'RoomSessions' AND column_name = 'ProviderId'""")).Should().Be(0);
        (await ScalarAsync<long>(check,
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'Providers' AND column_name = 'OfferOwnRoom'""")).Should().Be(0);
    }

    [Fact]
    public async Task Constraints_RejectAForeignProviderABadCountADuplicateTokenAndARoomDictation_AndAuditAcceptsTheNewActions()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var other = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var appointment = await s.AddAppointmentAsync(provider, patient, DateTimeOffset.UtcNow.AddDays(1), "scheduled", Ct);
        var second = await s.AddAppointmentAsync(provider, patient, DateTimeOffset.UtcNow.AddDays(2), "scheduled", Ct);
        var hash = new byte[32];
        Task Room(Guid a, Guid p, object tokenHash, int failed = 0) => s.ExecuteAsync(
            """
            INSERT INTO "RoomSessions" ("AppointmentId","ProviderId","EntryTokenHash","TokenIssuedAt","FailedBirthDateCount")
            VALUES (@a, @p, @h, CASE WHEN @hasToken THEN now() END, @f)
            """, Ct, ("a", a), ("p", p), ("h", tokenHash), ("hasToken", tokenHash is byte[]), ("f", failed));
        const string destruction =
            """
            INSERT INTO "AudioDestructionLogs" ("SessionId","ProviderId","PatientId","RecordingMode","Sources","Outcome")
            VALUES (gen_random_uuid(), @p, @pa, @mode, @src, 'transcribed')
            """;

        // Act
        await Room(appointment, provider, hash);
        var foreignProvider = async () => await Room(second, other, DBNull.Value);
        var badCount = async () => await Room(second, provider, DBNull.Value, failed: 6);
        var duplicateToken = async () => await Room(second, provider, hash);
        var secondRoom = async () => await Room(appointment, provider, DBNull.Value);
        await s.ExecuteAsync(destruction, Ct, ("p", provider), ("pa", patient), ("mode", "session"), ("src", new[] { "room", "in_person" }));
        var roomDictation = async () => await s.ExecuteAsync(destruction, Ct, ("p", provider), ("pa", patient), ("mode", "dictation"), ("src", new[] { "room" }));
        foreach (var action in new[] { "room_link_issued", "room_patient_joined", "room_patient_admitted", "room_ended", "room_settings_changed" })
        {
            await s.ExecuteAsync(
                """INSERT INTO "AuditEntries" ("ActorId","Action","FieldChanged","NewValue","At") VALUES (@p, @action, 'room', @a::text, now())""",
                Ct, ("p", provider), ("action", action), ("a", appointment));
        }

        // Assert
        await foreignProvider.Should().ThrowAsync<PostgresException>().WithMessage("*RoomSessions_Appointment_fk*");
        await badCount.Should().ThrowAsync<PostgresException>().WithMessage("*RoomSessions_FailedBirthDateCount_ck*");
        await duplicateToken.Should().ThrowAsync<PostgresException>().WithMessage("*RoomSessions_EntryTokenHash_key*");
        await secondRoom.Should().ThrowAsync<PostgresException>().WithMessage("*RoomSessions_AppointmentId_key*");
        await roomDictation.Should().ThrowAsync<PostgresException>().WithMessage("*AudioDestructionLogs_Sources_ck*");
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" LIKE 'room\_%'""", Ct)).Should().Be(5);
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
