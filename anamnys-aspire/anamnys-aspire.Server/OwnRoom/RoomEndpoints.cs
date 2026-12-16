using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.LiveSession;
using Anamnys.Server.Patients;
using Anamnys.Server.RecordingConsents;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.OwnRoom;

// design/specs/2026-11-21-own-room-call-design.md §3. PHI group (401 before anything; a patient session is 401 too),
// provider-scoped, 404 for another provider's appointment, every answer Cache-Control: no-store. Handlers are thin:
// resolve the provider from the session, delegate, map the outcome.
public static class RoomEndpoints
{
    public static void AddOwnRoom(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(OwnRoomOptions.Section).Get<OwnRoomOptions>() ?? new OwnRoomOptions();
        options.TurnUrls = OwnRoomOptions.SplitUrls(options.TurnUrls);
        if (OwnRoomOptions.Problem(options, builder.Environment.IsDevelopment()) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<TurnCredentials>();
        builder.Services.AddOwnRoomSignalling();
    }

    // The signalling hub's services: the patient's room-pass scheme (listed by the hub alone), the room presence and the
    // signals the REST endpoints send through the hub. SignalR itself is added by AddLiveSession.
    public static IServiceCollection AddOwnRoomSignalling(this IServiceCollection services)
    {
        services.AddSingleton<RoomPresence>();
        services.AddSingleton<RoomSignals>();
        // The patient's recording badge follows the live session's recordings of the appointment (needs RecordingBuffers,
        // which AddLiveSession registers).
        services.AddSingleton<ISessionRecordingListener>(sp => sp.GetRequiredService<RoomSignals>());
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, RoomPassHandler>(RoomPassHandler.SchemeName, null);
        return services;
    }

    public static void MapRoomHub(this IEndpointRouteBuilder app) => app.MapHub<RoomHub>("/hubs/room");

    public static void MapRoomEndpoints(this RouteGroupBuilder phi)
    {
        var room = phi.MapGroup("appointments/{id:guid}/room");

        room.MapGet("", async (
            Guid id, HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetAsync(http, db, options, turn, providerId, id, clock.GetUtcNow(), ct)
                : Results.Unauthorized())
            .NoReadLog("settings").RequiresFeature(FeatureKeys.OwnRoom);

        room.MapPost("link", async (
            Guid id, RoomLinkRequest? body, HttpContext http, AnamnysDbContext db, OwnRoomOptions options, IDataProtectionProvider dataProtection,
            IConfiguration configuration, IHostEnvironment environment, TimeProvider clock, RoomSignals signals, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await LinkAsync(http, db, options, dataProtection, PublicConsentEndpoints.PortalBaseUrl(http, configuration, environment), providerId,
                    id, body?.Regenerate == true, clock.GetUtcNow(), ct, signals)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.OwnRoom);

        room.MapPost("admit", async (
            Guid id, HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, TimeProvider clock, RoomSignals signals,
            CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await AdmitAsync(http, db, options, turn, providerId, id, clock.GetUtcNow(), ct, signals)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.OwnRoom);

        room.MapPost("end", async (
            Guid id, HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, TimeProvider clock, RoomSignals signals,
            CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await EndAsync(http, db, options, turn, providerId, id, clock.GetUtcNow(), ct, signals)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.OwnRoom);

        phi.MapGet("providers/me/room-settings", async (HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetSettingsAsync(http, db, providerId, ct)
                : Results.Unauthorized())
            .NoReadLog("settings").NoFeatureGate("read_existing");

        phi.MapPut("providers/me/room-settings", async (
            RoomSettingsRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await PutSettingsAsync(http, db, providerId, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.OwnRoom);
    }

    internal static async Task<IResult> GetAsync(
        HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, Guid providerId, Guid appointmentId,
        DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        return await RoomService.GetAsync(db, options, turn, providerId, appointmentId, now, ct) is { } view
            ? Results.Ok(view)
            : Results.NotFound();
    }

    internal static async Task<IResult> LinkAsync(
        HttpContext http, AnamnysDbContext db, OwnRoomOptions options, IDataProtectionProvider dataProtection, Uri? portalBaseUrl,
        Guid providerId, Guid appointmentId, bool regenerate, DateTimeOffset now, CancellationToken ct, RoomSignals? signals = null)
    {
        NoStore(http);
        // The link's base is the configured patient app (PatientPortal:BaseUrl), never the request's Host header; outside
        // Development the server does not start without it, so this is a last guard.
        if (portalBaseUrl is null)
        {
            return Results.Json(new
            {
                message = "O endereço do portal do paciente não está configurado.", code = "portal_not_configured",
            }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        var result = await RoomService.IssueLinkAsync(db, options, dataProtection, portalBaseUrl, providerId, appointmentId, regenerate, now, ct);
        if (result.Outcome != RoomOutcome.Ok)
        {
            return Problem(result.Outcome);
        }
        // A new link (regenerate, or a re-issue after lost keys) revokes the connected patient's pass: Ended("revoked"), and
        // the room's admission follows the database again. A plain copy stored nothing and touches neither.
        if (signals is not null && result.Issued
            && await db.RoomSessions.AsNoTracking().Where(r => r.AppointmentId == appointmentId && r.ProviderId == providerId)
                .Select(r => (Guid?)r.Id).SingleOrDefaultAsync(ct) is { } roomId)
        {
            await signals.RecheckPatientAsync(db, options, roomId, now, ct);
        }
        return Results.Ok(result.Link);
    }

    internal static async Task<IResult> AdmitAsync(
        HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, Guid providerId, Guid appointmentId,
        DateTimeOffset now, CancellationToken ct, RoomSignals? signals = null)
    {
        NoStore(http);
        // With the hub's signals (always, through the route), a patient must be connected and waiting now.
        var result = await RoomService.AdmitAsync(db, options, turn, providerId, appointmentId, now, ct, signals is null ? null : signals.PatientWaiting);
        if (result.Outcome != RoomOutcome.Ok)
        {
            return Problem(result.Outcome);
        }
        if (signals is not null && result.View?.RoomId is { } roomId)
        {
            await signals.AdmittedAsync(db, roomId, now, ct);
        }
        return Results.Ok(result.View);
    }

    internal static async Task<IResult> EndAsync(
        HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, Guid providerId, Guid appointmentId,
        DateTimeOffset now, CancellationToken ct, RoomSignals? signals = null)
    {
        NoStore(http);
        var result = await RoomService.EndAsync(db, options, turn, providerId, appointmentId, now, ct);
        if (result.Outcome != RoomOutcome.Ok)
        {
            return Problem(result.Outcome);
        }
        if (signals is not null && result.View?.RoomId is { } roomId)
        {
            await signals.EndedAsync(roomId, ct);
        }
        return Results.Ok(result.View);
    }

    internal static async Task<IResult> GetSettingsAsync(HttpContext http, AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        NoStore(http);
        return await RoomService.GetSettingsAsync(db, providerId, ct) is { } view ? Results.Ok(view) : Results.NotFound();
    }

    internal static async Task<IResult> PutSettingsAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, RoomSettingsRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (body?.OfferOwnRoom is not { } offer)
        {
            return Results.BadRequest(new { message = "Informe se a sala Anamnys é oferecida.", code = "invalid" });
        }
        return await RoomService.SetSettingsAsync(db, providerId, offer, now, ct) is { } view ? Results.Ok(view) : Results.NotFound();
    }

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

    internal static IResult Problem(RoomOutcome outcome) => outcome switch
    {
        RoomOutcome.NotFound => Results.NotFound(),
        RoomOutcome.Disabled => Results.Conflict(new
        {
            message = "A sala Anamnys não está ativada. Ative-a em Configurações → Agenda.", code = "room_disabled",
        }),
        RoomOutcome.NotOnline => Results.Conflict(new
        {
            message = "A sala Anamnys é só para consultas online.", code = "not_online",
        }),
        RoomOutcome.Closed => Results.Conflict(new
        {
            message = "Esta consulta foi cancelada, já terminou ou a sala foi encerrada.", code = "room_closed",
        }),
        RoomOutcome.BirthDateMissing => Results.BadRequest(new
        {
            message = "Informe a data de nascimento do paciente antes de gerar o link: ela é pedida na entrada da sala.",
            code = "patient_birthdate_missing",
        }),
        RoomOutcome.NotOpen => Results.Conflict(new
        {
            message = "A sala não está aberta agora.", code = "room_not_open",
        }),
        RoomOutcome.PatientNotWaiting => Results.Conflict(new
        {
            message = "O paciente ainda não está na sala de espera.", code = "patient_not_waiting",
        }),
        _ => Results.Conflict(new { message = "A sala ainda não foi aberta.", code = "no_room" }),
    };
}
