using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-02-pre-submission-checks.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-02-pre-submission-checks-design.md §2): InsurerRules is new, DenialFlags keeps only dismissals (provider,
// fingerprint, nullable message), the two audit actions are accepted.
[Collection(SharedAppHostCollection.Name)]
public class PreSubmissionChecksMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-02-pre-submission-checks.sql";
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
        "2026-11-28-tiss-guides.sql", "2026-12-02-insurer-authorizations.sql",
    ];

    private static readonly string[] Tables = ["InsurerRules", "DenialFlags", "TissGuides", "AuditEntries"];

    [Fact]
    public async Task PreSubmissionChecksMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().Contain(x => x.StartsWith("InsurerRules.CidPrefixes ARRAY YES"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerRules.MinDurationMinutes integer YES"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerRules.RequiresAuthorization boolean NO"));
        freshShape.Should().Contain(x => x.StartsWith("InsurerRules_Insurer_Code_key"));
        freshShape.Should().Contain(x => x.StartsWith("DenialFlags.ProviderId uuid NO"));
        freshShape.Should().Contain(x => x.StartsWith("DenialFlags.Fingerprint text NO"));
        freshShape.Should().Contain(x => x.StartsWith("DenialFlags.Message text YES"));
        freshShape.Should().Contain(x => x.StartsWith("DenialFlags_Guide_Rule_Fingerprint_key"));
        freshShape.Should().Contain(x => x.StartsWith("DenialFlags_Guide_fk") && x.Contains("ON DELETE CASCADE"));
        freshShape.Should().NotContain(x => x.StartsWith("DenialFlags_GuideId_fkey"));
        freshShape.Should().Contain(x => x.StartsWith("TissGuides_Id_ProviderId_key"));
    }

    [Fact]
    public async Task PreSubmissionChecksMigration_ExistingFlagRows_StopsWithAnErrorAndChangesNothing()
    {
        // Arrange
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using var db = await old.OpenAsync(Ct);
        foreach (var file in PreviousMigrations)
        {
            await RunMigrationAsync(db, file);
        }
        var (provider, patient, note, plan, insurer, guide) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(db,
            """
            INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Ana');
            INSERT INTO "Patients" ("Id","ProviderId","FirstName","LastName") VALUES (@pa, @p, 'Ana', 'Silva');
            INSERT INTO "Notes" ("Id","ProviderId","PatientId","Status","InputMode","Format") VALUES (@n, @p, @pa, 'ReadyForReview', 'Text', 'PtFunctional');
            INSERT INTO "Insurers" ("Id","ProviderId","Name") VALUES (@i, @p, 'Operadora');
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber") VALUES (@pl, @p, @pa, @i, '1');
            INSERT INTO "TissGuides" ("Id","NoteId","InsurerId","ProviderId","PatientId","PatientPlanId","ServiceDate") VALUES (@g, @n, @i, @p, @pa, @pl, current_date);
            INSERT INTO "DenialFlags" ("GuideId","RuleKey","Message") VALUES (@g, 'x', 'y');
            """, ("p", provider), ("pa", patient), ("n", note), ("pl", plan), ("i", insurer), ("g", guide));

        // Act
        var run = async () => await RunMigrationAsync(db, MigrationFile);

        // Assert
        await run.Should().ThrowAsync<PostgresException>().WithMessage("*DenialFlags has rows*");
        await ExecuteAsync(db, "ROLLBACK");
        await using var check = new NpgsqlCommand(
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'DenialFlags' AND column_name IN ('Fingerprint', 'ProviderId')""", db);
        ((long)(await check.ExecuteScalarAsync(Ct))!).Should().Be(0);
        await using var table = new NpgsqlCommand("""SELECT count(*) FROM information_schema.tables WHERE table_name = 'InsurerRules'""", db);
        ((long)(await table.ExecuteScalarAsync(Ct))!).Should().Be(0);
    }

    [Fact]
    public async Task PreSubmissionChecksMigration_RunAgainWithRows_KeepsThem()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        await InsertRuleAsync(s, x, min: 50);
        await InsertFlagAsync(s, x, "min_duration", Fingerprint('a'));
        await using var db = await s.OpenAsync(Ct);

        // Act
        await RunMigrationAsync(db, MigrationFile);

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "InsurerRules" """, Ct)).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(1);
    }

    private sealed record Seeded(Guid Provider, Guid Patient, Guid Insurer, Guid Guide);

    private static string Fingerprint(char c) => new(c, 64);

    private static async Task<Seeded> SeedAsync(RetentionScratch s)
    {
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);
        var (insurer, plan, guide) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await s.ExecuteAsync(
            """
            INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry") VALUES (@i, @p, 'Op ' || @i::text, '123456');
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber","IsPrimary") VALUES (@pl, @p, @pa, @i, '0001', true);
            INSERT INTO "TissGuides" ("Id","NoteId","InsurerId","ProviderId","PatientId","PatientPlanId","ServiceDate","GuideNumber")
            VALUES (@g, @n, @i, @p, @pa, @pl, current_date, '1');
            """, Ct, ("i", insurer), ("p", provider), ("pa", patient), ("pl", plan), ("g", guide), ("n", note));
        return new Seeded(provider, patient, insurer, guide);
    }

    private static Task InsertRuleAsync(
        RetentionScratch s, Seeded x, string code = "50000470", int? min = null, int? month = null, int? year = null, string[]? prefixes = null,
        string? document = null, Guid? provider = null, Guid? insurer = null) =>
        s.ExecuteAsync(
            """
            INSERT INTO "InsurerRules" ("ProviderId","InsurerId","ProcedureCode","MinDurationMinutes","MaxSessionsPerMonth","MaxSessionsPerYear","CidPrefixes","RequiredDocument")
            VALUES (@p, @i, @code, @min, @month, @year, @prefixes, @doc)
            """, Ct, ("p", provider ?? x.Provider), ("i", insurer ?? x.Insurer), ("code", code), ("min", (object?)min ?? DBNull.Value),
            ("month", (object?)month ?? DBNull.Value), ("year", (object?)year ?? DBNull.Value), ("prefixes", (object?)prefixes ?? DBNull.Value),
            ("doc", (object?)document ?? DBNull.Value));

    private static Task InsertFlagAsync(RetentionScratch s, Seeded x, string rule, string fingerprint, Guid? provider = null, Guid? guide = null) =>
        s.ExecuteAsync(
            """INSERT INTO "DenialFlags" ("ProviderId","GuideId","RuleKey","Fingerprint","DismissedAt") VALUES (@p, @g, @r, @f, now())""",
            Ct, ("p", provider ?? x.Provider), ("g", guide ?? x.Guide), ("r", rule), ("f", fingerprint));

    [Fact]
    public async Task Constraints_Rules_RejectBadValuesAndForeignRows()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        var other = await SeedAsync(s);

        // Act
        await InsertRuleAsync(s, x, min: 600, month: 1, year: 1, prefixes: ["F", "F4", "F41"], document: new string('d', 80));
        var duplicate = async () => await InsertRuleAsync(s, x);
        var minZero = async () => await InsertRuleAsync(s, x, "50001221", min: 0);
        var minBig = async () => await InsertRuleAsync(s, x, "50001221", min: 601);
        var monthZero = async () => await InsertRuleAsync(s, x, "50001221", month: 0);
        var yearZero = async () => await InsertRuleAsync(s, x, "50001221", year: 0);
        var prefixLong = async () => await InsertRuleAsync(s, x, "50001221", prefixes: ["F123"]);
        var prefixShape = async () => await InsertRuleAsync(s, x, "50001221", prefixes: ["1A"]);
        var prefixLower = async () => await InsertRuleAsync(s, x, "50001221", prefixes: ["f"]);
        var prefixEmpty = async () => await InsertRuleAsync(s, x, "50001221", prefixes: []);
        var documentEmpty = async () => await InsertRuleAsync(s, x, "50001221", document: "");
        var documentLong = async () => await InsertRuleAsync(s, x, "50001221", document: new string('d', 81));
        var unknownCode = async () => await InsertRuleAsync(s, x, "99999999");
        var foreignInsurer = async () => await InsertRuleAsync(s, x, "50001221", insurer: other.Insurer);
        var foreignProvider = async () => await InsertRuleAsync(s, x, "50001221", provider: other.Provider);

        // Assert
        await duplicate.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_Insurer_Code_key*");
        await minZero.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_MinDuration_ck*");
        await minBig.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_MinDuration_ck*");
        await monthZero.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_MaxMonth_ck*");
        await yearZero.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_MaxYear_ck*");
        await prefixLong.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_CidPrefixes_ck*");
        await prefixShape.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_CidPrefixes_ck*");
        await prefixLower.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_CidPrefixes_ck*");
        await prefixEmpty.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_CidPrefixes_ck*");
        await documentEmpty.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_RequiredDocument_ck*");
        await documentLong.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_RequiredDocument_ck*");
        await unknownCode.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_ProcedureCode_fkey*");
        await foreignInsurer.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerRules_Insurer_fk*");
        await foreignProvider.Should().ThrowAsync<PostgresException>().WithMessage("*_fk*");
        (await s.CountAsync("""SELECT count(*) FROM "InsurerRules" """, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task Constraints_Flags_RejectBadValuesAndForeignGuides_AndGoWithTheirGuide()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        var other = await SeedAsync(s);

        // Act
        await InsertFlagAsync(s, x, "min_duration", Fingerprint('a'));
        await InsertFlagAsync(s, x, "min_duration", Fingerprint('b'));
        await InsertFlagAsync(s, x, "max_month", Fingerprint('a'));
        var duplicate = async () => await InsertFlagAsync(s, x, "min_duration", Fingerprint('a'));
        var unknownRule = async () => await InsertFlagAsync(s, x, "other_rule", Fingerprint('c'));
        var shortFingerprint = async () => await InsertFlagAsync(s, x, "cid_prefix", "abc");
        var upperFingerprint = async () => await InsertFlagAsync(s, x, "cid_prefix", Fingerprint('A'));
        var foreignGuide = async () => await InsertFlagAsync(s, x, "cid_prefix", Fingerprint('c'), guide: other.Guide);
        var foreignProvider = async () => await InsertFlagAsync(s, x, "cid_prefix", Fingerprint('c'), provider: other.Provider);

        // Assert
        await duplicate.Should().ThrowAsync<PostgresException>().WithMessage("*DenialFlags_Guide_Rule_Fingerprint_key*");
        await unknownRule.Should().ThrowAsync<PostgresException>().WithMessage("*DenialFlags_RuleKey_ck*");
        await shortFingerprint.Should().ThrowAsync<PostgresException>().WithMessage("*DenialFlags_Fingerprint_ck*");
        await upperFingerprint.Should().ThrowAsync<PostgresException>().WithMessage("*DenialFlags_Fingerprint_ck*");
        await foreignGuide.Should().ThrowAsync<PostgresException>().WithMessage("*DenialFlags_Guide_fk*");
        await foreignProvider.Should().ThrowAsync<PostgresException>().WithMessage("*DenialFlags_Guide_fk*");
        await s.ExecuteAsync("""INSERT INTO "DenialFlags" ("ProviderId","GuideId","RuleKey","Fingerprint","Message") VALUES (@p, @g, 'cid_required', @f, NULL)""",
            Ct, ("p", x.Provider), ("g", x.Guide), ("f", Fingerprint('d')));
        await s.ExecuteAsync("""DELETE FROM "TissGuides" WHERE "Id" = @g""", Ct, ("g", x.Guide));
        (await s.CountAsync("""SELECT count(*) FROM "DenialFlags" WHERE "ProviderId" = @p""", Ct, ("p", x.Provider))).Should().Be(0);
    }

    [Fact]
    public async Task Cascades_DeletingTheInsurer_TakesItsRules_AndDeletingThePatientTakesTheFlags()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        var spare = Guid.NewGuid();
        await s.ExecuteAsync("""INSERT INTO "Insurers" ("Id","ProviderId","Name") VALUES (@i, @p, 'Sem uso')""", Ct, ("i", spare), ("p", x.Provider));
        await InsertRuleAsync(s, x, insurer: spare);
        await InsertFlagAsync(s, x, "min_duration", Fingerprint('a'));

        // Act
        await s.ExecuteAsync("""DELETE FROM "Insurers" WHERE "Id" = @i""", Ct, ("i", spare));
        await s.ExecuteAsync("""DELETE FROM "TissGuides" WHERE "PatientId" = @pa""", Ct, ("pa", x.Patient));

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "InsurerRules" """, Ct)).Should().Be(0);
        (await s.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Audit_NewActions_AreAccepted()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);

        // Act
        foreach (var action in new[] { "insurer_rules_changed", "guide_warning_dismissed" })
        {
            await s.ExecuteAsync(
                """INSERT INTO "AuditEntries" ("Id","ActorId","Action","FieldChanged","At") VALUES (gen_random_uuid(), gen_random_uuid(), @a, 'x', now())""",
                Ct, ("a", action));
        }

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" IN ('insurer_rules_changed', 'guide_warning_dismissed')""", Ct)).Should().Be(2);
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
