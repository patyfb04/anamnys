using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Anamnys.Server.Auth;
using Anamnys.Server.Data;
using Anamnys.Server.LiveSession;
using Anamnys.Server.OwnRoom;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Anamnys.Tests.OwnRoom;

// The room hub on a real Kestrel host in this process, over the scene's scratch database (the dev database the running app
// reaches may not have the own-room migration). The hub, the room-pass scheme, the presence and the signals are the
// server's own registrations (AddOwnRoomSignalling, MapRoomHub); only the provider cookie is replaced by a test scheme
// that reads the provider id from a header, under the same scheme name, so the hub's [Authorize] is unchanged.
internal sealed class RoomHubHost(WebApplication app, Uri baseAddress, FakeTimeProvider clock) : IAsyncDisposable
{
    public const string ProviderHeader = "X-Test-Provider";

    public Uri BaseAddress { get; } = baseAddress;
    public FakeTimeProvider Clock { get; } = clock;
    public RoomSignals Signals => app.Services.GetRequiredService<RoomSignals>();
    public RecordingBuffers Buffers => app.Services.GetRequiredService<RecordingBuffers>();
    public IEnumerable<ISessionRecordingListener> RecordingListeners => app.Services.GetServices<ISessionRecordingListener>();

    public static async Task<RoomHubHost> StartAsync(RoomScene scene, DateTimeOffset now, CancellationToken ct)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var clock = new FakeTimeProvider(now);
        builder.Services.AddSignalR();
        builder.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, TestProviderHandler>(AuthSchemes.ProviderCookie, null);
        builder.Services.AddAuthorization();
        builder.Services.AddOwnRoomSignalling();
        builder.Services.AddScoped(_ => scene.CreateDbContext());
        builder.Services.AddSingleton(RoomScene.Options);
        builder.Services.AddSingleton(RoomScene.Turn);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton(scene.DataProtection);
        builder.Services.AddSingleton(new RecordingBuffers(clock));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRoomHub();
        await app.StartAsync(ct);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RoomHubHost(app, new Uri(address), clock);
    }

    public Task<RoomClient> ProviderAsync(Guid providerId, CancellationToken ct) =>
        RoomClient.ConnectAsync(new Uri(BaseAddress, "/hubs/room"), o => o.Headers[ProviderHeader] = providerId.ToString(), ct);

    public Task<RoomClient> PatientAsync(string? roomCookie, CancellationToken ct) =>
        RoomClient.ConnectAsync(new Uri(BaseAddress, "/hubs/room?role=patient"), o =>
        {
            if (roomCookie is not null)
            {
                o.Headers["Cookie"] = $"{RoomCookie.Name}={roomCookie}";
            }
        }, ct);

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }

    private sealed class TestProviderHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers[ProviderHeader], out var providerId))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var identity = new ClaimsIdentity([new Claim(AnamnysClaims.LocalId, providerId.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

// A SignalR client that records every server event (name and its argument as JSON text) in arrival order.
internal sealed class RoomClient : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly List<(string Name, string? Arg)> _events = [];
    private readonly Lock _lock = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private RoomClient(HubConnection connection)
    {
        Connection = connection;
        foreach (var name in new[] { "PatientWaiting", "Admitted", "Replaced" })
        {
            connection.On(name, () => Add(name, null));
        }
        foreach (var name in new[] { "PeerJoined", "PeerLeft", "Ended", "Answer" })
        {
            connection.On<string>(name, arg => Add(name, arg));
        }
        // The offer's argument is its SDP; the restart flag is recorded as the "OfferRestart" event right after it.
        connection.On<string, bool>("Offer", (sdp, restart) =>
        {
            Add("Offer", sdp);
            Add("OfferRestart", restart ? "true" : "false");
        });
        connection.On<bool, bool>("VideoPaused", (paused, automatic) => Add("VideoPaused", $"{(paused ? "true" : "false")},{(automatic ? "true" : "false")}"));
        connection.On<bool>("MovedToExternal", arg => Add("MovedToExternal", arg ? "true" : "false"));
        connection.On<JsonElement>("IceCandidate", arg => Add("IceCandidate", arg.GetRawText()));
        connection.On<bool>("Recording", arg => Add("Recording", arg ? "true" : "false"));
        connection.Closed += _ =>
        {
            Closed.TrySetResult();
            return Task.CompletedTask;
        };
    }

    public HubConnection Connection { get; }
    public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task<RoomClient> ConnectAsync(
        Uri url, Action<Microsoft.AspNetCore.Http.Connections.Client.HttpConnectionOptions> configure, CancellationToken ct)
    {
        var client = new RoomClient(new HubConnectionBuilder().WithUrl(url, configure).Build());
        await client.Connection.StartAsync(ct);
        return client;
    }

    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_lock)
            {
                return [.. _events.Select(e => e.Name)];
            }
        }
    }

    public IReadOnlyList<(string Name, string? Arg)> Events
    {
        get
        {
            lock (_lock)
            {
                return [.. _events];
            }
        }
    }

    public async Task<string> AckAsync(string method, CancellationToken ct, params object?[] args) =>
        (await Connection.InvokeCoreAsync<JsonElement>(method, args, ct)).GetProperty("status").GetString()!;

    // The argument of the n-th event with this name (1-based), waiting for it to arrive.
    public async Task<string?> WaitAsync(string name, CancellationToken ct, int occurrence = 1)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                var found = _events.Where(e => e.Name == name).ToList();
                if (found.Count >= occurrence)
                {
                    return found[occurrence - 1].Arg;
                }
                changed = _changed.Task;
            }
            await changed.WaitAsync(timeout.Token);
        }
    }

    // The server disconnects after a grace on its TimeProvider: the fake clock is moved on until the connection closes.
    public async Task WaitClosedAsync(FakeTimeProvider clock, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        while (!Closed.Task.IsCompleted)
        {
            timeout.Token.ThrowIfCancellationRequested();
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(Closed.Task, Task.Delay(50, timeout.Token));
        }
    }

    // A connection the server aborts at once (a credential for the wrong role), with no grace.
    public async Task WaitClosedAsync(CancellationToken ct) => await Closed.Task.WaitAsync(Timeout, ct);

    private void Add(string name, string? arg)
    {
        TaskCompletionSource changed;
        lock (_lock)
        {
            _events.Add((name, arg));
            changed = _changed;
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        changed.TrySetResult();
    }

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}
