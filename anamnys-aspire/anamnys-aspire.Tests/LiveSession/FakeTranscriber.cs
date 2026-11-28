using Anamnys.Server.LiveSession;

namespace Anamnys.Tests.LiveSession;

// A text-only answer has no segments (no mark can be resolved); WithSegments answers with them.
internal sealed class FakeTranscriber(Func<float[], string> transcribe) : ITranscriber
{
    private Func<float[], TranscriptionResult>? _result;

    public int Calls { get; private set; }

    public static FakeTranscriber WithSegments(Func<float[], TranscriptionResult> transcribe) =>
        new(_ => throw new InvalidOperationException("unused")) { _result = transcribe };

    public Task<TranscriptionResult> TranscribeAsync(float[] samples, string language, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(_result?.Invoke(samples) ?? new TranscriptionResult(transcribe(samples), []));
    }
}
