using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-02-insurer-authorizations.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-02-insurer-authorizations-design.md §2): InsurerAuthorizations becomes a patient plan's authorization,
// SessionsPerformed goes (performed is computed), TissGuides.AuthorizationId is provider- and plan-checked.
[Collection(SharedAppHostCollection.Name)]
public class InsurerAuthorizationsMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-02-insurer-authorizations.sql";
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
        "2026-11-28-tiss-guides.sql",
    ];

    private static readonly string[] Tables = ["InsurerAuthorizations", "PatientPlans", "TissGuides", "AuditEntries"];

    [Fact]
    public async Task InsurerAuthorizationsMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().NotContain(x => x.StartsWith("InsurerAuthorizations.SessionsPerformed"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerAuthorizations.ProviderId uuid NO"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerAuthorizations.PatientPlanId uuid NO"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerAuthorizations.ProcedureCode text NO"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerAuthorizations.AuthorizationDate date NO"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerAuthorizations.Note text YES"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerAuthorizations.CreatedAt timestamp with time zone NO"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerAuthorizations_Plan_Number_key") && x.Contains("ProviderId") && x.Contains("PatientPlanId"));
        freshShape.Should().Contain(x => x.StartsWith("TissGuides_Authorization_fk") && x.Contains("ON DELETE SET NULL"));
        freshShape.Should().NotContain(x => x.StartsWith("TissGuides_AuthorizationId_fkey"));
        freshShape.Should().Contain("trigger InsurerAuthorizations_patient_not_discarded");
    }

    [Fact]
    public async Task InsurerAuthorizationsMigration_ExistingRows_StopsWithAnErrorAndChangesNothing()
    {
        // Arrange
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using var db = await old.OpenAsync(Ct);
        foreach (var file in PreviousMigrations)
        {
            await RunMigrationAsync(db, file);
        }
        var (provider, patient, insurer) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(db,
            """
            INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Ana');
            INSERT INTO "Patients" ("Id","ProviderId","FirstName","LastName") VALUES (@pa, @p, 'Ana', 'Silva');
            INSERT INTO "Insurers" ("Id","ProviderId","Name") VALUES (@i, @p, 'Operadora');
            INSERT INTO "InsurerAuthorizations" ("PatientId","InsurerId","Number","SessionsAuthorized","ValidFrom","ValidUntil")
            VALUES (@pa, @i, '123', 12, '2026-11-01', '2026-12-31');
            """, ("p", provider), ("pa", patient), ("i", insurer));

        // Act
        var run = async () => await RunMigrationAsync(db, MigrationFile);

        // Assert
        await run.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations has rows*");
        await ExecuteAsync(db, "ROLLBACK");
        await using var check = new NpgsqlCommand(
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'InsurerAuthorizations' AND column_name IN ('PatientPlanId', 'ProviderId')""", db);
        ((long)(await check.ExecuteScalarAsync(Ct))!).Should().Be(0);
        await using var performed = new NpgsqlCommand(
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'InsurerAuthorizations' AND column_name = 'SessionsPerformed'""", db);
        ((long)(await performed.ExecuteScalarAsync(Ct))!).Should().Be(1);
    }

    [Fact]
    public async Task InsurerAuthorizationsMigration_RunAgainWithRows_KeepsThem()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        await InsertAsync(s, x, "A1");
        await using var db = await s.OpenAsync(Ct);

        // Act
        await RunMigrationAsync(db, MigrationFile);

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "InsurerAuthorizations" """, Ct)).Should().Be(1);
    }

    private sealed record Seeded(Guid Provider, Guid Patient, Guid Insurer, Guid Plan);

    private static async Task<Seeded> SeedAsync(RetentionScratch s)
    {
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var (insurer, plan) = (Guid.NewGuid(), Guid.NewGuid());
        await s.ExecuteAsync(
            """
            INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry") VALUES (@i, @p, 'Op ' || @i::text, '123456');
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber","IsPrimary") VALUES (@pl, @p, @pa, @i, '0001', true);
            """, Ct, ("i", insurer), ("p", provider), ("pa", patient), ("pl", plan));
        return new Seeded(provider, patient, insurer, plan);
    }

    private static Task InsertAsync(
        RetentionScratch s, Seeded x, string number, int sessions = 12, string from = "2026-11-01", string until = "2026-12-31",
        string code = "50000470", string? note = null, Guid? plan = null, Guid? patient = null, Guid? insurer = null, Guid? provider = null,
        Guid? id = null) =>
        s.ExecuteAsync(
            """
            INSERT INTO "InsurerAuthorizations" ("Id","ProviderId","PatientId","InsurerId","PatientPlanId","ProcedureCode","Number","AuthorizationDate",
                                                 "SessionsAuthorized","ValidFrom","ValidUntil","Note")
            VALUES (@id, @p, @pa, @i, @pl, @code, @num, '2026-10-30', @n, @f::date, @u::date, @note)
            """, Ct, ("id", id ?? Guid.NewGuid()), ("p", provider ?? x.Provider), ("pa", patient ?? x.Patient), ("i", insurer ?? x.Insurer),
            ("pl", plan ?? x.Plan), ("code", code), ("num", number), ("n", sessions), ("f", from), ("u", until), ("note", (object?)note ?? DBNull.Value));

    [Fact]
    public async Task Constraints_Authorizations_RejectBadValuesAndForeignRows()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        var other = await SeedAsync(s);
        var secondInsurer = Guid.NewGuid();
        var secondPlan = Guid.NewGuid();
        var otherPatient = await s.AddPatientAsync(x.Provider, "Bia", Ct);
        await s.ExecuteAsync(
            """
            INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry") VALUES (@i, @p, 'Segunda', '654321');
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber") VALUES (@pl, @p, @pa, @i, '0002');
            """, Ct, ("i", secondInsurer), ("p", x.Provider), ("pa", x.Patient), ("pl", secondPlan));

        // Act
        await InsertAsync(s, x, new string('9', 20));
        var zeroSessions = async () => await InsertAsync(s, x, "N1", sessions: 0);
        var emptyNumber = async () => await InsertAsync(s, x, "");
        var longNumber = async () => await InsertAsync(s, x, new string('1', 21));
        var backwards = async () => await InsertAsync(s, x, "N2", from: "2026-12-31", until: "2026-11-01");
        var longNote = async () => await InsertAsync(s, x, "N3", note: new string('n', 201));
        var duplicate = async () => await InsertAsync(s, x, new string('9', 20));
        var unknownCode = async () => await InsertAsync(s, x, "N4", code: "99999999");
        var foreignPlan = async () => await InsertAsync(s, x, "N5", plan: other.Plan);
        var foreignProvider = async () => await InsertAsync(s, x, "N6", provider: other.Provider);
        var plansOtherPatient = async () => await InsertAsync(s, x, "N7", patient: otherPatient);
        var plansOtherInsurer = async () => await InsertAsync(s, x, "N8", insurer: secondInsurer);
        await InsertAsync(s, x, new string('9', 20), plan: secondPlan, insurer: secondInsurer);

        // Assert
        await zeroSessions.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_Sessions_ck*");
        await emptyNumber.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_Number_ck*");
        await longNumber.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_Number_ck*");
        await backwards.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_Dates_ck*");
        await longNote.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_Note_ck*");
        await duplicate.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_Plan_Number_key*");
        await unknownCode.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_ProcedureCode_fkey*");
        await foreignPlan.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_PatientPlan_fk*");
        await foreignProvider.Should().ThrowAsync<PostgresException>().WithMessage("*_fk*");
        await plansOtherPatient.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_PatientPlan_fk*");
        await plansOtherInsurer.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerAuthorizations_PatientPlan_fk*");
        (await s.CountAsync("""SELECT count(*) FROM "InsurerAuthorizations" """, Ct)).Should().Be(2);
    }

    [Fact]
    public async Task GuideLink_OnlyToAnAuthorizationOfItsOwnPlan_AndDeletingTheAuthorizationUnlinks()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        var secondInsurer = Guid.NewGuid();
        var secondPlan = Guid.NewGuid();
        await s.ExecuteAsync(
            """
            INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry") VALUES (@i, @p, 'Segunda', '654321');
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber") VALUES (@pl, @p, @pa, @i, '0002');
            """, Ct, ("i", secondInsurer), ("p", x.Provider), ("pa", x.Patient), ("pl", secondPlan));
        var authorization = Guid.NewGuid();
        await InsertAsync(s, x, "A1", id: authorization);
        async Task Guide(Guid plan, Guid insurer)
        {
            var note = await s.AddNoteAsync(x.Provider, x.Patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);
            await s.ExecuteAsync(
                """
                INSERT INTO "TissGuides" ("NoteId","InsurerId","ProviderId","PatientId","PatientPlanId","ServiceDate","GuideNumber","AuthorizationId")
                VALUES (@n, @i, @p, @pa, @pl, current_date, gen_random_uuid()::text, @a)
                """, Ct, ("n", note), ("i", insurer), ("p", x.Provider), ("pa", x.Patient), ("pl", plan), ("a", authorization));
        }

        // Act
        var wrongPlan = async () => await Guide(secondPlan, secondInsurer);
        await Guide(x.Plan, x.Insurer);
        await s.ExecuteAsync("""DELETE FROM "InsurerAuthorizations" """, Ct);

        // Assert
        await wrongPlan.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Authorization_fk*");
        (await s.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "AuthorizationId" IS NULL AND "ProviderId" = @p""", Ct, ("p", x.Provider))).Should().Be(1);
    }

    [Fact]
    public async Task Triggers_DiscardedPatient_TakesNoNewAuthorizations_AndTheAuditActionIsAccepted()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        await s.MarkDiscardedAsync(x.Patient, DateTimeOffset.UtcNow, Ct);

        // Act
        var insert = async () => await InsertAsync(s, x, "A1");
        await s.ExecuteAsync(
            """INSERT INTO "AuditEntries" ("Id","ActorId","Action","FieldChanged","At") VALUES (gen_random_uuid(), gen_random_uuid(), 'authorization_changed', 'x', now())""", Ct);

        // Assert
        await insert.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "ANDIS");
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
