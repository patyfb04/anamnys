using System.Text.Json;
using Anamnys.Server.Data;
using Anamnys.Server.Notes;
using Anamnys.Tests.Integrity;
using Anamnys.Tests.Retention;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Anamnys.Tests.Tiss;

// A scratch database from the bootstrap script (which carries design/migrations/2026-11-28-tiss-guides.sql): a psychologist
// with a complete council and CBO, one patient, an insurer with its provider code, and a second provider with a patient and an
// insurer of their own. Now is Tuesday 2026-11-10, 12:00 in São Paulo.
internal sealed class TissScene : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);
    public static readonly DateOnly Today = new(2026, 11, 10);

    private TissScene(RetentionScratch db) => Db = db;

    public RetentionScratch Db { get; }
    public Guid Provider { get; private set; }
    public Guid Patient { get; private set; }
    public Guid Insurer { get; private set; }
    public Guid OtherProvider { get; private set; }
    public Guid OtherPatient { get; private set; }
    public Guid OtherInsurer { get; private set; }

    public static async Task<TissScene> CreateAsync(SharedAppHostFixture fixture, CancellationToken ct, string councilType = "CRP")
    {
        var s = new TissScene(await RetentionScratch.CreateAsync(fixture, ct));
        s.Provider = await s.Db.AddProviderAsync(ct, withCrp: true, councilType: councilType);
        await s.Db.ExecuteAsync("""UPDATE "Providers" SET "CboCode" = @cbo, "CouncilUf" = 'SP' WHERE "Id" = @p""", ct,
            ("cbo", councilType == "CRP" ? "251510" : "223605"), ("p", s.Provider));
        s.Patient = await s.Db.AddPatientAsync(s.Provider, "Ana", ct);
        s.Insurer = await s.AddInsurerAsync(s.Provider, "Unimed", ct);
        s.OtherProvider = await s.Db.AddProviderAsync(ct, withCrp: true);
        s.OtherPatient = await s.Db.AddPatientAsync(s.OtherProvider, "Estranha", ct);
        s.OtherInsurer = await s.AddInsurerAsync(s.OtherProvider, "Outra", ct);
        return s;
    }

    public AnamnysDbContext CreateDbContext() => Db.CreateDbContext();

    public async Task<Guid> AddInsurerAsync(Guid provider, string name, CancellationToken ct, string? providerCode = "PREST01")
    {
        var id = Guid.NewGuid();
        await Db.ExecuteAsync(
            """INSERT INTO "Insurers" ("Id","ProviderId","Name","AnsRegistry","ProviderCode") VALUES (@id, @p, @n, '123456', @code)""",
            ct, ("id", id), ("p", provider), ("n", name), ("code", (object?)providerCode ?? DBNull.Value));
        return id;
    }

    public async Task<Guid> AddPlanAsync(Guid provider, Guid patient, Guid insurer, bool primary, CancellationToken ct, string card = "0001234567890")
    {
        var id = Guid.NewGuid();
        await Db.ExecuteAsync(
            """
            INSERT INTO "PatientPlans" ("Id","ProviderId","PatientId","InsurerId","CardNumber","IsPrimary","CreatedAt")
            VALUES (@id, @p, @pa, @i, @card, @primary, now())
            """, ct, ("id", id), ("p", provider), ("pa", patient), ("i", insurer), ("card", card), ("primary", primary));
        return id;
    }

    public Task AddPriceAsync(Guid provider, Guid insurer, string code, decimal value, DateOnly from, CancellationToken ct) =>
        Db.ExecuteAsync(
            """
            INSERT INTO "InsurerPrices" ("Id","ProviderId","InsurerId","ProcedureCode","UnitValue","ValidFrom")
            VALUES (gen_random_uuid(), @p, @i, @code, @v, @from)
            """, ct, ("p", provider), ("i", insurer), ("code", code), ("v", value), ("from", from));

    public async Task<Guid> AddBatchAsync(Guid provider, Guid insurer, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await Db.ExecuteAsync(
            """
            INSERT INTO "TissBatches" ("Id","ProviderId","InsurerId","BatchNumber","PeriodFrom","PeriodTo","TissVersion","XmlObjectKey","PdfObjectKey","Hash")
            VALUES (@id, @p, @i, (SELECT COALESCE(MAX("BatchNumber"), 0) + 1 FROM "TissBatches" WHERE "ProviderId" = @p),
                    '2026-11-01', '2026-11-30', '4.03.00', 'x.xml', 'x.zip', 'abc')
            """, ct, ("id", id), ("p", provider), ("i", insurer));
        return id;
    }

    // A guide written directly (bypassing the draft step), on a signed note of its own.
    public async Task<Guid> AddGuideAsync(
        Guid provider, Guid patient, Guid plan, Guid insurer, CancellationToken ct, string status = "draft", Guid? batch = null,
        string? procedure = "50000470", decimal? value = 150m, DateOnly? serviceDate = null, string? number = null)
    {
        var note = await Db.AddNoteAsync(provider, patient, Now.AddDays(-1), ct, signedAt: Now.AddDays(-1));
        var id = Guid.NewGuid();
        await Db.ExecuteAsync(
            """
            INSERT INTO "TissGuides" ("Id","ProviderId","NoteId","PatientId","PatientPlanId","InsurerId","GuideNumber","ProcedureCode",
                                      "ServiceDate","DurationMinutes","Quantity","UnitValue","BatchId","Status","ReadyAt","CreatedAt")
            VALUES (@id, @p, @n, @pa, @plan, @i, @num, @code, @date, 50, 1, @v, @batch, @status,
                    CASE WHEN @status <> 'draft' THEN now() END, now())
            """,
            ct, ("id", id), ("p", provider), ("n", note), ("pa", patient), ("plan", plan), ("i", insurer),
            ("num", number ?? id.ToString("N")[..12]), ("code", (object?)procedure ?? DBNull.Value), ("date", serviceDate ?? Today.AddDays(-1)),
            ("v", (object?)value ?? DBNull.Value), ("batch", (object?)batch ?? DBNull.Value), ("status", status));
        return id;
    }

    // A denied line written directly. appeal: none, sent, recovered or kept (sentAt defaults to Today, ResolvedAt to now).
    public async Task<Guid> AddDenialAsync(
        Guid provider, Guid guide, string code, decimal amount, string appeal = "none", decimal? recovered = null, string? note = null, DateOnly? sentAt = null)
    {
        var id = Guid.NewGuid();
        await Db.ExecuteAsync(
            """
            INSERT INTO "Denials" ("Id","ProviderId","GuideId","ReasonCode","Amount","Note","AppealStatus","AppealSentAt","RecoveredAmount","ResolvedAt","ReceivedAt")
            VALUES (@id, @p, @g, @code, @amount, @note, @appeal, CASE WHEN @appeal <> 'none' THEN @sent END, @recovered,
                    CASE WHEN @appeal IN ('recovered', 'kept') THEN now() END, now())
            """, CancellationToken.None, ("id", id), ("p", provider), ("g", guide), ("code", code), ("amount", amount), ("note", (object?)note ?? DBNull.Value),
            ("appeal", appeal), ("sent", sentAt ?? Today), ("recovered", (object?)recovered ?? DBNull.Value));
        return id;
    }

    // The guide as the insurer returned it: status paid or denied with the statement date.
    public Task ReturnGuideAsync(Guid guide, string status, DateOnly returnedAt) =>
        Db.ExecuteAsync("""UPDATE "TissGuides" SET "Status" = @s, "ReturnedAt" = @r WHERE "Id" = @g""", CancellationToken.None,
            ("s", status), ("r", returnedAt), ("g", guide));

    public Task SetSubmittedAtAsync(Guid guide, DateTimeOffset at) =>
        Db.ExecuteAsync("""UPDATE "TissGuides" SET "SubmittedAt" = @at WHERE "Id" = @g""", CancellationToken.None, ("at", at.ToUniversalTime()), ("g", guide));

    public Task SetQuantityAsync(Guid guide, int quantity) =>
        Db.ExecuteAsync("""UPDATE "TissGuides" SET "Quantity" = @q WHERE "Id" = @g""", CancellationToken.None, ("q", quantity), ("g", guide));

    public async Task<List<(string Code, decimal Amount, string Appeal)>> DenialsOfAsync(Guid guide)
    {
        await using var db = CreateDbContext();
        return (await db.Denials.AsNoTracking().Where(d => d.GuideId == guide).OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync())
            .Select(d => (d.ReasonCode, d.Amount, d.AppealStatus)).ToList();
    }

    // An authorization of the plan, valid from 30 days before to 60 days after Today unless given.
    public async Task<Guid> AddAuthorizationAsync(
        Guid provider, Guid patient, Guid plan, Guid insurer, CancellationToken ct, string code = "50000470", string number = "SENHA1",
        int sessions = 12, DateOnly? from = null, DateOnly? until = null, DateOnly? granted = null)
    {
        var id = Guid.NewGuid();
        await Db.ExecuteAsync(
            """
            INSERT INTO "InsurerAuthorizations" ("Id","ProviderId","PatientId","InsurerId","PatientPlanId","ProcedureCode","Number","AuthorizationDate",
                                                 "SessionsAuthorized","ValidFrom","ValidUntil")
            VALUES (@id, @p, @pa, @i, @pl, @code, @num, @granted, @n, @from, @until)
            """, ct, ("id", id), ("p", provider), ("pa", patient), ("i", insurer), ("pl", plan), ("code", code), ("num", number),
            ("granted", granted ?? Today.AddDays(-31)), ("n", sessions), ("from", from ?? Today.AddDays(-30)), ("until", until ?? Today.AddDays(60)));
        return id;
    }

    public Task LinkGuideAsync(Guid guide, Guid authorization, CancellationToken ct) =>
        Db.ExecuteAsync("""UPDATE "TissGuides" SET "AuthorizationId" = @a WHERE "Id" = @g""", ct, ("a", authorization), ("g", guide));

    // A DAP note ready to sign, optionally linked to a session (start, minutes) of the scene's patient.
    public async Task<Guid> AddReadyNoteAsync(Guid patient, CancellationToken ct, DateTimeOffset? sessionStart = null, int? sessionMinutes = null)
    {
        var note = await IntegrityTestData.AddReadyNoteAsync(Db, Provider, patient, ct);
        await Db.ExecuteAsync("""UPDATE "Notes" SET "CreatedAt" = @at WHERE "Id" = @n""", ct, ("at", Now.ToUniversalTime()), ("n", note));
        if (sessionStart is { } start)
        {
            var session = await Db.AddSessionAsync(Provider, patient, start, ct, actualStart: start);
            await Db.ExecuteAsync("""UPDATE "Sessions" SET "ActualEnd" = @end WHERE "Id" = @s""", ct,
                ("end", start.AddMinutes(sessionMinutes ?? 50).ToUniversalTime()), ("s", session));
            await Db.ExecuteAsync("""UPDATE "Notes" SET "SessionId" = @s WHERE "Id" = @n""", ct, ("s", session), ("n", note));
        }
        return note;
    }

    public async Task<SignOutcome> SignAsync(Guid note, CancellationToken ct)
    {
        await using var db = CreateDbContext();
        return await NoteEditing.SignAsync(db, Provider, note, Now, ct);
    }

    public async Task<List<string>> AuditAsync(string action, CancellationToken ct)
    {
        await using var db = CreateDbContext();
        return await db.AuditEntries.AsNoTracking().Where(a => a.ActorId == Provider && a.Action == action)
            .OrderBy(a => a.At).ThenBy(a => a.Id)
            .Select(a => a.FieldChanged + " " + a.PreviousValue + " " + a.NewValue)
            .ToListAsync(ct);
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}

internal sealed record Answer(int Status, string? CacheControl, byte[] Bytes)
{
    public string Body => System.Text.Encoding.UTF8.GetString(Bytes);

    public JsonElement Json => JsonDocument.Parse(Bytes).RootElement;

    public string? Code => Bytes.Length > 0 && Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("code", out var c) ? c.GetString() : null;
}

internal static class TissHttp
{
    public static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");

    // Runs a handler's result the way the pipeline does, against an in-memory response.
    public static async Task<Answer> ExecuteAsync(Func<HttpContext, Task<IResult>> handler)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        http.Response.Body = body;
        var result = await handler(http);
        await result.ExecuteAsync(http);
        return new Answer(http.Response.StatusCode, http.Response.Headers.CacheControl.ToString(), body.ToArray());
    }
}
