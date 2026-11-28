using System.Text.Json.Serialization;

namespace Anamnys.Server.OwnRoom;

// design/specs/2026-11-21-own-room-call-design.md §3. States: not_yet_open | open | expired | blocked (RoomRules.ApiState).

// POST /api/phi/appointments/{id}/room/link: the patient's current link (the same one the e-mails carry). Regenerate:
// always a new link, the old one stops working (also unblocks a link blocked after 5 wrong dates of birth).
public sealed record RoomLinkRequest(bool? Regenerate);

public sealed record RoomLinkView(string Url);

// GET /api/phi/appointments/{id}/room (and the answer of admit and end). RoomId is null while no room exists (an
// expired appointment never gets one). OpensAt is set while not_yet_open. IceServers is empty once expired.
// IceTransportPolicy: "all", or "relay" with OwnRoom:ForceRelay (development).
public sealed record ProviderRoomView(
    Guid? RoomId,
    string State,
    DateTimeOffset? OpensAt,
    bool PatientWaiting,
    DateTimeOffset? PatientJoinedAt,
    DateTimeOffset? AdmittedAt,
    DateTimeOffset? EndedAt,
    IceServer[] IceServers,
    string IceTransportPolicy);

public sealed record RoomSettingsView(bool OfferOwnRoom);

public sealed record RoomSettingsRequest(bool? OfferOwnRoom);

// GET /api/public/room/{token}: nothing about the patient before the date of birth is verified. With this link's room
// cookie (a verified pass, room not ended) it also carries roomId (a reload skips the date-of-birth step) and
// recordingConsentPending; without one both are absent from the JSON, not null. Returning is true only on top of that when
// the room's patient was already admitted (fast rejoin); otherwise it is absent too.
public sealed record PublicRoomView(string State, DateTimeOffset? OpensAt, string ProviderName)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RoomId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RecordingConsentPending { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Returning { get; init; }
}

public sealed record RoomVerifyRequest(DateOnly? BirthDate);

public sealed record RoomVerifiedView(Guid RoomId);

public sealed record RoomIceView(IceServer[] IceServers, string IceTransportPolicy);
