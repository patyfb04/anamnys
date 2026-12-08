namespace Anamnys.Server.SpeechMarkers;

// design/specs/2026-12-04-speech-markers-design.md §3 and §5 (SpeechMarkers_Kind_ck).
public static class SpeechMarkerKinds
{
    public const string PatientSpeechShare = "patient_speech_share";
    public const string LongPauseCount = "long_pause_count";
    public const string LongPauseSeconds = "long_pause_seconds";
    public const string SpeechRateWpm = "speech_rate_wpm";
    public const string SpeechRateVariation = "speech_rate_variation";

    public static readonly IReadOnlyList<string> All = [PatientSpeechShare, LongPauseCount, LongPauseSeconds, SpeechRateWpm, SpeechRateVariation];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind);

    // Compared only with rows of the same pause threshold.
    public static bool IsPause(string kind) => kind is LongPauseCount or LongPauseSeconds;

    // A whole-session rate (attribution none) is compared only with whole-session rates, a patient rate only with patient rates.
    public static bool IsRate(string kind) => kind is SpeechRateWpm or SpeechRateVariation;
}

// SpeechMarkers_Attribution_ck. Diarization is reserved for F-47b.
public static class SpeechAttribution
{
    public const string Channels = "channels";
    public const string Diarization = "diarization";
    public const string None = "none";
}

// The baseline groups sessions by place (SpeechMarkers_Place_ck): in person with in person, online with online.
public static class SpeechPlaces
{
    public const string InPerson = "in_person";
    public const string Online = "online";

    public static string Of(string recordingSource) =>
        recordingSource == LiveSession.RecordingSources.InPerson ? InPerson : Online;
}

// The browser's activity timeline (spec §4): one byte per 100 ms slot of recorded audio, bit 0 the provider (microphone), bit 1
// the patient (call). The server sets Covered on every slot it received, so a hole (a stretch recorded with a one-microphone
// source after a switch) reads as uncovered. At most 4 hours of slots per recording.
public static class ActivitySlots
{
    public const int SlotMs = 100;
    public const byte Provider = 0x01;
    public const byte Patient = 0x02;
    public const byte Covered = 0x80;
    public const int MaxSlots = 4 * 60 * 60 * 1000 / SlotMs;
}

// Hub answer to SendActivity. Status: accepted | gap | too_long | forbidden | buffer_expired.
public sealed record ActivityAck(string Status);

public sealed record SpeechBaseline(decimal Mean, int Count);

// One measure of a note with its baseline (null below three earlier sessions).
public sealed record NoteSpeechMarker(string Kind, decimal Value, string Attribution, int ThresholdSeconds, SpeechBaseline? Baseline);

// Reason (only when Items is empty): dictation (never measured), too_short (less than five minutes of speech), none (not a live
// session recording, a recording from before the measures existed, or the measures failed).
public sealed record NoteSpeechMarkers(IReadOnlyList<NoteSpeechMarker> Items, string? Reason);

public sealed record SpeechSeriesPoint(Guid NoteId, DateTimeOffset MeasuredAt, decimal Value, string Place, string Attribution);

public sealed record SpeechSeries(IReadOnlyList<SpeechSeriesPoint> Items);

public sealed record SpeechSettingsDto(int PauseSeconds);

public sealed record SpeechSettingsRequest(int? PauseSeconds);

// The case analysis section "Marcadores de fala" (spec §6): per kind, the last value, its baseline and the direction against it
// (up | down | same within ±10 %; null without a baseline). Numbers only, no generated text.
public sealed record CaseSpeechMarker(
    string Kind, Guid NoteId, DateTimeOffset MeasuredAt, decimal Value, string Place, string Attribution, int ThresholdSeconds,
    SpeechBaseline? Baseline, string? Direction);
