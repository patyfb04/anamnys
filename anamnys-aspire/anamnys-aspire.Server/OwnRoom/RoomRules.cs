using Anamnys.Server.Appointments;

namespace Anamnys.Server.OwnRoom;

public enum RoomState { NotYetOpen, Open, Expired, Blocked }

// OpensAt is set for NotYetOpen only.
public sealed record RoomEvaluation(RoomState State, DateTimeOffset? OpensAt = null);

// What the window rule reads about one appointment and its room.
public sealed record RoomFacts(
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Status,
    string Modality,
    bool OfferOwnRoom,
    DateTimeOffset? EndedAt,
    int FailedBirthDateCount);

// The room's window rule (design/specs/2026-11-21-own-room-call-design.md §3). Pure: no database.
public static class RoomRules
{
    public const string Online = "online";
    public const int MaxFailedBirthDates = 5;
    public static readonly TimeSpan OpensBefore = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan ClosesAfter = TimeSpan.FromMinutes(30);

    public static DateTimeOffset OpensAt(DateTimeOffset startsAt) => startsAt - OpensBefore;

    public static DateTimeOffset ClosesAt(DateTimeOffset endsAt) => endsAt + ClosesAfter;

    // Expired: the provider does not offer the room, the appointment is not online, it was cancelled or is over (attended or
    // no-show), the room was ended, or the window closed. Blocked: 5 wrong dates of birth (until the link is re-issued).
    // NotYetOpen: before StartsAt - 15 min. Open: inside the window, both ends included.
    public static RoomEvaluation Evaluate(RoomFacts facts, DateTimeOffset now)
    {
        if (!facts.OfferOwnRoom || !string.Equals(facts.Modality, Online, StringComparison.Ordinal) || IsClosed(facts.Status)
            || facts.EndedAt is not null || now > ClosesAt(facts.EndsAt))
        {
            return new RoomEvaluation(RoomState.Expired);
        }
        if (facts.FailedBirthDateCount >= MaxFailedBirthDates)
        {
            return new RoomEvaluation(RoomState.Blocked);
        }
        var opensAt = OpensAt(facts.StartsAt);
        return now < opensAt ? new RoomEvaluation(RoomState.NotYetOpen, opensAt) : new RoomEvaluation(RoomState.Open);
    }

    public static bool IsClosed(string status) =>
        status is AppointmentStatus.Cancelled or AppointmentStatus.Attended or AppointmentStatus.NoShow;

    // The API's state: not_yet_open | open | expired | blocked.
    public static string ApiState(RoomState state) => state switch
    {
        RoomState.NotYetOpen => "not_yet_open",
        RoomState.Open => "open",
        RoomState.Blocked => "blocked",
        _ => "expired",
    };
}
