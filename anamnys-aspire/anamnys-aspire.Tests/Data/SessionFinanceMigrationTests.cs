using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-15-session-finance.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-15-session-finance-design.md §1): the old chain and the bootstrap agree, a second run changes nothing, and
// the checks refuse convenio with a payment status and a paid status without its date or method.
[Collection(SharedAppHostCollection.Name)]
public class SessionFinanceMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-15-session-finance.sql";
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
        "2026-12-12-safety-plan.sql", "2026-12-13-plan-entitlements.sql",
    ];

    private static readonly string[] Tables = ["Providers", "Patients", "Appointments", "AppointmentHistory"];

    [Fact]
    public async Task SessionFinanceMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
            await RunMigrationAsync(db, "2026-12-17-session-receipts.sql"); // the bootstrap script already includes it
        }
        await using var fresh = await ScratchDatabase.CreateAsync(fixture, Ct, "anamnys-db-script.sql");
        await using (var db = await fresh.OpenAsync(Ct))
        {
            await RunMigrationAsync(db, MigrationFile);
            await RunMigrationAsync(db, "2026-12-17-session-receipts.sql"); // F-72 re-sets the history action check
        }

        // Act
        var oldShape = await ShapeAsync(old);
        var freshShape = await ShapeAsync(fresh);

        // Assert
        oldShape.Should().BeEquivalentTo(freshShape);
        freshShape.Should().Contain(x => x.StartsWith("Providers.DefaultSessionPriceCents integer YES"));
        freshShape.Should().Contain(x => x.StartsWith("Patients.SessionPriceCents integer YES"));
        freshShape.Should().Contain(x => x.StartsWith("Appointments.BillingType text YES"));
        freshShape.Should().Contain(x => x.StartsWith("Appointments.PaidOn date YES"));
        freshShape.Should().Contain(x => x.StartsWith("Appointments.ChargeNoShow boolean NO") && x.Contains("false"));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory.Detail text YES"));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory_Action_ck") && x.Contains("'price_changed'")
            && x.Contains("'payment_changed'") && x.Contains("'billing_type_changed'") && x.Contains("'status_changed'"));
    }

    [Fact]
    public async Task Checks_RefuseConvenioWithAPaymentStatus_PaidWithoutDateOrMethod_AndUnknownValues()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var appointment = await s.AddAppointmentAsync(provider, patient, new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero), "attended", Ct);

        // Act
        var convenioPaid = () => UpdateAsync(s, appointment, "\"BillingType\" = 'convenio', \"PaymentStatus\" = 'paid', \"PaidOn\" = '2026-12-15', \"PaymentMethod\" = 'pix'");
        var convenioPending = () => UpdateAsync(s, appointment, "\"BillingType\" = 'convenio', \"PaymentStatus\" = 'pending'");
        var paidWithoutDate = () => UpdateAsync(s, appointment, "\"PaymentStatus\" = 'paid', \"PaymentMethod\" = 'pix'");
        var paidWithoutMethod = () => UpdateAsync(s, appointment, "\"PaymentStatus\" = 'paid', \"PaidOn\" = '2026-12-15'");
        var dateWhilePending = () => UpdateAsync(s, appointment, "\"PaymentStatus\" = 'pending', \"PaidOn\" = '2026-12-15', \"PaymentMethod\" = 'pix'");
        var unknownType = () => UpdateAsync(s, appointment, "\"BillingType\" = 'plano'");
        var unknownMethod = () => UpdateAsync(s, appointment, "\"PaymentStatus\" = 'paid', \"PaidOn\" = '2026-12-15', \"PaymentMethod\" = 'boleto'");
        var negativePrice = () => UpdateAsync(s, appointment, "\"PriceCentsSnapshot\" = -1");
        var valid = () => UpdateAsync(s, appointment, "\"BillingType\" = 'particular', \"PaymentStatus\" = 'paid', \"PaidOn\" = '2026-12-15', \"PaymentMethod\" = 'pix'");
        var validConvenio = () => UpdateAsync(s, appointment, "\"BillingType\" = 'convenio', \"PaymentStatus\" = NULL, \"PaidOn\" = NULL, \"PaymentMethod\" = NULL");

        // Assert
        foreach (var refused in new[] { convenioPaid, convenioPending, paidWithoutDate, paidWithoutMethod, dateWhilePending, unknownType, unknownMethod, negativePrice })
        {
            (await refused.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        }
        await valid.Should().NotThrowAsync();
        await validConvenio.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Checks_RefuseNegativePrices_OnProvidersAndPatients_AndTheHistoryTakesTheNewActions()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var appointment = await s.AddAppointmentAsync(provider, patient, new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero), "attended", Ct);

        // Act
        var negativeDefault = () => s.ExecuteAsync("""UPDATE "Providers" SET "DefaultSessionPriceCents" = -1 WHERE "Id" = @p""", Ct, ("p", provider));
        var negativePatient = () => s.ExecuteAsync("""UPDATE "Patients" SET "SessionPriceCents" = -1 WHERE "Id" = @p""", Ct, ("p", patient));
        var unknownAction = () => InsertHistoryAsync(s, provider, patient, appointment, "refunded");
        var rows = async () =>
        {
            foreach (var action in new[] { "price_changed", "payment_changed", "billing_type_changed" })
            {
                await InsertHistoryAsync(s, provider, patient, appointment, action);
            }
        };

        // Assert
        (await negativeDefault.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        (await negativePatient.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        (await unknownAction.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        await rows.Should().NotThrowAsync();
    }

    private static Task UpdateAsync(RetentionScratch s, Guid appointment, string set) =>
        s.ExecuteAsync($"""UPDATE "Appointments" SET {set} WHERE "Id" = @a""", Ct, ("a", appointment));

    private static Task InsertHistoryAsync(RetentionScratch s, Guid provider, Guid patient, Guid appointment, string action) =>
        s.ExecuteAsync(
            """
            INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","AppointmentId","ActorType","Action","FromPriceCents","ToPriceCents","FromPayment","ToPayment","Detail")
            VALUES (@p, @pa, @a, 'provider', @action, 100, 200, 'pending', 'paid', 'pix 2026-12-15')
            """, Ct, ("p", provider), ("pa", patient), ("a", appointment), ("action", action));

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
