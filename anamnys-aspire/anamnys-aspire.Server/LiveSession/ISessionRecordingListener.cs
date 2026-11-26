namespace Anamnys.Server.LiveSession;

// Told when a session recording of an appointment opens or closes (begin or resume, finalise, sweep), so another feature
// can follow it from the server side. The own room uses it for the patient's "Gravando para transcrição" badge
// (design/specs/2026-11-21-own-room-call-design.md §1). Ids only. A listener must not throw.
public interface ISessionRecordingListener
{
    Task RecordingChangedAsync(Guid providerId, Guid appointmentId, CancellationToken ct);
}

public static class SessionRecordingListeners
{
    // Tells every listener, each on its own: one that throws anyway is logged (ids and the exception type only, never the
    // message) and the others still run, so a sweep still writes every destruction row and a hub call still answers ok.
    public static async Task NotifyAsync(
        IEnumerable<ISessionRecordingListener>? listeners, Guid providerId, Guid appointmentId, ILogger logger, CancellationToken ct)
    {
        foreach (var listener in listeners ?? [])
        {
            try
            {
                await listener.RecordingChangedAsync(providerId, appointmentId, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning("Recording listener failed for appointment {AppointmentId}: {ExceptionType}", appointmentId, e.GetType().Name);
            }
        }
    }
}
