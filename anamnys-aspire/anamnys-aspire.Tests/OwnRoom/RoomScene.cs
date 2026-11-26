using System.Text.Json;
using Anamnys.Server.Data;
using Anamnys.Server.OwnRoom;
using Anamnys.Server.RecordingConsents;
using Anamnys.Tests.Retention;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Anamnys.Tests.OwnRoom;

// A scratch database from the bootstrap script (which carries design/migrations/2026-11-21-own-room.sql), so these tests
// do not depend on the dev database having the migration applied. The provider offers the room and has an online
// appointment (Monday 2026-11-23, 10:00-10:50 in São Paulo) with Benedita (born 1990-05-04); a second provider owns the
// stranger and her online appointment at the same time.
internal sealed class RoomScene(
    RetentionScratch db, Guid provider, Guid patient, Guid appointment, Guid otherProvider, Guid strangerAppointment) : IAsyncDisposable
{
    public static readonly DateTimeOffset StartsAt = new(2026, 11, 23, 13, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset EndsAt = StartsAt.AddMinutes(50);
    public static readonly DateTimeOffset InWindow = StartsAt.AddMinutes(-5);
    public static readonly DateTimeOffset BeforeWindow = StartsAt.AddHours(-2);
    public static readonly DateOnly Birth = new(1990, 5, 4);
    public static readonly Uri Portal = new("https://portal.test/patient");
    public const string TurnSecret = "test-turn-secret";

    public static readonly OwnRoomOptions Options = new()
    {
        TurnSecret = TurnSecret,
        TurnUrls = ["stun:turn.test:3478", "turn:turn.test:3478?transport=udp"],
    };

    public static readonly TurnCredentials Turn = new(Options);

    public RetentionScratch Db { get; } = db;
    public Guid Provider { get; } = provider;
    public Guid Patient { get; } = patient;
    public Guid Appointment { get; } = appointment;
    public Guid OtherProvider { get; } = otherProvider;
    public Guid StrangerAppointment { get; } = strangerAppointment;
    public IDataProtectionProvider DataProtection { get; } = new EphemeralDataProtectionProvider();

    public static async Task<RoomScene> CreateAsync(SharedAppHostFixture fixture, CancellationToken ct)
    {
        var db = await RetentionScratch.CreateAsync(fixture, ct);
        var provider = await db.AddProviderAsync(ct, withCrp: true);
        var patient = await db.AddPatientAsync(provider, "Benedita", ct);
        var other = await db.AddProviderAsync(ct, withCrp: true);
        var stranger = await db.AddPatientAsync(other, "Estranha", ct);
        // A scene without appointments sets up the rows the appointments need, then the real scene is made with them.
        var setup = new RoomScene(db, provider, patient, Guid.Empty, other, Guid.Empty);
        await setup.SetPatientAsync(patient, "benedita@example.test", Birth, ct);
        await setup.SetPatientAsync(stranger, "estranha@example.test", Birth, ct);
        await setup.SetOfferAsync(provider, true, ct);
        await setup.SetOfferAsync(other, true, ct);
        var appointment = await setup.AddAppointmentAsync(provider, patient, StartsAt, ct);
        var strangerAppointment = await setup.AddAppointmentAsync(other, stranger, StartsAt, ct);
        return new RoomScene(db, provider, patient, appointment, other, strangerAppointment);
    }

    public AnamnysDbContext CreateDbContext() => Db.CreateDbContext();

    public Task SetPatientAsync(Guid patient, string? email, DateOnly? birth, CancellationToken ct) =>
        Db.ExecuteAsync("""UPDATE "Patients" SET "ContactEmail" = @e, "DateOfBirth" = @b WHERE "Id" = @pa""", ct,
            ("pa", patient), ("e", (object?)email ?? DBNull.Value), ("b", (object?)birth ?? DBNull.Value));

    public Task SetOfferAsync(Guid provider, bool offer, CancellationToken ct) =>
        Db.ExecuteAsync("""UPDATE "Providers" SET "OfferOwnRoom" = @o WHERE "Id" = @p""", ct, ("p", provider), ("o", offer));

    public async Task<Guid> AddAppointmentAsync(Guid provider, Guid patient, DateTimeOffset startsAt, CancellationToken ct,
        string modality = "online", string status = "scheduled")
    {
        var id = Guid.NewGuid();
        await Db.ExecuteAsync(
            """
            INSERT INTO "Appointments" ("Id","ProviderId","PatientId","StartsAt","EndsAt","Modality","Status","CancelledAt")
            VALUES (@id, @p, @pa, @s, @s + interval '50 minutes', @m, @status, CASE WHEN @status = 'cancelled' THEN now() END)
            """, ct, ("id", id), ("p", provider), ("pa", patient), ("s", startsAt.ToUniversalTime()), ("m", modality), ("status", status));
        return id;
    }

    // "Copiar link" (or regenerate) through the provider service; returns the token in the link.
    public async Task<string> IssueLinkAsync(CancellationToken ct, Guid? appointment = null, DateTimeOffset? now = null, bool regenerate = false)
    {
        await using var db = CreateDbContext();
        var result = await RoomService.IssueLinkAsync(db, Options, DataProtection, Portal, Provider, appointment ?? Appointment, regenerate,
            now ?? BeforeWindow, ct);
        if (result.Outcome != RoomOutcome.Ok)
        {
            throw new InvalidOperationException(result.Outcome.ToString());
        }
        return result.Link!.Url[(result.Link.Url.LastIndexOf('/') + 1)..];
    }

    // The patient's recording consent, sent and signed through the real service (the e-mailed signing link), at 'now'.
    public async Task SignConsentAsync(DateTimeOffset now, CancellationToken ct)
    {
        var sender = new Anamnys.Tests.Notifications.RecordingEmailSender();
        await using (var db = CreateDbContext())
        {
            var sent = await RecordingConsentService.SendAsync(db, sender, Portal, Provider, Patient, null, now, ct);
            if (sent.Outcome != ConsentOutcome.Ok)
            {
                throw new InvalidOperationException(sent.Outcome.ToString());
            }
        }
        var text = sender.Sent.Last().Text;
        const string marker = "/consentimento/";
        var start = text.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var token = text[start..text.IndexOfAny([' ', '\n'], start)].Trim();
        await using (var db = CreateDbContext())
        {
            var signed = await RecordingConsentService.SignAsync(db, new Anamnys.Tests.Notes.FakeNoteFileStore(), sender, Portal,
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, token, new PublicConsentSignRequest(Birth, "Benedita Silva", null, true),
                now.AddMinutes(1), ct);
            if (signed.Outcome != PublicConsentOutcome.Ok)
            {
                throw new InvalidOperationException(signed.Outcome.ToString());
            }
        }
    }

    public Task MarkPatientJoinedAsync(Guid appointment, DateTimeOffset at, CancellationToken ct) =>
        Db.ExecuteAsync("""UPDATE "RoomSessions" SET "PatientJoinedAt" = @at WHERE "AppointmentId" = @a""", ct,
            ("a", appointment), ("at", at.ToUniversalTime()));

    public Task<long> CountAsync(string sql, CancellationToken ct, params (string Name, object Value)[] parameters) =>
        Db.CountAsync(sql, ct, parameters);

    public ValueTask DisposeAsync() => Db.DisposeAsync();

    // ---- Running a handler on a bare HttpContext ------------------------------------------------------------------

    public sealed record Answer(int Status, string CacheControl, byte[] Body, string SetCookie)
    {
        public JsonElement Json => JsonDocument.Parse(Body).RootElement;

        public (int, string?) Code => (Status, Json.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    public static async Task<Answer> ExecuteAsync(Func<HttpContext, Task<IResult>> handler, string? cookie = null)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        if (cookie is not null)
        {
            http.Request.Headers.Cookie = $"{RoomCookie.Name}={cookie}";
        }
        using var body = new MemoryStream();
        http.Response.Body = body;
        var result = await handler(http);
        await result.ExecuteAsync(http);
        return new Answer(http.Response.StatusCode, http.Response.Headers.CacheControl.ToString(), body.ToArray(),
            http.Response.Headers.SetCookie.ToString());
    }
}
