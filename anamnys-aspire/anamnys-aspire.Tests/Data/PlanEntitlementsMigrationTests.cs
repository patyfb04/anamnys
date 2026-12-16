using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-13-plan-entitlements.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-13-plan-entitlements-design.md §3): the three plans and their keys are seeded, PlanFeatures accepts
// only the six keys, and TrialClaims is new (unique council registration, restrict from Providers).
[Collection(SharedAppHostCollection.Name)]
public class PlanEntitlementsMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-13-plan-entitlements.sql";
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
        "2026-12-12-safety-plan.sql",
    ];

    private static readonly string[] Tables = ["Plans", "PlanFeatures", "Subscriptions", "TrialClaims"];

    [Fact]
    public async Task PlanEntitlementsMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().Contain(x => x.StartsWith("PlanFeatures_FeatureKey_ck") && x.Contains("'external_documents'") && x.Contains("'tiss'"));
        freshShape.Should().Contain(x => x.StartsWith("TrialClaims.CouncilNumber text NO"));
        freshShape.Should().Contain(x => x.StartsWith("TrialClaims.ClaimedAt timestamp with time zone NO") && x.Contains("now()"));
        freshShape.Should().Contain(x => x.StartsWith("TrialClaims_ProviderId_fkey") && x.Contains("REFERENCES \"Providers\"") && !x.Contains("CASCADE"));
        freshShape.Should().Contain(x => x.StartsWith("CREATE UNIQUE INDEX \"TrialClaims_Council_key\"")
            && x.Contains("(\"CouncilType\", \"CouncilNumber\", \"CouncilState\")"));
    }

    [Fact]
    public async Task PlanEntitlementsMigration_Seed_HasTheThreePlansAndTheirKeys_AndRunningAgainAddsNothing()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        await using var db = await s.OpenAsync(Ct);

        // Act
        await RunMigrationAsync(db, MigrationFile);
        var rows = await RowsAsync(db);

        // Assert
        rows.Should().BeEquivalentTo(
            "plan essencial Essencial 1 True  ",
            "plan profissional Profissional 1 True  ",
            "plan completo Completo 1 True  ",
            "feature profissional external_documents", "feature profissional scales", "feature profissional longitudinal",
            "feature profissional sharing",
            "feature completo external_documents", "feature completo scales", "feature completo longitudinal", "feature completo sharing",
            "feature completo own_room", "feature completo tiss");
    }

    [Fact]
    public async Task Constraints_RefuseAnUnknownKey_ASecondClaimOfARegistration_AndDeletingAClaimingProvider()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var other = await s.AddProviderAsync(Ct, withCrp: true);
        await ClaimAsync(s, provider);

        // Act
        var unknownKey = () => s.ExecuteAsync(
            """INSERT INTO "PlanFeatures" ("PlanId","FeatureKey") SELECT "Id", 'agenda' FROM "Plans" WHERE "Code" = 'essencial'""", Ct);
        var secondClaim = () => ClaimAsync(s, other);
        var deleteProvider = () => s.ExecuteAsync("""DELETE FROM "Providers" WHERE "Id" = @p""", Ct, ("p", provider));

        // Assert
        (await unknownKey.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        (await secondClaim.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        (await deleteProvider.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.RestrictViolation);
    }

    private static Task ClaimAsync(RetentionScratch s, Guid provider) =>
        s.ExecuteAsync(
            """INSERT INTO "TrialClaims" ("CouncilType","CouncilNumber","CouncilState","ProviderId") VALUES ('CRP', '123456', '06', @p)""",
            Ct, ("p", provider));

    private static async Task<List<string>> RowsAsync(NpgsqlConnection db)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 'plan ' || "Code" || ' ' || "Name" || ' ' || "Version" || ' ' || CASE WHEN "Active" THEN 'True' ELSE 'False' END
                   || ' ' || coalesce("MonthlyPriceId", '') || ' ' || coalesce("AnnualPriceId", '')
              FROM "Plans"
            UNION ALL
            SELECT 'feature ' || p."Code" || ' ' || f."FeatureKey" FROM "PlanFeatures" f JOIN "Plans" p ON p."Id" = f."PlanId"
            """, db);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }
        return rows;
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
        await reader.DisposeAsync();
        shape.AddRange(await RowsAsync(db));
        return shape;
    }
}
