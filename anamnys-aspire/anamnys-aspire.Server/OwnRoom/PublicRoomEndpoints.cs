using Anamnys.Server.Data;
using Anamnys.Server.Notifications;
using Microsoft.AspNetCore.DataProtection;

namespace Anamnys.Server.OwnRoom;

// The patient's room link (design/specs/2026-11-21-own-room-call-design.md §3). Anonymous: the token is the credential, and
// only its SHA-256 is looked up. Rate limited by the public policy; every answer is no-store. An unknown or malformed link
// answers 410; a link outside its window answers 409 with the state. Nothing about the patient is answered before the
// date of birth is verified; then the view also gives the room id and whether the recording consent is pending.
public static class PublicRoomEndpoints
{
    public const string GoneMessage = "Este link não é mais válido.";

    public static void MapPublicRoomEndpoints(this WebApplication app)
    {
        var room = app.MapGroup("/api/public/room").RequireRateLimiting(ConfirmationEndpoints.RateLimitPolicy);

        room.MapGet("{token}", async (
            string token, HttpContext http, AnamnysDbContext db, OwnRoomOptions options, IDataProtectionProvider dataProtection, TimeProvider clock,
            CancellationToken ct) =>
            await ViewAsync(http, db, options, token, clock.GetUtcNow(), ct, dataProtection));

        room.MapPost("{token}/verify", async (
            string token, RoomVerifyRequest? body, HttpContext http, AnamnysDbContext db, OwnRoomOptions options, IDataProtectionProvider dataProtection,
            TimeProvider clock, CancellationToken ct) =>
            await VerifyAsync(http, db, options, dataProtection, token, body, clock.GetUtcNow(), ct));

        room.MapGet("{token}/ice", async (
            string token, HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, IDataProtectionProvider dataProtection,
            TimeProvider clock, CancellationToken ct) =>
            await IceAsync(http, db, options, turn, dataProtection, token, clock.GetUtcNow(), ct));
    }

    internal static async Task<IResult> ViewAsync(
        HttpContext http, AnamnysDbContext db, OwnRoomOptions options, string token, DateTimeOffset now, CancellationToken ct,
        IDataProtectionProvider? dataProtection = null)
    {
        NoStore(http);
        // The room cookie, when present, may add roomId and recordingConsentPending (only for a pass from this very link).
        var pass = dataProtection is null ? null : RoomCookie.Read(http, dataProtection, now);
        var result = await RoomService.ViewAsync(db, options, token, now, ct, pass);
        return result.Outcome == PublicRoomOutcome.Ok ? Results.Ok(result.View) : Answer(result);
    }

    internal static async Task<IResult> VerifyAsync(
        HttpContext http, AnamnysDbContext db, OwnRoomOptions options, IDataProtectionProvider dataProtection, string token,
        RoomVerifyRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var result = await RoomService.VerifyAsync(db, options, token, body, now, ct);
        if (result.Outcome != PublicRoomOutcome.Ok)
        {
            return Answer(result);
        }
        RoomCookie.Append(http, dataProtection, result.Pass!);
        return Results.Ok(new RoomVerifiedView(result.Pass!.RoomId));
    }

    internal static async Task<IResult> IceAsync(
        HttpContext http, AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, IDataProtectionProvider dataProtection,
        string token, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var pass = RoomCookie.Read(http, dataProtection, now);
        var result = await RoomService.IceAsync(db, options, turn, token, pass, now, ct);
        return result.Outcome == PublicRoomOutcome.Ok ? Results.Ok(result.Ice) : Answer(result);
    }

    private static IResult Answer(PublicRoomResult result) => result.Outcome switch
    {
        PublicRoomOutcome.BirthDateRequired => Results.BadRequest(new
        {
            message = "Informe a data de nascimento.", code = "birthdate_required",
        }),
        PublicRoomOutcome.BirthDateMismatch => Results.BadRequest(new
        {
            message = "A data de nascimento não confere com o cadastro.", code = "birthdate_mismatch",
            remainingAttempts = result.RemainingAttempts,
        }),
        PublicRoomOutcome.Blocked => Results.Conflict(new
        {
            message = "Este link foi bloqueado após várias tentativas. Peça um novo link ao profissional.", code = "blocked",
            state = RoomRules.ApiState(RoomState.Blocked), opensAt = (DateTimeOffset?)null,
        }),
        PublicRoomOutcome.NotOpen => Results.Conflict(new
        {
            message = result.Evaluation!.State == RoomState.NotYetOpen
                ? "A sala ainda não está aberta. Ela abre 15 minutos antes da consulta."
                : "Este link expirou.",
            code = RoomRules.ApiState(result.Evaluation.State),
            state = RoomRules.ApiState(result.Evaluation.State),
            opensAt = result.Evaluation.OpensAt,
        }),
        PublicRoomOutcome.Unauthorized => Results.Unauthorized(),
        _ => Results.Json(new { message = GoneMessage }, statusCode: StatusCodes.Status410Gone),
    };

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";
}
