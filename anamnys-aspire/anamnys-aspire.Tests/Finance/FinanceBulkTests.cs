using Anamnys.Server.Data.Entities;
using Anamnys.Server.Finance;
using Anamnys.Tests.Tiss;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Finance;

using static FinanceSeed;

// design/specs/2026-12-15-session-finance-design.md §3 on a scratch database: bulk "Marcar como pagas" is all-or-nothing, one
// payment_changed row per session in the same transaction.
[Collection(SharedAppHostCollection.Name)]
public class FinanceBulkTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static readonly DateOnly PaidOn = new(2026, 11, 10);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<MarkPaidResult> MarkAsync(TissScene s, Guid[] ids, string method = "pix", Guid? provider = null)
    {
        await using var db = s.CreateDbContext();
        return await FinanceService.MarkPaidAsync(db, provider ?? s.Provider, ids, PaidOn, method, Now, Ct);
    }

    private static async Task<Appointment> LoadAsync(TissScene s, Guid id)
    {
        await using var db = s.CreateDbContext();
        return await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id, Ct);
    }

    private static async Task<List<AppointmentHistoryEntry>> HistoryAsync(TissScene s, params Guid[] ids)
    {
        await using var db = s.CreateDbContext();
        return await db.AppointmentHistory.AsNoTracking().Where(h => h.AppointmentId != null && ids.Contains(h.AppointmentId.Value) && h.Action == "payment_changed")
            .OrderBy(h => h.AppointmentId).ToListAsync(Ct);
    }

    [Fact]
    public async Task MarkPaid_AllValid_PaysEverySessionAndWritesOneHistoryRowEach()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var first = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), priceCents: 15000, ct: Ct);
        var second = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 10), paymentStatus: "exempt", priceCents: 12000, ct: Ct);
        var charged = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 12), status: "no_show", chargeNoShow: true, priceCents: 9000, ct: Ct);

        // Act
        var result = await MarkAsync(s, [first, second, charged, first]);

        // Assert
        result.Should().BeEquivalentTo(new MarkPaidResult(3, []));
        foreach (var id in new[] { first, second, charged })
        {
            var a = await LoadAsync(s, id);
            (a.PaymentStatus, a.PaidOn, a.PaymentMethod).Should().Be(("paid", PaidOn, "pix"));
        }
        var history = await HistoryAsync(s, first, second, charged);
        history.Should().HaveCount(3);
        history.Should().OnlyContain(h => h.ToPayment == "paid" && h.Detail == "pix 2026-11-10" && h.ActorType == "provider");
        history.Select(h => h.FromPayment).Should().BeEquivalentTo("pending", "exempt", "pending");
        history.Select(h => h.ToPriceCents).Should().BeEquivalentTo([15000, 12000, 9000]);
    }

    [Fact]
    public async Task MarkPaid_ASessionAlreadyPaidTheSameWay_IsOkButWritesNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var same = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), paymentStatus: "paid", paidOn: PaidOn, method: "pix", ct: Ct);
        var other = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), ct: Ct);

        // Act
        var result = await MarkAsync(s, [same, other]);

        // Assert
        result.Updated.Should().Be(1);
        (await HistoryAsync(s, same, other)).Select(h => h.AppointmentId).Should().Equal(other);
    }

    public static TheoryData<string> BadKinds => ["foreign", "scheduled", "convenio", "archived", "missing", "unfilled", "uncharged", "novalue"];

    [Theory]
    [MemberData(nameof(BadKinds))]
    public async Task MarkPaid_OneBadId_Returns400ListingItAndChangesNothing(string kind)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var good = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), ct: Ct);
        var bad = kind switch
        {
            "foreign" => await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 4), ct: Ct),
            "scheduled" => await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), status: "scheduled", ct: Ct),
            "convenio" => await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct),
            "archived" => await ArchivedSessionAsync(s),
            "unfilled" => await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), billingType: null, priceCents: null, paymentStatus: null, ct: Ct),
            "novalue" => await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), priceCents: null, ct: Ct),
            "uncharged" => await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), status: "no_show", ct: Ct),
            _ => Guid.NewGuid(),
        };

        // Act
        var result = await MarkAsync(s, [good, bad]);

        // Assert
        result.Updated.Should().Be(0);
        result.BadIds.Should().Equal(bad);
        var a = await LoadAsync(s, good);
        (a.PaymentStatus, a.PaidOn, a.PaymentMethod).Should().Be(("pending", null, null));
        (await HistoryAsync(s, good)).Should().BeEmpty();
    }

    private static async Task<Guid> ArchivedSessionAsync(TissScene s)
    {
        var archived = await s.Db.AddPatientAsync(s.Provider, "Arquivada", Ct);
        var id = await AddSessionAsync(s, s.Provider, archived, Local(2026, 11, 4), ct: Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", archived));
        return id;
    }

    [Fact]
    public async Task MarkPaid_AnotherProvidersSession_IsABadIdAndStaysUntouched()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var foreign = await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 4), ct: Ct);

        // Act
        var result = await MarkAsync(s, [foreign]);

        // Assert
        result.BadIds.Should().Equal(foreign);
        (await LoadAsync(s, foreign)).PaymentStatus.Should().Be("pending");
    }
}
