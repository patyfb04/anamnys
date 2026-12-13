using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-12-safety-plan.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-12-safety-plan-design.md §2): SafetyPlans is new (versions per patient, at most one draft and one
// signed, cascade from Patients) and the AccessLogs resource check gains safety_plan.
[Collection(SharedAppHostCollection.Name)]
public class SafetyPlanMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-12-safety-plan.sql";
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
        "2026-12-03-denial-history.sql", "2026-12-04-speech-markers.sql", "2026-12-06-phi-read-logging.sql", "2026-12-12-mom-licence.sql",
    ];

    private static readonly string[] Tables = ["SafetyPlans", "AccessLogs"];

    [Fact]
    public async Task SafetyPlanMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans.Version integer NO"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans.Status text NO") && x.Contains("'draft'"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans.Contacts jsonb NO") && x.Contains("'[]'"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans.ReviewOn date YES"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans.SignedByCrp text YES"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans.SupersededAt timestamp with time zone YES"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans_Patient_fk") && x.Contains("ON DELETE CASCADE"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans_Status_ck") && x.Contains("superseded"));
        freshShape.Should().Contain(x => x.StartsWith("SafetyPlans_PatientId_Version_key") && x.Contains("UNIQUE"));
        freshShape.Should().Contain(x => x.StartsWith("CREATE UNIQUE INDEX \"SafetyPlans_OneDraft_key\"") && x.Contains("'draft'"));
        freshShape.Should().Contain(x => x.StartsWith("CREATE UNIQUE INDEX \"SafetyPlans_OneSigned_key\"") && x.Contains("'signed'"));
        freshShape.Should().Contain(x => x.StartsWith("AccessLogs_Resource_ck") && x.Contains("'safety_plan'") && x.Contains("'export'"));
        freshShape.Should().NotContain(x => x.StartsWith("trigger ") && x.Contains("safety", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Indexes_AllowOneDraftAndOneSigned_AndManySuperseded()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await InsertAsync(s, provider, patient, 1, "superseded");
        await InsertAsync(s, provider, patient, 2, "superseded");
        await InsertAsync(s, provider, patient, 3, "signed");
        await InsertAsync(s, provider, patient, 4, "draft");

        // Act
        var secondDraft = () => InsertAsync(s, provider, patient, 5, "draft");
        var secondSigned = () => InsertAsync(s, provider, patient, 6, "signed");
        var sameVersion = () => InsertAsync(s, provider, patient, 2, "superseded");

        // Assert
        foreach (var act in new[] { secondDraft, secondSigned, sameVersion })
        {
            (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        }
        (await s.CountAsync("""SELECT count(*) FROM "SafetyPlans" WHERE "PatientId" = @pa""", Ct, ("pa", patient))).Should().Be(4);
    }

    [Fact]
    public async Task Checks_RefuseUnknownStatus_AndAccessLogsAcceptSafetyPlan()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);

        // Act
        var badStatus = () => InsertAsync(s, provider, patient, 1, "archived");
        await s.ExecuteAsync(
            """INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Resource") VALUES (@p, 'provider', @p::text, 'safety_plan', @pa, 'safety_plan')""",
            Ct, ("p", provider), ("pa", patient));

        // Assert
        (await badStatus.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        (await s.CountAsync("""SELECT count(*) FROM "AccessLogs" WHERE "Resource" = 'safety_plan'""", Ct)).Should().Be(1);
    }

    [Fact]
    public async Task ForeignPatient_IsRefused_AndDeletingThePatient_RemovesThePlans()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var stranger = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await InsertAsync(s, provider, patient, 1, "signed");
        await InsertAsync(s, provider, patient, 2, "draft");

        // Act
        var foreign = () => InsertAsync(s, stranger, patient, 3, "superseded");
        (await foreign.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
        await s.ExecuteAsync("""DELETE FROM "Patients" WHERE "Id" = @pa""", Ct, ("pa", patient));

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "SafetyPlans" WHERE "PatientId" = @pa""", Ct, ("pa", patient))).Should().Be(0);
    }

    [Fact]
    public async Task SafetyPlanMigration_RunAgainWithRows_KeepsThem()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await InsertAsync(s, provider, patient, 1, "signed");
        await s.ExecuteAsync(
            """INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Resource") VALUES (@p, 'provider', @p::text, 'safety_plan', @pa, 'safety_plan')""",
            Ct, ("p", provider), ("pa", patient));
        await using var db = await s.OpenAsync(Ct);

        // Act
        await RunMigrationAsync(db, MigrationFile);

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "SafetyPlans" """, Ct)).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "AccessLogs" WHERE "Resource" = 'safety_plan'""", Ct)).Should().Be(1);
    }

    private static Task InsertAsync(RetentionScratch s, Guid provider, Guid patient, int version, string status) =>
        s.ExecuteAsync(
            """
            INSERT INTO "SafetyPlans" ("ProviderId","PatientId","Version","Status","SignedAt","SupersededAt")
            VALUES (@p, @pa, @v, @st, CASE WHEN @st <> 'draft' THEN now() END, CASE WHEN @st = 'superseded' THEN now() END)
            """, Ct, ("p", provider), ("pa", patient), ("v", version), ("st", status));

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
