using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-10-19-documents.sql against the previous schema and the bootstrap
// script (design/specs/2026-10-19-psychological-documents-design.md).
[Collection(SharedAppHostCollection.Name)]
public class DocumentsMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-10-19-documents.sql";

    private const string InsertDocumentSql = """
        WITH p AS (INSERT INTO "Providers" ("Email","ExternalSubject","Name")
                   VALUES ('x@test.local', gen_random_uuid(), 'X') RETURNING "Id"),
             pa AS (INSERT INTO "Patients" ("ProviderId","FirstName","LastName")
                    SELECT "Id", 'A', 'B' FROM p RETURNING "Id")
        INSERT INTO "ClinicalDocuments" ("PatientId","ProviderId","Kind","SignedAt","SignedByCrp")
        SELECT pa."Id", (SELECT "Id" FROM p), 'declaracao', now(), NULL FROM pa
        """;

    private const string InsertBadModeSql = """
        INSERT INTO "Providers" ("Email","ExternalSubject","Name","DocumentCheckMode")
        VALUES ('y@test.local', gen_random_uuid(), 'Y', 'strict')
        """;

    private static readonly string[] ExpectedKinds =
        ["declaracao", "atestado", "relatorio", "relatorio_multiprofissional", "laudo", "parecer"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DocumentsMigration_FromPreviousSchema_AndOnTheBootstrapSchema_Agree()
    {
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using (var db = await old.OpenAsync(Ct))
        {
            await RunPreviousMigrationsAsync(db);
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, "2026-10-20-documents-team.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-21-theme-vocabulary.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-23-account-export.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-24-excerpt-refs.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-25-external-documents.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-26-document-facts.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-27-medication-timeline.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-28-retention-panel.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-29-theme-absence.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-30-plan-adherence.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-30-patient-quotes.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-10-31-record-search.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-01-protected-sharing.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-03-integrity-chain.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-04-patient-dossier.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-05-backup-runs.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-09-availability.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-10-appointment-series.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-12-structured-intake.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-15-recording-consent.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-16-transient-audio.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-17-pseudonymization.sql"); // the bootstrap script already includes it
            await RunMigrationAsync(db, "2026-11-19-transcript-source.sql"); // the bootstrap script already includes it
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

        var oldShape = await ShapeAsync(old);
        var freshShape = await ShapeAsync(fresh);
        oldShape.Should().BeEquivalentTo(freshShape);
        freshShape.Should().Contain(["ClinicalDocuments.Fields", "ClinicalDocuments.SignedByCrp", "Providers.PracticeCity", "Providers.DocumentCheckMode"]);
    }

    [Fact]
    public async Task Rulesets_AfterMigrationTwice_HasSixKindsAtVersionCfp0062019()
    {
        await using var old = await ScratchDatabase.CreateAsync(fixture, Ct);
        await using var db = await old.OpenAsync(Ct);
        await RunPreviousMigrationsAsync(db);

        await RunMigrationAsync(db, MigrationFile);
        await RunMigrationAsync(db, MigrationFile);

        await using var select = new NpgsqlCommand("""SELECT "DocumentKind", "Version" FROM "ConformityRulesets" """, db);
        await using var reader = await select.ExecuteReaderAsync(Ct);
        var rows = new List<(string Kind, string Version)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }
        rows.Select(r => r.Kind).Should().BeEquivalentTo(ExpectedKinds);
        rows.Should().OnlyContain(r => r.Version == "cfp-006-2019.1");
    }

    [Fact]
    public async Task SignedWithoutCrp_IsRejected()
    {
        await using var fresh = await ScratchDatabase.CreateAsync(fixture, Ct, "anamnys-db-script.sql");
        await using var db = await fresh.OpenAsync(Ct);
        await RunMigrationAsync(db, MigrationFile);
        await using var command = new NpgsqlCommand(InsertDocumentSql, db);

        var act = () => command.ExecuteNonQueryAsync(Ct);

        (await act.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be("ClinicalDocuments_Signed_ck");
    }

    [Fact]
    public async Task SignedWithoutSnapshot_IsRejected()
    {
        await using var fresh = await ScratchDatabase.CreateAsync(fixture, Ct, "anamnys-db-script.sql");
        await using var db = await fresh.OpenAsync(Ct);
        await RunMigrationAsync(db, MigrationFile);
        await using var command = new NpgsqlCommand(
            InsertDocumentSql.Replace("now(), NULL", "now(), '1/06'"), db);

        var act = () => command.ExecuteNonQueryAsync(Ct);

        (await act.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be("ClinicalDocuments_Signed_ck");
    }

    [Fact]
    public async Task UnknownCheckMode_IsRejected()
    {
        await using var fresh = await ScratchDatabase.CreateAsync(fixture, Ct, "anamnys-db-script.sql");
        await using var db = await fresh.OpenAsync(Ct);
        await RunMigrationAsync(db, MigrationFile);
        await using var command = new NpgsqlCommand(InsertBadModeSql, db);

        var act = () => command.ExecuteNonQueryAsync(Ct);

        (await act.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be("Providers_DocumentCheckMode_ck");
    }

    private static async Task RunPreviousMigrationsAsync(NpgsqlConnection db)
    {
        await RunMigrationAsync(db, "2026-10-03-patient-accounts.sql");
        await RunMigrationAsync(db, "2026-10-04-patient-invitations.sql");
        await RunMigrationAsync(db, "2026-10-07-appointment-notifications.sql");
        await RunMigrationAsync(db, "2026-10-10-live-session.sql");
        await RunMigrationAsync(db, "2026-10-12-note-structuring.sql");
        await RunMigrationAsync(db, "2026-10-13-note-review.sql");
        await RunMigrationAsync(db, "2026-10-17-note-pdf.sql");
        await RunMigrationAsync(db, "2026-10-18-scales.sql");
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
        await using var command = new NpgsqlCommand("""
            SELECT table_name || '.' || column_name
              FROM information_schema.columns
             WHERE table_schema = 'public' AND table_name = ANY (@tables)
            UNION ALL
            SELECT c.conrelid::regclass::text || ':' || c.conname || ' ' || pg_get_constraintdef(c.oid)
              FROM pg_constraint c WHERE c.conrelid::regclass::text = ANY (@quoted)
            UNION ALL
            SELECT tablename || ':' || indexname FROM pg_indexes WHERE schemaname = 'public' AND tablename = ANY (@tables)
            """, db);
        string[] tables = ["ClinicalDocuments", "Providers", "ConformityRulesets", "ConformityChecks"];
        command.Parameters.AddWithValue("tables", tables);
        command.Parameters.AddWithValue("quoted", tables.Select(t => $"\"{t}\"").ToArray());
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var shape = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            shape.Add(reader.GetString(0));
        }
        return shape;
    }
}
