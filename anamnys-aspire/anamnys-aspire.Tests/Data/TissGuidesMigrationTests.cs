using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-11-28-tiss-guides.sql against the previous schema and the bootstrap script. Section 1: the
// provider's professional council (design/specs/2026-11-28-tiss-guides-design.md §2 "Providers — council").
[Collection(SharedAppHostCollection.Name)]
public class TissGuidesMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-11-28-tiss-guides.sql";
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
    ];

    private static readonly string[] Tables =
        ["Providers", "Insurers", "TussProcedures", "InsurerPrices", "PatientPlans", "TissBatches", "TissGuides", "AuditEntries"];

    [Fact]
    public async Task TissGuidesMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().Contain("Providers.CouncilType text YES ");
        freshShape.Should().Contain("Providers.CouncilNumber text YES ");
        freshShape.Should().Contain("Providers.CouncilState text YES ");
        freshShape.Should().Contain("Providers.CboCode text YES ");
        freshShape.Should().NotContain(s => s.StartsWith("Providers.CrpNumber") || s.StartsWith("Providers.CrpRegion"));
        freshShape.Should().NotContain(s => s.StartsWith("Providers_Crp_ck"));
        freshShape.Should().Contain(s => s.StartsWith("Providers_Council_ck") && s.Contains("CouncilType") && s.Contains("CouncilNumber")
            && s.Contains("CouncilState"));
        freshShape.Should().Contain(s => s.StartsWith("Providers_CouncilType_ck") && s.Contains("'CRP'::text") && s.Contains("'CREFITO'::text"));
        freshShape.Should().Contain(s => s.StartsWith("Providers_CboCode_ck") && s.Contains("CboCode"));
    }

    [Fact]
    public async Task TissGuidesMigration_ExistingProviders_BackfillsCrpAndCbo_AndASecondRunKeepsAClearedCbo()
    {
        // Arrange: providers as they are before the migration.
        var withCrp = Guid.NewGuid();
        var withoutCrp = Guid.NewGuid();
        var physio = Guid.NewGuid();
        var other = Guid.NewGuid();
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using var db = await old.OpenAsync(Ct);
        foreach (var file in PreviousMigrations)
        {
            await RunMigrationAsync(db, file);
        }
        await ExecuteAsync(db,
            """
            INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name","CrpNumber","CrpRegion","Specialty") VALUES
              (@a, @a::text || '@test.local', gen_random_uuid(), 'Dra. Ana', '12345', '06', 'MentalHealth'),
              (@b, @b::text || '@test.local', gen_random_uuid(), 'Dr. Bruno', NULL, NULL, 'MentalHealth'),
              (@c, @c::text || '@test.local', gen_random_uuid(), 'Dra. Carla', '54321', '03', 'PhysicalTherapy'),
              (@d, @d::text || '@test.local', gen_random_uuid(), 'Dr. Davi', NULL, NULL, 'Other')
            """, ("a", withCrp), ("b", withoutCrp), ("c", physio), ("d", other));

        // Act
        await RunMigrationAsync(db, MigrationFile);
        var afterFirst = await CouncilOfAsync(db);
        await ExecuteAsync(db, """UPDATE "Providers" SET "CboCode" = NULL WHERE "Id" = @a""", ("a", withCrp));
        await RunMigrationAsync(db, MigrationFile);
        var afterSecond = await CouncilOfAsync(db);

        // Assert: CRP where a number existed (the old data is CRP whatever the specialty); NULL stays NULL.
        afterFirst[withCrp].Should().Be(("CRP", "12345", "06", "251510"));
        afterFirst[withoutCrp].Should().Be(((string?)null, (string?)null, (string?)null, "251510"));
        afterFirst[physio].Should().Be(("CRP", "54321", "03", "223605"));
        afterFirst[other].Should().Be(((string?)null, (string?)null, (string?)null, (string?)null));
        afterSecond[withCrp].Should().Be(("CRP", "12345", "06", (string?)null));
        afterSecond[physio].Should().Be(afterFirst[physio]);
    }

    [Fact]
    public async Task Constraints_RejectPartialCouncilsUnknownTypesAndMalformedCbo_AcceptCrefito()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        Task Insert(string? type, string? number, string? state, string? cbo) => s.ExecuteAsync(
            """
            INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name","CouncilType","CouncilNumber","CouncilState","CboCode")
            VALUES (gen_random_uuid(), gen_random_uuid()::text || '@test.local', gen_random_uuid(), 'Dra. Teste', @t, @n, @s, @cbo)
            """, Ct, ("t", (object?)type ?? DBNull.Value), ("n", (object?)number ?? DBNull.Value), ("s", (object?)state ?? DBNull.Value),
            ("cbo", (object?)cbo ?? DBNull.Value));

        // Act
        await Insert("CREFITO", "123456-F", "3", "223605");
        await Insert("CRP", "12345", "06", "251510");
        await Insert(null, null, null, null);
        var noType = async () => await Insert(null, "12345", "06", null);
        var noNumber = async () => await Insert("CRP", null, "06", null);
        var noState = async () => await Insert("CREFITO", "12345", null, null);
        var unknownType = async () => await Insert("CRM", "12345", "SP", null);
        var shortCbo = async () => await Insert(null, null, null, "25151");
        var letterCbo = async () => await Insert(null, null, null, "2515-1");

        // Assert
        await noType.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_Council_ck*");
        await noNumber.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_Council_ck*");
        await noState.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_Council_ck*");
        await unknownType.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_CouncilType_ck*");
        await shortCbo.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_CboCode_ck*");
        await letterCbo.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_CboCode_ck*");
        (await s.CountAsync("""SELECT count(*) FROM "Providers" WHERE "CouncilType" = 'CREFITO' AND "CboCode" = '223605'""", Ct)).Should().Be(1);
    }

    [Fact]
    public async Task BillingSchema_NewTablesColumnsAndAuditActions_ExistAfterTheMigration()
    {
        // Arrange
        await using var s = await ScratchDatabase.CreateAsync(fixture, Ct, "anamnys-db-script.sql");
        await using var db = await s.OpenAsync(Ct);

        // Act
        var shape = await ShapeAsync(s);

        // Assert
        shape.Should().Contain("TussProcedures.Code text NO ");
        shape.Should().Contain(x => x.StartsWith("InsurerPrices.UnitValue numeric NO"));
        shape.Should().Contain(x => x.StartsWith("PatientPlans.IsPrimary boolean NO"));
        shape.Should().Contain(x => x.StartsWith("TissBatches.FilesRemovedAt timestamp with time zone YES"));
        shape.Should().Contain(x => x.StartsWith("Insurers.ProviderCode text YES"));
        shape.Should().Contain(x => x.StartsWith("Insurers.ArchivedAt timestamp with time zone YES"));
        shape.Should().Contain(x => x.StartsWith("TissGuides.Quantity integer NO 1"));
        shape.Should().Contain(x => x.StartsWith("TissGuides.UnitValue numeric YES"));
        shape.Should().Contain(x => x.StartsWith("TissGuides.CardNumber text YES"));
        shape.Should().Contain(x => x.StartsWith("TissGuides.AuthorizationDate date YES"));
        shape.Should().Contain(x => x.StartsWith("Providers.CouncilUf text YES"));
        shape.Should().Contain(x => x.StartsWith("TissGuides_Batch_fk") && x.Contains("ON DELETE SET NULL"));
        foreach (var action in new[] { "insurer_changed", "patient_plan_changed", "tiss_guide_changed", "tiss_batch_generated", "tiss_batch_downloaded", "tiss_batch_sent" })
        {
            await ExecuteAsync(db,
                """INSERT INTO "AuditEntries" ("Id","ActorId","Action","FieldChanged","At") VALUES (gen_random_uuid(), gen_random_uuid(), @a, 'x', now())""",
                ("a", action));
        }
    }

    [Fact]
    public async Task TissGuidesMigration_ExistingGuideRows_StopsWithAnErrorAndChangesNothing()
    {
        // Arrange
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using var db = await old.OpenAsync(Ct);
        foreach (var file in PreviousMigrations)
        {
            await RunMigrationAsync(db, file);
        }
        var provider = Guid.NewGuid();
        var patient = Guid.NewGuid();
        var note = Guid.NewGuid();
        var insurer = Guid.NewGuid();
        await ExecuteAsync(db,
            """
            INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Ana');
            INSERT INTO "Patients" ("Id","ProviderId","FirstName","LastName") VALUES (@pa, @p, 'Ana', 'Silva');
            INSERT INTO "Notes" ("Id","ProviderId","PatientId","Status","InputMode","Format") VALUES (@n, @p, @pa, 'ReadyForReview', 'Text', 'PtFunctional');
            INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry") VALUES (@i, @p, 'Operadora', '123456');
            INSERT INTO "TissGuides" ("NoteId","InsurerId") VALUES (@n, @i);
            """, ("p", provider), ("pa", patient), ("n", note), ("i", insurer));

        // Act
        var run = async () => await RunMigrationAsync(db, MigrationFile);

        // Assert
        await run.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides has rows*");
        await ExecuteAsync(db, "ROLLBACK");
        await using var check = new NpgsqlCommand(
            """SELECT count(*) FROM information_schema.columns WHERE table_name = 'TissBatches' OR (table_name = 'Providers' AND column_name = 'CouncilType')""", db);
        ((long)(await check.ExecuteScalarAsync(Ct))!).Should().Be(0);
    }

    [Fact]
    public async Task TissGuidesMigration_ExistingInsurers_KeepTheirRows_AndACatalogEditSurvivesARerun()
    {
        // Arrange
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using var db = await old.OpenAsync(Ct);
        foreach (var file in PreviousMigrations)
        {
            await RunMigrationAsync(db, file);
        }
        var provider = Guid.NewGuid();
        await ExecuteAsync(db,
            """
            INSERT INTO "Providers" ("Id","Email","ExternalSubject","Name") VALUES (@p, @p::text || '@test.local', gen_random_uuid(), 'Dra. Ana');
            INSERT INTO "Insurers" ("Id","ProviderId","Name") VALUES (gen_random_uuid(), @p, 'Operadora');
            """, ("p", provider));

        // Act
        await RunMigrationAsync(db, MigrationFile);
        await ExecuteAsync(db, """UPDATE "TussProcedures" SET "Active" = false WHERE "Code" = '50000470'""");
        await RunMigrationAsync(db, MigrationFile);

        // Assert
        await using var insurers = new NpgsqlCommand("""SELECT count(*) FROM "Insurers" WHERE "ProviderCode" IS NULL AND "ArchivedAt" IS NULL""", db);
        ((long)(await insurers.ExecuteScalarAsync(Ct))!).Should().Be(1);
        await using var inactive = new NpgsqlCommand("""SELECT count(*) FROM "TussProcedures" WHERE "Active" = false""", db);
        ((long)(await inactive.ExecuteScalarAsync(Ct))!).Should().Be(1);
    }

    [Fact]
    public async Task TussProcedures_Seed_EqualsTheConfirmedListOfTheD04Report()
    {
        // Arrange
        var report = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Tuss", "2026-11-28-tuss-check.md"), Ct);
        var block = report[report.IndexOf("Lista confirmada para semear", StringComparison.Ordinal)..];
        var expected = System.Text.RegularExpressions.Regex
            .Matches(block, @"\('(\d{8})', '((?:[^']|'')*)', '(\w+)', '(\d+)', NULL, '(\d+)', true\)")
            .Select(m => $"{m.Groups[1].Value}|{m.Groups[2].Value.Replace("''", "'")}|{m.Groups[3].Value}|{m.Groups[4].Value}|{m.Groups[5].Value}")
            .ToList();
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var actual = await db.Database.SqlQuery<string>($"""
            SELECT "Code" || '|' || "Description" || '|' || "Profession" || '|' || "TussTable" || '|' || "CheckedAgainst" AS "Value"
              FROM "TussProcedures" WHERE "MinDurationMinutes" IS NULL AND "Active"
            """).ToListAsync(Ct);

        // Assert
        expected.Should().HaveCount(32);
        actual.Should().BeEquivalentTo(expected);
        (await s.CountAsync("""SELECT count(*) FROM "TussProcedures" """, Ct)).Should().Be(32);
    }

    private sealed record Seeded(Guid Provider, Guid Patient, Guid Note, Guid Insurer, Guid Plan);

    private static async Task<Seeded> SeedBillingAsync(RetentionScratch s)
    {
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);
        var insurer = Guid.NewGuid();
        var plan = Guid.NewGuid();
        await s.ExecuteAsync(
            """
            INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry") VALUES (@i, @p, 'Op ' || @i::text, '123456');
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber","IsPrimary") VALUES (@pl, @p, @pa, @i, '0001', true);
            """, Ct, ("i", insurer), ("p", provider), ("pa", patient), ("pl", plan));
        return new Seeded(provider, patient, note, insurer, plan);
    }

    private static Task InsertGuideAsync(RetentionScratch s, Seeded x, Guid? note = null, string? number = null, string status = "draft",
        string? cid = null, decimal? value = null, Guid? patient = null, Guid? plan = null, Guid? insurer = null, string? auth = null) =>
        s.ExecuteAsync(
            """
            INSERT INTO "TissGuides" ("NoteId","InsurerId","ProviderId","PatientId","PatientPlanId","ServiceDate","GuideNumber","Status","Cid10","UnitValue","AuthorizationNumber")
            VALUES (@n, @i, @p, @pa, @pl, current_date, @num, @st, @cid, @v, @auth)
            """, Ct, ("n", note ?? x.Note), ("i", insurer ?? x.Insurer), ("p", x.Provider), ("pa", patient ?? x.Patient), ("pl", plan ?? x.Plan),
            ("num", (object?)number ?? DBNull.Value), ("st", status), ("cid", (object?)cid ?? DBNull.Value), ("v", (object?)value ?? DBNull.Value),
            ("auth", (object?)auth ?? DBNull.Value));

    [Fact]
    public async Task Constraints_InsurersPricesPlans_RejectBadValues()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedBillingAsync(s);
        var other = await SeedBillingAsync(s);
        Task Insurer(string? ans) => s.ExecuteAsync("""INSERT INTO "Insurers" ("ProviderId","Name","AnsRegistry") VALUES (@p, gen_random_uuid()::text, @a)""", Ct,
            ("p", x.Provider), ("a", (object?)ans ?? DBNull.Value));
        Task Price(decimal v, string from = "2026-01-01", string code = "50000470") => s.ExecuteAsync(
            """INSERT INTO "InsurerPrices" ("ProviderId","InsurerId","ProcedureCode","UnitValue","ValidFrom") VALUES (@p, @i, @c, @v, @f::date)""", Ct,
            ("p", x.Provider), ("i", x.Insurer), ("c", code), ("v", v), ("f", from));
        Task Plan(string card, bool primary, Guid? insurer = null, Guid? patient = null) => s.ExecuteAsync(
            """INSERT INTO "PatientPlans" ("ProviderId","PatientId","InsurerId","CardNumber","IsPrimary") VALUES (@p, @pa, @i, @c, @pr)""", Ct,
            ("p", x.Provider), ("pa", patient ?? x.Patient), ("i", insurer ?? x.Insurer), ("c", card), ("pr", primary));

        // Act
        await Insurer("654321");
        await Insurer(null);
        await Price(10.5m);
        await Plan(new string('1', 20), false);
        var shortAns = async () => await Insurer("12345");
        var letterAns = async () => await Insurer("12345A");
        var zero = async () => await Price(0m, "2026-02-01");
        var dupPrice = async () => await Price(11m);
        var unknownCode = async () => await Price(5m, "2026-03-01", "99999999");
        var longCard = async () => await Plan(new string('1', 21), false);
        var emptyCard = async () => await Plan("", false);
        var secondPrimary = async () => await Plan("2", true);
        var otherProvidersInsurer = async () => await Plan("3", false, insurer: other.Insurer);
        var otherProvidersPatient = async () => await Plan("3", false, patient: other.Patient);

        // Assert
        await shortAns.Should().ThrowAsync<PostgresException>().WithMessage("*Insurers_AnsRegistry_ck*");
        await letterAns.Should().ThrowAsync<PostgresException>().WithMessage("*Insurers_AnsRegistry_ck*");
        await zero.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerPrices_UnitValue_ck*");
        await dupPrice.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerPrices_Insurer_Code_From_key*");
        await unknownCode.Should().ThrowAsync<PostgresException>().WithMessage("*InsurerPrices_ProcedureCode_fkey*");
        await longCard.Should().ThrowAsync<PostgresException>().WithMessage("*PatientPlans_CardNumber_ck*");
        await emptyCard.Should().ThrowAsync<PostgresException>().WithMessage("*PatientPlans_CardNumber_ck*");
        await secondPrimary.Should().ThrowAsync<PostgresException>().WithMessage("*PatientPlans_PatientId_primary_key*");
        await otherProvidersInsurer.Should().ThrowAsync<PostgresException>().WithMessage("*PatientPlans_Insurer_fk*");
        await otherProvidersPatient.Should().ThrowAsync<PostgresException>().WithMessage("*PatientPlans_Patient_fk*");
    }

    [Fact]
    public async Task Constraints_Guides_RejectBadValuesAndForeignProviderRows()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedBillingAsync(s);
        var other = await SeedBillingAsync(s);
        var note2 = await s.AddNoteAsync(x.Provider, x.Patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);
        var note3 = await s.AddNoteAsync(x.Provider, x.Patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);

        // Act
        await InsertGuideAsync(s, x, number: "1", cid: "F32.1", value: 120.5m, auth: new string('9', 20));
        await InsertGuideAsync(s, x, note: note2, cid: "F41");
        var otherNote = await s.AddNoteAsync(other.Provider, other.Patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);
        await InsertGuideAsync(s, other, note: otherNote, number: "1");
        var sameNote = async () => await InsertGuideAsync(s, x, number: "2");
        var sameNumber = async () => await InsertGuideAsync(s, x, note: note3, number: "1");
        var badStatus = async () => await InsertGuideAsync(s, x, note: note3, number: "3", status: "cancelled");
        var badCid = async () => await InsertGuideAsync(s, x, note: note3, number: "3", cid: "f32");
        var badCid2 = async () => await InsertGuideAsync(s, x, note: note3, number: "3", cid: "F32.123");
        var zeroValue = async () => await InsertGuideAsync(s, x, note: note3, number: "3", value: 0m);
        var longAuth = async () => await InsertGuideAsync(s, x, note: note3, number: "3", auth: new string('9', 21));
        var foreignPlan = async () => await InsertGuideAsync(s, x, note: note3, number: "3", plan: other.Plan);
        var foreignInsurer = async () => await InsertGuideAsync(s, x, note: note3, number: "3", insurer: other.Insurer);
        var foreignPatient = async () => await InsertGuideAsync(s, x, note: note3, number: "3", patient: other.Patient);
        var foreignNote = async () => await InsertGuideAsync(s, x, note: other.Note, number: "3");
        var planDelete = async () => await s.ExecuteAsync("""DELETE FROM "PatientPlans" WHERE "Id" = @p""", Ct, ("p", x.Plan));

        // Assert
        await sameNote.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_NoteId_key*");
        await sameNumber.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Provider_GuideNumber_key*");
        await badStatus.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Status_ck*");
        await badCid.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Cid10_ck*");
        await badCid2.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Cid10_ck*");
        await zeroValue.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_UnitValue_ck*");
        await longAuth.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_AuthorizationNumber_ck*");
        await foreignPlan.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_PatientPlan_fk*");
        await foreignInsurer.Should().ThrowAsync<PostgresException>("foreignInsurer").WithMessage("*TissGuides_Insurer_fk*");
        await foreignPatient.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Patient_fk*");
        await foreignNote.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_Note_fk*");
        await planDelete.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_PatientPlan_fk*");
    }

    [Fact]
    public async Task FixRound1Columns_AuthorizationDateAndCouncilUf_AreNullableAndCouncilUfAcceptsOnlyStates()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedBillingAsync(s);
        await InsertGuideAsync(s, x, number: "1");
        Task SetUf(object uf) => s.ExecuteAsync("""UPDATE "Providers" SET "CouncilUf" = @u WHERE "Id" = @p""", Ct, ("u", uf), ("p", x.Provider));

        // Act
        await s.ExecuteAsync("""UPDATE "TissGuides" SET "AuthorizationDate" = '2026-11-01' WHERE "NoteId" = @n""", Ct, ("n", x.Note));
        await SetUf("SP");
        await SetUf("DF");
        await SetUf(DBNull.Value);
        var region = async () => await SetUf("06");
        var lower = async () => await SetUf("sp");
        var unknown = async () => await SetUf("XX");

        // Assert
        await region.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_CouncilUf_ck*");
        await lower.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_CouncilUf_ck*");
        await unknown.Should().ThrowAsync<PostgresException>().WithMessage("*Providers_CouncilUf_ck*");
        (await s.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "AuthorizationDate" = '2026-11-01'""", Ct)).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "Providers" WHERE "CouncilUf" IS NOT NULL""", Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Constraints_GuideCardNumber_IsANullableSnapshotOfAtMost20()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedBillingAsync(s);
        await InsertGuideAsync(s, x, number: "1");
        const string Update = """UPDATE "TissGuides" SET "CardNumber" = @c WHERE "NoteId" = @n""";

        // Act
        await s.ExecuteAsync(Update, Ct, ("c", new string('1', 20)), ("n", x.Note));
        var tooLong = async () => await s.ExecuteAsync(Update, Ct, ("c", new string('1', 21)), ("n", x.Note));
        var empty = async () => await s.ExecuteAsync(Update, Ct, ("c", ""), ("n", x.Note));
        await s.ExecuteAsync(Update, Ct, ("c", DBNull.Value), ("n", x.Note));

        // Assert
        await tooLong.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_CardNumber_ck*");
        await empty.Should().ThrowAsync<PostgresException>().WithMessage("*TissGuides_CardNumber_ck*");
        (await s.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "CardNumber" IS NULL""", Ct)).Should().Be(1);
    }

    [Fact]
    public async Task Constraints_Batches_ChecksAndDeletingABatchFreesItsGuides()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedBillingAsync(s);
        var other = await SeedBillingAsync(s);
        await InsertGuideAsync(s, x, number: "1");
        Task Batch(Guid id, Guid insurer, int number, string from = "2026-01-01", string to = "2026-01-31", string? xml = "k/x.xml", string? pdf = "k/p.zip", bool removed = false) =>
            s.ExecuteAsync(
                """
                INSERT INTO "TissBatches" ("Id","ProviderId","InsurerId","BatchNumber","PeriodFrom","PeriodTo","TissVersion","XmlObjectKey","PdfObjectKey","Hash","FilesRemovedAt")
                VALUES (@id, @p, @i, @n, @f::date, @t::date, '4.03.00', @x, @pd, 'abc', CASE WHEN @r THEN now() END)
                """, Ct, ("id", id), ("p", x.Provider), ("i", insurer), ("n", number), ("f", from), ("t", to),
                ("x", (object?)xml ?? DBNull.Value), ("pd", (object?)pdf ?? DBNull.Value), ("r", removed));
        var batch = Guid.NewGuid();

        // Act
        await Batch(batch, x.Insurer, 1);
        await Batch(Guid.NewGuid(), x.Insurer, 2, xml: null, pdf: null, removed: true);
        var dupNumber = async () => await Batch(Guid.NewGuid(), x.Insurer, 1);
        var badPeriod = async () => await Batch(Guid.NewGuid(), x.Insurer, 3, from: "2026-02-01", to: "2026-01-01");
        var noFiles = async () => await Batch(Guid.NewGuid(), x.Insurer, 4, xml: null, pdf: null);
        var foreignInsurer = async () => await Batch(Guid.NewGuid(), other.Insurer, 5);
        var unknownBatchOnGuide = async () => await s.ExecuteAsync(
            """UPDATE "TissGuides" SET "BatchId" = @b WHERE "ProviderId" = @p""", Ct, ("b", Guid.NewGuid()), ("p", x.Provider));

        // Assert (the guide is put in the batch and the batch deleted only after the rejections above were checked)
        await dupNumber.Should().ThrowAsync<PostgresException>("dupNumber").WithMessage("*TissBatches_Provider_Number_key*");
        await badPeriod.Should().ThrowAsync<PostgresException>("badPeriod").WithMessage("*TissBatches_Period_ck*");
        await noFiles.Should().ThrowAsync<PostgresException>("noFiles").WithMessage("*TissBatches_Files_ck*");
        await foreignInsurer.Should().ThrowAsync<PostgresException>("foreignInsurer").WithMessage("*TissBatches_Insurer_fk*");
        await unknownBatchOnGuide.Should().ThrowAsync<PostgresException>("unknownBatchOnGuide").WithMessage("*TissGuides_Batch_fk*");
        await s.ExecuteAsync("""UPDATE "TissGuides" SET "BatchId" = @b WHERE "ProviderId" = @p""", Ct, ("b", batch), ("p", x.Provider));
        await s.ExecuteAsync("""DELETE FROM "TissBatches" WHERE "Id" = @b""", Ct, ("b", batch));
        (await s.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "ProviderId" = @p AND "BatchId" IS NULL""", Ct, ("p", x.Provider))).Should().Be(1);
    }

    [Fact]
    public async Task Triggers_DiscardedPatient_TakesNoNewPlansOrGuides()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var x = await SeedBillingAsync(s);
        var note2 = await s.AddNoteAsync(x.Provider, x.Patient, DateTimeOffset.UtcNow, Ct, DateTimeOffset.UtcNow);
        await s.MarkDiscardedAsync(x.Patient, DateTimeOffset.UtcNow, Ct);

        // Act
        var plan = async () => await s.ExecuteAsync(
            """INSERT INTO "PatientPlans" ("ProviderId","PatientId","InsurerId","CardNumber") VALUES (@p, @pa, @i, '1')""", Ct,
            ("p", x.Provider), ("pa", x.Patient), ("i", x.Insurer));
        var guide = async () => await InsertGuideAsync(s, x, note: note2);

        // Assert
        await plan.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "ANDIS");
        await guide.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "ANDIS");
    }

    private static async Task<Dictionary<Guid, (string?, string?, string?, string?)>> CouncilOfAsync(NpgsqlConnection db)
    {
        await using var command = new NpgsqlCommand("""SELECT "Id","CouncilType","CouncilNumber","CouncilState","CboCode" FROM "Providers" """, db);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new Dictionary<Guid, (string?, string?, string?, string?)>();
        string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        while (await reader.ReadAsync(Ct))
        {
            rows[reader.GetGuid(0)] = (Text(1), Text(2), Text(3), Text(4));
        }
        return rows;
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
