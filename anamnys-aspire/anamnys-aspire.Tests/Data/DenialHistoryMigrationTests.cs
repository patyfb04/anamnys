using System.Text.RegularExpressions;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-03-denial-history.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-03-denial-history-design.md §2): DenialReasons holds every row of the official Table 38 (release 202609, exactly as
// extracted in design/tuss/2026-12-03-table38.md), Denials becomes one denied line with provider, amount and appeal, TissGuides gains
// ReturnedAt, the two audit actions are accepted.
[Collection(SharedAppHostCollection.Name)]
public partial class DenialHistoryMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-03-denial-history.sql";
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
    ];

    private static readonly string[] Tables = ["DenialReasons", "Denials", "TissGuides", "AuditEntries"];

    [GeneratedRegex(@"^\| (\d+) \| (.*) \| (\d{4}-\d{2}-\d{2}|—) \| (\d{4}-\d{2}-\d{2}|—) \| (sim|não) \|$")]
    private static partial Regex ReportRow();

    private static List<(string Code, string Description, bool Active)> Table38Rows()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Tuss", "2026-12-03-table38.md");
        return File.ReadAllLines(path).Select(l => ReportRow().Match(l)).Where(m => m.Success)
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value.Replace("\\|", "|"), m.Groups[5].Value == "sim")).ToList();
    }

    [Fact]
    public async Task DenialHistoryMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().Contain(x => x.StartsWith("DenialReasons.Code text NO"));
        freshShape.Should().Contain(x => x.StartsWith("DenialReasons.Active boolean NO"));
        freshShape.Should().Contain(x => x.StartsWith("Denials.ProviderId uuid NO"));
        freshShape.Should().Contain(x => x.StartsWith("Denials.Amount numeric NO"));
        freshShape.Should().Contain(x => x.StartsWith("Denials.AppealStatus text NO") && x.Contains("'none'"));
        freshShape.Should().Contain(x => x.StartsWith("Denials.AppealSentAt date YES"));
        freshShape.Should().Contain(x => x.StartsWith("Denials.RecoveredAmount numeric YES"));
        freshShape.Should().Contain(x => x.StartsWith("Denials.ReasonText text YES"));
        freshShape.Should().Contain(x => x.StartsWith("Denials_Guide_fk") && x.Contains("ON DELETE CASCADE"));
        freshShape.Should().Contain(x => x.StartsWith("Denials_ReasonCode_fkey") && x.Contains("DenialReasons"));
        freshShape.Should().NotContain(x => x.StartsWith("Denials_GuideId_fkey"));
        freshShape.Should().Contain(x => x.StartsWith("TissGuides.ReturnedAt date YES"));
        (await CatalogAsync(old)).Should().Equal(await CatalogAsync(fresh));
    }

    [Fact]
    public async Task DenialReasons_AreEveryRowOfTheOfficialTable38_ExactlyAsExtracted()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var expected = Table38Rows();

        // Act
        var stored = await ReadCatalogAsync(s);

        // Assert
        expected.Should().NotBeEmpty();
        stored.Should().HaveCount(expected.Count);
        stored.Select(r => (r.Code, r.Description, r.Active)).Should().BeEquivalentTo(expected);
        stored.Should().OnlyContain(r => r.CheckedAgainst == "202609");
        stored.Should().Contain(r => r.Code == "1001" && r.Description == "NÚMERO DA CARTEIRA INVÁLIDO");
    }

    [Fact]
    public async Task DenialHistoryMigration_ExistingDenialRows_StopsWithAnErrorAndChangesNothing()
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
            INSERT INTO "Denials" ("GuideId","ReasonCode") VALUES (@g, 'x');
            """, ("p", provider), ("pa", patient), ("n", note), ("pl", plan), ("i", insurer), ("g", guide));

        // Act
        var run = async () => await RunMigrationAsync(db, MigrationFile);

        // Assert
        await run.Should().ThrowAsync<PostgresException>("run").WithMessage("*Denials has rows*");
        await ExecuteAsync(db, "ROLLBACK");
        await using var columns = new NpgsqlCommand(
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'Denials' AND column_name IN ('Amount', 'ProviderId')""", db);
        ((long)(await columns.ExecuteScalarAsync(Ct))!).Should().Be(0);
        await using var table = new NpgsqlCommand("""SELECT count(*) FROM information_schema.tables WHERE table_name = 'DenialReasons'""", db);
        ((long)(await table.ExecuteScalarAsync(Ct))!).Should().Be(0);
    }

    [Fact]
    public async Task DenialHistoryMigration_RunAgainWithRows_KeepsThemAndTheCatalog()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        await InsertDenialAsync(s, x, "1001", 50m);
        await s.ExecuteAsync("""UPDATE "DenialReasons" SET "Active" = false WHERE "Code" = '1002'""", Ct);
        var before = await s.CountAsync("""SELECT count(*) FROM "DenialReasons" """, Ct);
        await using var db = await s.OpenAsync(Ct);

        // Act
        await RunMigrationAsync(db, MigrationFile);

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "Denials" """, Ct)).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "DenialReasons" """, Ct)).Should().Be(before);
        (await s.CountAsync("""SELECT count(*) FROM "DenialReasons" WHERE "Code" = '1002' AND NOT "Active" """, Ct)).Should().Be(1);
    }

    private sealed record Seeded(Guid Provider, Guid Patient, Guid Guide, Guid Note);

    private static async Task<Seeded> SeedAsync(RetentionScratch s, string status = "submitted")
    {
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);
        var (insurer, plan, guide) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await s.ExecuteAsync(
            """
            INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry") VALUES (@i, @p, 'Op ' || @i::text, '123456');
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber","IsPrimary") VALUES (@pl, @p, @pa, @i, '0001', true);
            INSERT INTO "TissGuides" ("Id","NoteId","InsurerId","ProviderId","PatientId","PatientPlanId","ServiceDate","GuideNumber","Status")
            VALUES (@g, @n, @i, @p, @pa, @pl, current_date, '1', @status);
            """, Ct, ("i", insurer), ("p", provider), ("pa", patient), ("pl", plan), ("g", guide), ("n", note), ("status", status));
        return new Seeded(provider, patient, guide, note);
    }

    private static Task InsertDenialAsync(
        RetentionScratch s, Seeded x, string code = "1001", decimal amount = 10m, string? note = null, string appeal = "none", DateOnly? sentAt = null,
        decimal? recovered = null, bool resolved = false, Guid? provider = null, Guid? guide = null) =>
        s.ExecuteAsync(
            """
            INSERT INTO "Denials" ("ProviderId","GuideId","ReasonCode","Amount","Note","AppealStatus","AppealSentAt","RecoveredAmount","ResolvedAt")
            VALUES (@p, @g, @code, @amount, @note, @appeal, @sent, @recovered, CASE WHEN @resolved THEN now() END)
            """, Ct, ("p", provider ?? x.Provider), ("g", guide ?? x.Guide), ("code", code), ("amount", amount), ("note", (object?)note ?? DBNull.Value),
            ("appeal", appeal), ("sent", (object?)sentAt ?? DBNull.Value), ("recovered", (object?)recovered ?? DBNull.Value), ("resolved", resolved));

    [Fact]
    public async Task Constraints_Denials_RejectBadValuesAndForeignRows()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        var other = await SeedAsync(s);
        var day = new DateOnly(2026, 11, 10);

        // Act
        await InsertDenialAsync(s, x, amount: 0.01m, note: new string('n', 200));
        await InsertDenialAsync(s, x, appeal: "sent", sentAt: day);
        await InsertDenialAsync(s, x, amount: 100m, appeal: "recovered", sentAt: day, recovered: 100m, resolved: true);
        await InsertDenialAsync(s, x, appeal: "kept", sentAt: day, resolved: true);
        var zero = async () => await InsertDenialAsync(s, x, amount: 0m);
        var negative = async () => await InsertDenialAsync(s, x, amount: -1m);
        var noteEmpty = async () => await InsertDenialAsync(s, x, note: "");
        var noteLong = async () => await InsertDenialAsync(s, x, note: new string('n', 201));
        var unknownStatus = async () => await InsertDenialAsync(s, x, appeal: "done");
        var noneWithDate = async () => await InsertDenialAsync(s, x, sentAt: day);
        var sentWithoutDate = async () => await InsertDenialAsync(s, x, appeal: "sent");
        var recoveredWithoutAmount = async () => await InsertDenialAsync(s, x, appeal: "recovered", sentAt: day, resolved: true);
        var recoveredAbove = async () => await InsertDenialAsync(s, x, amount: 10m, appeal: "recovered", sentAt: day, recovered: 10.01m, resolved: true);
        var recoveredZero = async () => await InsertDenialAsync(s, x, appeal: "recovered", sentAt: day, recovered: 0m, resolved: true);
        var recoveredUnresolved = async () => await InsertDenialAsync(s, x, appeal: "recovered", sentAt: day, recovered: 5m);
        var sentWithAmount = async () => await InsertDenialAsync(s, x, appeal: "sent", sentAt: day, recovered: 5m);
        var keptWithAmount = async () => await InsertDenialAsync(s, x, appeal: "kept", sentAt: day, recovered: 5m, resolved: true);
        var unknownReason = async () => await InsertDenialAsync(s, x, code: "0000");
        var foreignGuide = async () => await InsertDenialAsync(s, x, guide: other.Guide);
        var foreignProvider = async () => await InsertDenialAsync(s, x, provider: other.Provider);

        // Assert
        await zero.Should().ThrowAsync<PostgresException>("zero").WithMessage("*Denials_Amount_ck*");
        await negative.Should().ThrowAsync<PostgresException>("negative").WithMessage("*Denials_Amount_ck*");
        await noteEmpty.Should().ThrowAsync<PostgresException>("noteEmpty").WithMessage("*Denials_Note_ck*");
        await noteLong.Should().ThrowAsync<PostgresException>("noteLong").WithMessage("*Denials_Note_ck*");
        await unknownStatus.Should().ThrowAsync<PostgresException>("unknownStatus").WithMessage("*Denials_AppealStatus_ck*");
        await noneWithDate.Should().ThrowAsync<PostgresException>("noneWithDate").WithMessage("*Denials_Appeal_ck*");
        await sentWithoutDate.Should().ThrowAsync<PostgresException>("sentWithoutDate").WithMessage("*Denials_Appeal_ck*");
        await recoveredWithoutAmount.Should().ThrowAsync<PostgresException>("recoveredWithoutAmount").WithMessage("*Denials_Appeal_ck*");
        await recoveredAbove.Should().ThrowAsync<PostgresException>("recoveredAbove").WithMessage("*Denials_Appeal_ck*");
        await recoveredZero.Should().ThrowAsync<PostgresException>("recoveredZero").WithMessage("*Denials_Appeal_ck*");
        await recoveredUnresolved.Should().ThrowAsync<PostgresException>("recoveredUnresolved").WithMessage("*Denials_Appeal_ck*");
        await sentWithAmount.Should().ThrowAsync<PostgresException>("sentWithAmount").WithMessage("*Denials_Appeal_ck*");
        await keptWithAmount.Should().ThrowAsync<PostgresException>("keptWithAmount").WithMessage("*Denials_Appeal_ck*");
        await unknownReason.Should().ThrowAsync<PostgresException>("unknownReason").WithMessage("*Denials_ReasonCode_fkey*");
        await foreignGuide.Should().ThrowAsync<PostgresException>("foreignGuide").WithMessage("*Denials_Guide_fk*");
        await foreignProvider.Should().ThrowAsync<PostgresException>("foreignProvider").WithMessage("*Denials_Guide_fk*");
        (await s.CountAsync("""SELECT count(*) FROM "Denials" """, Ct)).Should().Be(4);
    }

    [Fact]
    public async Task Constraints_Guide_ReturnedAtOnlyWithAPaidOrDeniedStatus_AndDenialsGoWithTheirGuide()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedAsync(s);
        await InsertDenialAsync(s, x);

        // Act
        var submittedWithReturn = async () => await s.ExecuteAsync(
            """UPDATE "TissGuides" SET "ReturnedAt" = current_date WHERE "Id" = @g""", Ct, ("g", x.Guide));
        await submittedWithReturn.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Returned_ck*");
        await s.ExecuteAsync("""UPDATE "TissGuides" SET "Status" = 'denied', "ReturnedAt" = current_date WHERE "Id" = @g""", Ct, ("g", x.Guide));
        var backWithReturn = async () => await s.ExecuteAsync("""UPDATE "TissGuides" SET "Status" = 'submitted' WHERE "Id" = @g""", Ct, ("g", x.Guide));

        // Assert
        await backWithReturn.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Returned_ck*");
        await s.ExecuteAsync("""DELETE FROM "TissGuides" WHERE "Id" = @g""", Ct, ("g", x.Guide));
        (await s.CountAsync("""SELECT count(*) FROM "Denials" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Audit_NewActions_AreAccepted()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);

        // Act
        foreach (var action in new[] { "guide_return_registered", "denial_appeal_changed" })
        {
            await s.ExecuteAsync(
                """INSERT INTO "AuditEntries" ("Id","ActorId","Action","FieldChanged","At") VALUES (gen_random_uuid(), gen_random_uuid(), @a, 'x', now())""",
                Ct, ("a", action));
        }

        // Assert
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" IN ('guide_return_registered', 'denial_appeal_changed')""", Ct)).Should().Be(2);
    }

    private static async Task<List<(string Code, string Description, string CheckedAgainst, bool Active)>> ReadCatalogAsync(RetentionScratch s)
    {
        await using var db = await s.OpenAsync(Ct);
        return await ReadCatalogAsync(db);
    }

    private static async Task<List<(string Code, string Description, string CheckedAgainst, bool Active)>> ReadCatalogAsync(NpgsqlConnection db)
    {
        await using var command = new NpgsqlCommand("""SELECT "Code", "Description", "CheckedAgainst", "Active" FROM "DenialReasons" ORDER BY "Code" """, db);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(string, string, string, bool)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
        }
        return rows;
    }

    private static async Task<List<string>> CatalogAsync(ScratchDatabase scratch)
    {
        await using var db = await scratch.OpenAsync(Ct);
        return (await ReadCatalogAsync(db)).Select(r => $"{r.Code}|{r.Description}|{r.CheckedAgainst}|{r.Active}").ToList();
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
