using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.RecordingConsents;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.OwnRoom;

public enum RoomOutcome { Ok, NotFound, Disabled, NotOnline, Closed, BirthDateMissing, NotOpen, PatientNotWaiting, NoRoom }

// Issued: a link call stored a new token (the old link and its passes stopped working); false for a plain copy.
public sealed record RoomResult(RoomOutcome Outcome, ProviderRoomView? View = null, RoomLinkView? Link = null, bool Issued = false);

// The room link token an appointment e-mail carries; IsNew when it still has to be stored after the send.
public sealed record EmailRoomToken(string Token, bool IsNew);

// Gone: an unknown or malformed link (one answer for all). NotOpen: the window state is in Evaluation.
public enum PublicRoomOutcome { Ok, Gone, NotOpen, BirthDateRequired, BirthDateMismatch, Blocked, Unauthorized }

public sealed record PublicRoomResult(
    PublicRoomOutcome Outcome,
    RoomEvaluation? Evaluation = null,
    int RemainingAttempts = 0,
    RoomPass? Pass = null,
    PublicRoomView? View = null,
    RoomIceView? Ice = null);

// One appointment's room, as the room code reads it: the appointment, the provider's setting and name, the patient's date
// of birth, and the room row when there is one.
public sealed class RoomRow
{
    public Guid AppointmentId { get; set; }
    public Guid ProviderId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public string Status { get; set; } = "";
    public string Modality { get; set; } = "";
    public bool OfferOwnRoom { get; set; }
    public string ProviderName { get; set; } = "";
    public DateOnly? DateOfBirth { get; set; }
    public Guid? RoomId { get; set; }
    public int FailedBirthDateCount { get; set; }
    public DateTimeOffset? PatientJoinedAt { get; set; }
    public DateTimeOffset? AdmittedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

// The room's data rules (design/specs/2026-11-21-own-room-call-design.md §2, §3). Every provider query filters by the
// provider; the public calls find the room by the SHA-256 of the link's token only. A discarded patient's appointment has
// no room. Audit values are ids and codes; never names, dates of birth or tokens.
public static class RoomService
{
    public const string LinkIssuedAction = "room_link_issued";
    public const string PatientJoinedAction = "room_patient_joined";
    public const string AdmittedAction = "room_patient_admitted";
    public const string EndedAction = "room_ended";
    public const string AuditField = "own_room";
    public const string SettingsChangedAction = "room_settings_changed";
    public const string SettingsField = "offer_own_room";

    public const string ViaProvider = "provider";
    public const string ViaEmail = "email";

    // ---- Provider ------------------------------------------------------------------------------------------------

    // "Copiar link": the current link when one exists and can still be decrypted (no write, no audit); otherwise, or with
    // regenerate, a new token (the old link stops working, the failed count starts over; audited). Regenerate is also how a
    // link blocked after 5 wrong dates of birth is unblocked.
    public static async Task<RoomResult> IssueLinkAsync(
        AnamnysDbContext db, OwnRoomOptions options, IDataProtectionProvider dataProtection, Uri portalBaseUrl, Guid providerId,
        Guid appointmentId, bool regenerate, DateTimeOffset now, CancellationToken ct)
    {
        var row = await LoadAsync(db, providerId, appointmentId, ct);
        if (row is null)
        {
            return new RoomResult(RoomOutcome.NotFound);
        }
        if (Unavailable(row, options, now) is { } refused)
        {
            return new RoomResult(refused);
        }
        if (row.DateOfBirth is null)
        {
            return new RoomResult(RoomOutcome.BirthDateMissing);
        }
        var (token, issued) = await db.InTransactionAsync(async ct =>
        {
            // Insert-or-keep, then lock: two first copies (or a copy and the e-mail worker) serialise on the row.
            await EnsureRoomAsync(db, appointmentId, providerId, now, ct);
            var room = await LockByAppointmentAsync(db, appointmentId, providerId, ct);
            if (!regenerate && RoomTokens.TryUnprotect(dataProtection, room?.EntryTokenProtected, room?.EntryTokenHash) is { } current)
            {
                return (current, false);
            }
            var fresh = RoomTokens.NewToken();
            ApplyToken(db, dataProtection, room, appointmentId, providerId, fresh, providerId, ViaProvider, now);
            await db.SaveChangesAsync(ct);
            return (fresh, true);
        }, ct);
        return new RoomResult(RoomOutcome.Ok, Link: new RoomLinkView(RoomTokens.Link(portalBaseUrl, token).ToString()), Issued: issued);
    }

