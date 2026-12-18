using Anamnys.Tests.Retention;
using FluentAssertions;
using Npgsql;

namespace Anamnys.Tests.Data;

// design/migrations/2026-12-17-session-receipts.sql against the previous schema and the bootstrap script
// (design/specs/2026-12-17-session-receipts-design.md §1): the old chain and the bootstrap agree, a second run changes nothing, and
// the checks refuse a formatted CPF, half a payer and a receipt date on a session that is not a paid particular one.
[Collection(SharedAppHostCollection.Name)]
public class SessionReceiptsMigrationTests(SharedAppHostFixture fixture)
{
    private const string MigrationFile = "2026-12-17-session-receipts.sql";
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
        "2026-12-12-safety-plan.sql", "2026-12-13-plan-entitlements.sql", "2026-12-15-session-finance.sql",
    ];

    private static readonly string[] Tables = ["Patients", "Appointments", "AppointmentHistory"];

    [Fact]
    public async Task SessionReceiptsMigration_FromPreviousSchema_RunTwice_AgreesWithTheBootstrapSchema()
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
        freshShape.Should().Contain(x => x.StartsWith("Patients.Cpf text YES"));
        freshShape.Should().Contain(x => x.StartsWith("Patients.PayerName text YES"));
        freshShape.Should().Contain(x => x.StartsWith("Patients.PayerCpf text YES"));
        freshShape.Should().Contain(x => x.StartsWith("Appointments.ReceiptIssuedOn date YES"));
        freshShape.Should().Contain(x => x.StartsWith("AppointmentHistory_Action_ck") && x.Contains("'receipt_issued'")
            && x.Contains("'receipt_cleared'") && x.Contains("'comprovante_emailed'") && x.Contains("'payment_changed'"));
    }

    [Fact]
    public async Task Checks_RefuseABadCpf_HalfAPayer_AndAReceiptOnASessionThatIsNotPaidParticular()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var appointment = await s.AddAppointmentAsync(provider, patient, new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero), "attended", Ct);

        // Act
        var formattedCpf = () => PatientAsync(s, patient, "\"Cpf\" = '529.982.247-25'");
        var shortCpf = () => PatientAsync(s, patient, "\"Cpf\" = '5299822472'");
        var badPayerCpf = () => PatientAsync(s, patient, "\"PayerName\" = 'Maria', \"PayerCpf\" = 'abc'");
        var nameOnly = () => PatientAsync(s, patient, "\"PayerName\" = 'Maria', \"PayerCpf\" = NULL");
        var cpfOnly = () => PatientAsync(s, patient, "\"PayerName\" = NULL, \"PayerCpf\" = '11144477735'");
        var longName = () => PatientAsync(s, patient, $"\"PayerName\" = '{new string('a', 201)}', \"PayerCpf\" = '11144477735'");
        var validPatient = () => PatientAsync(s, patient, "\"Cpf\" = '52998224725', \"PayerName\" = 'Maria', \"PayerCpf\" = '11144477735'");
        var receiptWhilePending = () => AppointmentAsync(s, appointment, "\"BillingType\" = 'particular', \"PaymentStatus\" = 'pending', \"ReceiptIssuedOn\" = '2026-12-15'");
        var receiptOnConvenio = () => AppointmentAsync(s, appointment, "\"BillingType\" = 'convenio', \"PaymentStatus\" = NULL, \"ReceiptIssuedOn\" = '2026-12-15'");
        var receiptWithoutFinance = () => AppointmentAsync(s, appointment, "\"BillingType\" = NULL, \"PaymentStatus\" = NULL, \"ReceiptIssuedOn\" = '2026-12-15'");
        var validReceipt = () => AppointmentAsync(s, appointment,
            "\"BillingType\" = 'particular', \"PaymentStatus\" = 'paid', \"PaidOn\" = '2026-12-14', \"PaymentMethod\" = 'pix', \"ReceiptIssuedOn\" = '2026-12-15'");
        var leavingPaidWithTheReceipt = () => AppointmentAsync(s, appointment, "\"PaymentStatus\" = 'pending', \"PaidOn\" = NULL, \"PaymentMethod\" = NULL");
        var leavingPaid = () => AppointmentAsync(s, appointment, "\"PaymentStatus\" = 'pending', \"PaidOn\" = NULL, \"PaymentMethod\" = NULL, \"ReceiptIssuedOn\" = NULL");

        // Assert
        foreach (var refused in new[] { formattedCpf, shortCpf, badPayerCpf, nameOnly, cpfOnly, longName })
        {
            (await refused.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        }
        await validPatient.Should().NotThrowAsync();
        await validReceipt.Should().NotThrowAsync();
        (await leavingPaidWithTheReceipt.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        await leavingPaid.Should().NotThrowAsync();
        foreach (var refused in new[] { receiptWhilePending, receiptOnConvenio, receiptWithoutFinance })
        {
            (await refused.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        }
    }

    [Fact]
    public async Task History_TakesTheReceiptActions_AndRefusesUnknownOnes()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var appointment = await s.AddAppointmentAsync(provider, patient, new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero), "attended", Ct);

        // Act
        var unknown = () => InsertHistoryAsync(s, provider, patient, appointment, "receipt_sent");
        var rows = async () =>
        {
            foreach (var action in new[] { "receipt_issued", "receipt_cleared", "comprovante_emailed" })
            {
                await InsertHistoryAsync(s, provider, patient, appointment, action);
            }
        };

        // Assert
        (await unknown.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        await rows.Should().NotThrowAsync();
    }

    private static Task PatientAsync(RetentionScratch s, Guid patient, string set) =>
        s.ExecuteAsync($"""UPDATE "Patients" SET {set} WHERE "Id" = @p""", Ct, ("p", patient));

    private static Task AppointmentAsync(RetentionScratch s, Guid appointment, string set) =>
        s.ExecuteAsync($"""UPDATE "Appointments" SET {set} WHERE "Id" = @a""", Ct, ("a", appointment));

    private static Task InsertHistoryAsync(RetentionScratch s, Guid provider, Guid patient, Guid appointment, string action) =>
        s.ExecuteAsync(
            """
            INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","AppointmentId","ActorType","Action","Detail")
            VALUES (@p, @pa, @a, 'provider', @action, '2026-12-15')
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