    // The provider's view of the room. While the appointment is not expired, the room row is created on first read so its
    // id (the hub group, the TURN username) exists before anyone joins.
    public static async Task<ProviderRoomView?> GetAsync(
        AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, Guid providerId, Guid appointmentId, DateTimeOffset now,
        CancellationToken ct)
    {
        var row = await LoadAsync(db, providerId, appointmentId, ct);
        if (row is null)
        {
            return null;
        }
        var evaluation = RoomRules.Evaluate(Facts(row, options), now);
        if (row.RoomId is null && evaluation.State != RoomState.Expired)
        {
            await EnsureRoomAsync(db, appointmentId, providerId, now, ct);
            row = await LoadAsync(db, providerId, appointmentId, ct);
            if (row is null)
            {
                return null;
            }
        }
        return View(row, evaluation, turn, now);
    }

    // patientWaitingNow (the signalling hub's presence, RoomPresence.PatientWaiting): when given, a first admission also needs
    // a patient connected and waiting right now, not only one who joined at some point.
    public static async Task<RoomResult> AdmitAsync(
        AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, Guid providerId, Guid appointmentId, DateTimeOffset now,
        CancellationToken ct, Func<Guid, bool>? patientWaitingNow = null)
    {
        var outcome = await db.InTransactionAsync(async ct =>
        {
            var row = await LoadAsync(db, providerId, appointmentId, ct);
            if (row is null)
            {
                return RoomOutcome.NotFound;
            }
            var room = row.RoomId is { } roomId ? await LockAsync(db, roomId, ct) : null;
            if (room is null)
            {
                return RoomOutcome.NoRoom;
            }
            // The provider admits whoever passed the date-of-birth check, even if the link was blocked since.
            var state = RoomRules.Evaluate(Facts(row, options) with { FailedBirthDateCount = 0 }, now).State;
            if (state != RoomState.Open)
            {
                return RoomOutcome.NotOpen;
            }
            if (room.PatientJoinedAt is null)
            {
                return RoomOutcome.PatientNotWaiting;
            }
            if (room.AdmittedAt is null)
            {
                if (patientWaitingNow is not null && !patientWaitingNow(room.Id))
                {
                    return RoomOutcome.PatientNotWaiting;
                }
                room.AdmittedAt = now;
                AddAudit(db, providerId, AdmittedAction, room.Id.ToString(), now);
                await db.SaveChangesAsync(ct);
            }
            return RoomOutcome.Ok;
        }, ct);
        return outcome == RoomOutcome.Ok
            ? new RoomResult(RoomOutcome.Ok, await GetAsync(db, options, turn, providerId, appointmentId, now, ct))
            : new RoomResult(outcome);
    }

    // Ends the room for good: the link and the cookie stop working for this appointment. Ending twice changes nothing.
    public static async Task<RoomResult> EndAsync(
        AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, Guid providerId, Guid appointmentId, DateTimeOffset now,
        CancellationToken ct)
    {
        var outcome = await db.InTransactionAsync(async ct =>
        {
            var row = await LoadAsync(db, providerId, appointmentId, ct);
            if (row is null)
            {
                return RoomOutcome.NotFound;
            }
            var room = row.RoomId is { } roomId ? await LockAsync(db, roomId, ct) : null;
            if (room is null)
            {
                return RoomOutcome.NoRoom;
            }
            if (room.EndedAt is null)
            {
                room.EndedAt = now;
                AddAudit(db, providerId, EndedAction, $"{room.Id} {ViaProvider}", now);
                await db.SaveChangesAsync(ct);
            }
            return RoomOutcome.Ok;
        }, ct);
        return outcome == RoomOutcome.Ok
            ? new RoomResult(RoomOutcome.Ok, await GetAsync(db, options, turn, providerId, appointmentId, now, ct))
            : new RoomResult(outcome);
    }

    public static async Task<RoomSettingsView?> GetSettingsAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        var offer = await db.Database.SqlQuery<bool>($"""
            SELECT "OfferOwnRoom" AS "Value" FROM "Providers" WHERE "Id" = {providerId}
            """).ToListAsync(ct);
        return offer.Count == 1 ? new RoomSettingsView(offer[0]) : null;
    }

    // Audited room_settings_changed (old and new as codes "on"/"off") when the value changes, in the same transaction.
    public static async Task<RoomSettingsView?> SetSettingsAsync(
        AnamnysDbContext db, Guid providerId, bool offerOwnRoom, DateTimeOffset now, CancellationToken ct)
    {
        var found = await db.InTransactionAsync(async ct =>
        {
            var current = await db.Database.SqlQuery<bool>($"""
                SELECT "OfferOwnRoom" AS "Value" FROM "Providers" WHERE "Id" = {providerId} FOR UPDATE
                """).ToListAsync(ct);
            if (current.Count != 1)
            {
                return false;
            }
            if (current[0] != offerOwnRoom)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE "Providers" SET "OfferOwnRoom" = {offerOwnRoom}, "UpdatedAt" = {now.ToUniversalTime()} WHERE "Id" = {providerId}
                    """, ct);
                db.AuditEntries.Add(new AuditEntry
                {
                    Id = Guid.NewGuid(),
                    ActorId = providerId,
                    Action = SettingsChangedAction,
                    FieldChanged = SettingsField,
                    PreviousValue = SettingCode(current[0]),
                    NewValue = SettingCode(offerOwnRoom),
                    At = now,
                });
                await db.SaveChangesAsync(ct);
            }
            return true;
        }, ct);
        return found ? new RoomSettingsView(offerOwnRoom) : null;
    }

    private static string SettingCode(bool on) => on ? "on" : "off";

    // ---- E-mail --------------------------------------------------------------------------------------------------

    // The room link token for an appointment e-mail, or null when the e-mail carries no room link (room switched off for
    // the server or the provider, not online, no date of birth on record, or expired). The current link is reused; IsNew
    // when none exists or it can no longer be decrypted: then ApplyTokenAsync stores it once the e-mail is sent. Call it
    // inside the caller's transaction: the room row stays locked (FOR UPDATE) until that transaction ends, so a link the
    // provider issues meanwhile waits and is never overwritten by the e-mailed one. The setting is read through to_jsonb
    // so a database without the 2026-11-21 migration simply has no room.
    public static async Task<EmailRoomToken?> EmailTokenAsync(
        AnamnysDbContext db, OwnRoomOptions options, IDataProtectionProvider dataProtection, Appointment appointment, DateTimeOffset now,
        CancellationToken ct)
    {
        if (!options.Enabled || !string.Equals(appointment.Modality, RoomRules.Online, StringComparison.Ordinal))
        {
            return null;
        }
        var offer = await db.Database.SqlQuery<bool?>($"""
            SELECT (to_jsonb(p) ->> 'OfferOwnRoom')::boolean AS "Value" FROM "Providers" p WHERE p."Id" = {appointment.ProviderId}
            """).ToListAsync(ct);
        if (offer is not [true])
        {
            return null;
        }
        var row = await LoadAsync(db, appointment.ProviderId, appointment.Id, ct);
        if (row is null || row.DateOfBirth is null || Unavailable(row, options, now) is not null)
        {
            return null;
        }
        await EnsureRoomAsync(db, appointment.Id, appointment.ProviderId, now, ct);
        var room = await LockByAppointmentAsync(db, appointment.Id, appointment.ProviderId, ct);
        return RoomTokens.TryUnprotect(dataProtection, room?.EntryTokenProtected, room?.EntryTokenHash) is { } current
            ? new EmailRoomToken(current, IsNew: false)
            : new EmailRoomToken(RoomTokens.NewToken(), IsNew: true);
    }

    // Stores a newly issued token on the appointment's room (created when missing): the previous link stops working and the
    // failed-attempt count starts over. Tracked changes plus the audit row; the caller saves inside its transaction.
    public static async Task<Guid> ApplyTokenAsync(
        AnamnysDbContext db, IDataProtectionProvider dataProtection, Guid appointmentId, Guid providerId, string token, Guid? actorId,
        string via, DateTimeOffset now, CancellationToken ct)
    {
        var room = await LockByAppointmentAsync(db, appointmentId, providerId, ct);
        return ApplyToken(db, dataProtection, room, appointmentId, providerId, token, actorId, via, now);
    }

    private static Guid ApplyToken(
        AnamnysDbContext db, IDataProtectionProvider dataProtection, RoomSession? room, Guid appointmentId, Guid providerId, string token,
        Guid? actorId, string via, DateTimeOffset now)
    {
        if (room is null)
        {
            room = new RoomSession { Id = Guid.NewGuid(), AppointmentId = appointmentId, ProviderId = providerId, CreatedAt = now };
            db.RoomSessions.Add(room);
        }
        room.EntryTokenHash = RoomTokens.Hash(token);
        room.EntryTokenProtected = RoomTokens.Protect(dataProtection, token);
        room.TokenIssuedAt = now;
        room.FailedBirthDateCount = 0;
        // A new link may reach another person: whoever enters with it waits to be admitted again. PatientJoinedAt and
        // AdmittedAt therefore describe the current link; StartedAt and RejoinCount keep the call's history.
        room.PatientJoinedAt = null;
        room.AdmittedAt = null;
        AddAudit(db, actorId, LinkIssuedAction, $"{room.Id} {via}", now);
        return room.Id;
    }

    // Creates the appointment's room row when missing; a concurrent creator wins without an error.
    private static Task EnsureRoomAsync(AnamnysDbContext db, Guid appointmentId, Guid providerId, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "RoomSessions" ("Id", "AppointmentId", "ProviderId", "CreatedAt")
            VALUES (gen_random_uuid(), {appointmentId}, {providerId}, {now.ToUniversalTime()})
            ON CONFLICT ("AppointmentId") DO NOTHING
            """, ct);

    private static async Task<RoomSession?> LockByAppointmentAsync(AnamnysDbContext db, Guid appointmentId, Guid providerId, CancellationToken ct) =>
        (await db.RoomSessions.FromSql($"""
            SELECT * FROM "RoomSessions" WHERE "AppointmentId" = {appointmentId} AND "ProviderId" = {providerId} FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();

    // ---- Public link ---------------------------------------------------------------------------------------------

    // pass: the caller's room cookie, if any. Only a pass verified through this very link (PassMatches, room not ended) adds
    // the room id (a reload skips the date-of-birth step) and whether the session's recording consent is still pending.
    public static async Task<PublicRoomResult> ViewAsync(
        AnamnysDbContext db, OwnRoomOptions options, string token, DateTimeOffset now, CancellationToken ct, RoomPass? pass = null)
    {
        var found = await FindByTokenAsync(db, token, ct);
        if (found is null)
        {
            return new PublicRoomResult(PublicRoomOutcome.Gone);
        }
        var (room, row) = found.Value;
        var evaluation = RoomRules.Evaluate(Facts(row, options) with { FailedBirthDateCount = room.FailedBirthDateCount }, now);
        var view = new PublicRoomView(RoomRules.ApiState(evaluation.State), evaluation.OpensAt, row.ProviderName);
        if (pass is not null && room.EndedAt is null && PassMatches(room, pass))
        {
            view = view with
            {
                RoomId = room.Id,
                RecordingConsentPending = await ConsentPendingAsync(db, row, now, ct),
                Returning = room.AdmittedAt is not null ? true : null,
            };
        }
        return new PublicRoomResult(PublicRoomOutcome.Ok, evaluation, View: view);
    }

    // True while a session recording would be refused by the consent gate (LiveRecordings.CheckBeginAsync): no signed consent
    // in force, or a minor's assent missing. The patient page shows a notice that points to the consent e-mail.
    private static async Task<bool> ConsentPendingAsync(AnamnysDbContext db, RoomRow row, DateTimeOffset now, CancellationToken ct)
    {
        var patient = await db.Appointments.AsNoTracking()
            .Where(a => a.Id == row.AppointmentId && a.ProviderId == row.ProviderId)
            .Join(db.Patients.AsNoTracking(), a => new { Id = a.PatientId, a.ProviderId }, p => new { p.Id, p.ProviderId }, (_, p) => p)
            .SingleAsync(ct);
        var consent = await RecordingConsentService.GetEffectiveAsync(db, row.ProviderId, patient.Id, now, ct);
        return !ConsentRules.CanRecordSession(consent, patient, now).Allowed;
    }

    // The date-of-birth check: a match gives the room pass (the handler sets the cookie) and clears the count; a mismatch
    // counts, and the fifth blocks the link until the provider re-issues it.
    public static async Task<PublicRoomResult> VerifyAsync(
        AnamnysDbContext db, OwnRoomOptions options, string token, RoomVerifyRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        var found = await FindByTokenAsync(db, token, ct);
        if (found is null)
        {
            return new PublicRoomResult(PublicRoomOutcome.Gone);
        }
        if (body?.BirthDate is not { } birthDate)
        {
            return new PublicRoomResult(PublicRoomOutcome.BirthDateRequired);
        }
        var roomId = found.Value.Room.Id;
        var hash = RoomTokens.Hash(token);
        return await db.InTransactionAsync(async ct =>
        {
            var room = await LockAsync(db, roomId, ct);
            if (room?.EntryTokenHash is null || !room.EntryTokenHash.SequenceEqual(hash))
            {
                return new PublicRoomResult(PublicRoomOutcome.Gone);
            }
            var row = await LoadAsync(db, room.ProviderId, room.AppointmentId, ct);
            if (row is null)
            {
                return new PublicRoomResult(PublicRoomOutcome.Gone);
            }
            var evaluation = RoomRules.Evaluate(Facts(row, options) with { FailedBirthDateCount = room.FailedBirthDateCount }, now);
            if (evaluation.State == RoomState.Blocked)
            {
                return new PublicRoomResult(PublicRoomOutcome.Blocked, evaluation);
            }
            if (evaluation.State != RoomState.Open)
            {
                return new PublicRoomResult(PublicRoomOutcome.NotOpen, evaluation);
            }
            if (row.DateOfBirth != birthDate)
            {
                room.FailedBirthDateCount++;
                await db.SaveChangesAsync(ct);
                var remaining = RoomRules.MaxFailedBirthDates - room.FailedBirthDateCount;
                return remaining <= 0
                    ? new PublicRoomResult(PublicRoomOutcome.Blocked, new RoomEvaluation(RoomState.Blocked))
                    : new PublicRoomResult(PublicRoomOutcome.BirthDateMismatch, evaluation, remaining);
            }
            if (room.FailedBirthDateCount != 0)
            {
                room.FailedBirthDateCount = 0;
                await db.SaveChangesAsync(ct);
            }
            return new PublicRoomResult(PublicRoomOutcome.Ok, evaluation,
                Pass: new RoomPass(room.Id, room.AppointmentId, RoomRules.ClosesAt(row.EndsAt), RoomTokens.LinkTag(room.EntryTokenHash)));
        }, ct);
    }

    // The ICE servers for a patient holding this room's pass (cookie), while the window is open.
    public static async Task<PublicRoomResult> IceAsync(
        AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, string token, RoomPass? pass, DateTimeOffset now,
        CancellationToken ct)
    {
        var found = await FindByTokenAsync(db, token, ct);
        if (found is null)
        {
            return new PublicRoomResult(PublicRoomOutcome.Gone);
        }
        var (room, row) = found.Value;
        if (pass is null || !PassMatches(room, pass))
        {
            return new PublicRoomResult(PublicRoomOutcome.Unauthorized);
        }
        var evaluation = RoomRules.Evaluate(Facts(row, options), now);
        return evaluation.State == RoomState.Open
            ? new PublicRoomResult(PublicRoomOutcome.Ok, evaluation, Ice: new RoomIceView(turn.Issue(room.Id, now), turn.TransportPolicy))
            : new PublicRoomResult(PublicRoomOutcome.NotOpen, evaluation);
    }

    // The window state for a pass holder (the signalling hub): null (reject) when the room no longer exists, its patient was
    // discarded, the room was ended, or the link the pass was verified with was regenerated (or re-issued after a key
    // loss). A verified pass is not affected by later failed attempts on the same link.
    public static async Task<RoomState?> StateForPassAsync(
        AnamnysDbContext db, OwnRoomOptions options, RoomPass pass, DateTimeOffset now, CancellationToken ct)
    {
        var room = await db.RoomSessions.AsNoTracking().SingleOrDefaultAsync(r => r.Id == pass.RoomId, ct);
        if (room is null || room.EndedAt is not null || !PassMatches(room, pass))
        {
            return null;
        }
        var row = await LoadAsync(db, room.ProviderId, room.AppointmentId, ct);
        return row is null ? null : RoomRules.Evaluate(Facts(row, options), now).State;
    }

    // The pass belongs to this room and was verified with the room's current link.
    public static bool PassMatches(RoomSession room, RoomPass pass) =>
        pass.RoomId == room.Id && pass.AppointmentId == room.AppointmentId && room.EntryTokenHash is { } hash
        && string.Equals(pass.LinkTag, RoomTokens.LinkTag(hash), StringComparison.Ordinal);

    // ---- Helpers -------------------------------------------------------------------------------------------------

    // The window facts with the failed count left at 0: callers that judge the link add the room's count.
    public static RoomFacts Facts(RoomRow row, OwnRoomOptions options) =>
        new(row.StartsAt, row.EndsAt, row.Status, row.Modality, options.Enabled && row.OfferOwnRoom, row.EndedAt, 0);

    public static Task<RoomRow?> LoadAsync(AnamnysDbContext db, Guid providerId, Guid appointmentId, CancellationToken ct) =>
        db.Database.SqlQuery<RoomRow>($"""
            SELECT a."Id" AS "AppointmentId", a."ProviderId", a."StartsAt", a."EndsAt", a."Status", a."Modality",
                   pr."OfferOwnRoom", pr."Name" AS "ProviderName", p."DateOfBirth",
                   r."Id" AS "RoomId", coalesce(r."FailedBirthDateCount", 0) AS "FailedBirthDateCount",
                   r."PatientJoinedAt", r."AdmittedAt", r."EndedAt"
              FROM "Appointments" a
              JOIN "Patients" p ON p."Id" = a."PatientId" AND p."ProviderId" = a."ProviderId" AND p."DiscardedAt" IS NULL
              JOIN "Providers" pr ON pr."Id" = a."ProviderId"
              LEFT JOIN "RoomSessions" r ON r."AppointmentId" = a."Id" AND r."ProviderId" = a."ProviderId"
             WHERE a."Id" = {appointmentId} AND a."ProviderId" = {providerId}
            """).SingleOrDefaultAsync(ct);

    private static RoomOutcome? Unavailable(RoomRow row, OwnRoomOptions options, DateTimeOffset now) =>
        !options.Enabled || !row.OfferOwnRoom ? RoomOutcome.Disabled
        : !string.Equals(row.Modality, RoomRules.Online, StringComparison.Ordinal) ? RoomOutcome.NotOnline
        : RoomRules.Evaluate(Facts(row, options), now).State == RoomState.Expired ? RoomOutcome.Closed
        : null;

    private static ProviderRoomView View(RoomRow row, RoomEvaluation evaluation, TurnCredentials turn, DateTimeOffset now)
    {
        // The provider sees "blocked" when the patient's link is blocked (re-issue it).
        var state = row.FailedBirthDateCount >= RoomRules.MaxFailedBirthDates && evaluation.State != RoomState.Expired
            ? RoomState.Blocked
            : evaluation.State;
        var ice = row.RoomId is { } roomId && evaluation.State != RoomState.Expired ? turn.Issue(roomId, now) : [];
        return new ProviderRoomView(
            row.RoomId,
            RoomRules.ApiState(state),
            evaluation.OpensAt,
            row.PatientJoinedAt is not null && row.AdmittedAt is null && row.EndedAt is null,
            row.PatientJoinedAt,
            row.AdmittedAt,
            row.EndedAt,
            ice,
            turn.TransportPolicy);
    }

    private static async Task<(RoomSession Room, RoomRow Row)?> FindByTokenAsync(AnamnysDbContext db, string token, CancellationToken ct)
    {
        if (!RoomTokens.IsWellFormed(token))
        {
            return null;
        }
        var hash = RoomTokens.Hash(token);
        var room = await db.RoomSessions.AsNoTracking().SingleOrDefaultAsync(r => r.EntryTokenHash == hash, ct);
        if (room is null)
        {
            return null;
        }
        var row = await LoadAsync(db, room.ProviderId, room.AppointmentId, ct);
        return row is null ? null : (room, row);
    }

    private static async Task<RoomSession?> LockAsync(AnamnysDbContext db, Guid roomId, CancellationToken ct) =>
        (await db.RoomSessions.FromSql($"""
            SELECT * FROM "RoomSessions" WHERE "Id" = {roomId} FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();

    private static void AddAudit(AnamnysDbContext db, Guid? actorId, string action, string value, DateTimeOffset now) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.NewGuid(),
            ActorId = actorId,
            Action = action,
            FieldChanged = AuditField,
            NewValue = value,
            At = now,
        });
}
