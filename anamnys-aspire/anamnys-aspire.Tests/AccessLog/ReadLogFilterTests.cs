using System.Security.Claims;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.Auth;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Anamnys.Tests.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §4, §9: the filter records a read after a 2xx for a signed-in provider,
// never otherwise, and a failing write never changes the response. Pure: the writer and the authentication are fakes.
public class ReadLogFilterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 14, 7, 0, TimeSpan.Zero);
    private static readonly Guid Provider = Guid.NewGuid();
    private static readonly Guid Patient = Guid.NewGuid();

    [Fact]
    public async Task Success_WithPatientRoute_WritesOneRead()
    {
        // Arrange
        var scene = Scene.SignedIn();
        var http = scene.Request("note", patientRoute: Patient);

        // Act
        var answer = Results.Ok(new { id = 1 });
        var result = await scene.InvokeAsync(http, answer);

        // Assert
        result.Should().BeSameAs(answer);
        scene.Writer.Reads.Should().ContainSingle().Which.Should().Be(new AccessRead(Provider, Patient, "note", null, Now));
    }

    [Fact]
    public async Task ReadOf_OverridesTheRoute_AndCarriesTheResourceId()
    {
        // Arrange
        var scene = Scene.SignedIn();
        var http = scene.Request("note");
        var note = Guid.NewGuid();

        // Act
        await scene.InvokeAsync(http, Results.Ok(), before: h => h.ReadOf(Patient, note));

        // Assert
        scene.Writer.Reads.Should().ContainSingle().Which.Should().Be(new AccessRead(Provider, Patient, "note", note, Now));
    }

    [Fact]
    public async Task PlainValueAndFileResults_CountAsSuccess()
    {
        // Arrange
        var scene = Scene.SignedIn();

        // Act
        await scene.InvokeAsync(scene.Request("record", patientRoute: Patient), new { name = "x" });
        await scene.InvokeAsync(scene.Request("dossier", patientRoute: Patient), Results.Bytes([1, 2], "application/pdf"));

        // Assert
        scene.Writer.Reads.Select(r => r.Resource).Should().Equal("record", "dossier");
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(500)]
    public async Task NonSuccess_WritesNothing(int status)
    {
        // Arrange
        var scene = Scene.SignedIn();
        var http = scene.Request("note", patientRoute: Patient);

        // Act
        await scene.InvokeAsync(http, Results.StatusCode(status));

        // Assert
        scene.Writer.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task NotFoundResult_WritesNothing()
    {
        // Arrange
        var scene = Scene.SignedIn();

        // Act
        await scene.InvokeAsync(scene.Request("note", patientRoute: Patient), Results.NotFound());

        // Assert
        scene.Writer.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task Anonymous_OrPatientSession_WritesNothing()
    {
        // Arrange
        var anonymous = new Scene(null, AuthSchemes.ProviderCookie);
        var patientSession = new Scene(Principal(Guid.NewGuid()), AuthSchemes.PatientCookie);

        // Act
        await anonymous.InvokeAsync(anonymous.Request("note", patientRoute: Patient), Results.Ok());
        await patientSession.InvokeAsync(patientSession.Request("note", patientRoute: Patient), Results.Ok());

        // Assert
        anonymous.Writer.Reads.Should().BeEmpty();
        patientSession.Writer.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task RouteWithoutLogsRead_WritesNothing()
    {
        // Arrange
        var scene = Scene.SignedIn();
        var http = scene.Request(null, patientRoute: Patient);

        // Act
        await scene.InvokeAsync(http, Results.Ok());

        // Assert
        scene.Writer.Reads.Should().BeEmpty();
        scene.Logs.Should().BeEmpty();
    }

    [Fact]
    public async Task WriterThrowing_LeavesTheResultUnchanged_AndLogsKindAndExceptionTypeOnly()
    {
        // Arrange
        var scene = Scene.SignedIn(writerThrows: true);
        var http = scene.Request("transcript", patientRoute: Patient);
        var answer = Results.Ok(new { text = "conteúdo" });

        // Act
        var result = await scene.InvokeAsync(http, answer);

        // Assert
        result.Should().BeSameAs(answer);
        var log = scene.Logs.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Error);
        log.EventId.Should().Be(ReadLogFilter.WriteFailed);
        log.Message.Should().Be("Access log write failed: transcript InvalidOperationException");
        log.Message.Should().NotContain(Patient.ToString()).And.NotContain("segredo");
    }

    [Fact]
    public async Task LogsReadRoute_WithoutAKnownPatient_LogsAWarningWithTheRoute()
    {
        // Arrange
        var scene = Scene.SignedIn();
        var http = scene.Request("note");

        // Act
        await scene.InvokeAsync(http, Results.Ok());

        // Assert
        scene.Writer.Reads.Should().BeEmpty();
        var log = scene.Logs.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.EventId.Should().Be(ReadLogFilter.PatientUnknown);
        log.Message.Should().Be("Access log: no patient known for /api/phi/test/{noteId}");
    }

    [Fact]
    public async Task DeferredReadOf_OnANonSuccess_ResolvesNothing()
    {
        // Arrange: no database is registered, so any resolution would fail and be logged.
        var scene = Scene.SignedIn();
        var http = scene.Request("quotes");

        // Act
        await scene.InvokeAsync(http, Results.NotFound(), before: h => h.ReadOf(ReadSubject.Note, Guid.NewGuid()));

        // Assert
        scene.Writer.Reads.Should().BeEmpty();
        scene.Logs.Should().BeEmpty();
    }

    [Fact]
    public async Task HandlerThrowing_PropagatesAndWritesNothing()
    {
        // Arrange
        var scene = Scene.SignedIn();
        var http = scene.Request("note", patientRoute: Patient);
        var context = new DefaultEndpointFilterInvocationContext(http);

        // Act
        var act = async () => await ReadLogFilter.InvokeAsync(context, _ => throw new InvalidOperationException("boom"));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        scene.Writer.Reads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("diary")]
    [InlineData("")]
    public void LogsRead_UnknownKind_Throws(string kind)
    {
        // Arrange
        var builder = new FakeConventionBuilder();

        // Act
        var act = () => builder.LogsRead(kind);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void NoReadLog_UnknownReason_Throws_AndKnownReasonAddsMetadata()
    {
        // Arrange
        var builder = new FakeConventionBuilder();

        // Act
        var act = () => builder.NoReadLog("because");
        builder.NoReadLog("access_log");

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>();
        builder.Metadata.Should().ContainSingle().Which.Should().Be(new NoReadLogMetadata("access_log"));
    }

    [Theory]
    [InlineData("2026-12-06T14:07:00Z", "2026-12-06T14:00:00Z")]
    [InlineData("2026-12-06T14:15:00Z", "2026-12-06T14:15:00Z")]
    [InlineData("2026-12-06T14:29:59.999Z", "2026-12-06T14:15:00Z")]
    [InlineData("2026-12-06T11:44:00-03:00", "2026-12-06T14:30:00Z")]
    public void WindowStart_TruncatesToFifteenMinutesInUtc(string at, string expected)
    {
        // Act
        var window = AccessLogWriter.WindowStart(DateTimeOffset.Parse(at));

        // Assert
        window.Should().Be(DateTimeOffset.Parse(expected));
        window.Offset.Should().Be(TimeSpan.Zero);
    }

    private static ClaimsPrincipal Principal(Guid localId) =>
        new(new ClaimsIdentity([new Claim(AnamnysClaims.LocalId, localId.ToString())], "test"));

    private sealed record LogLine(LogLevel Level, EventId EventId, string Message);

    private sealed class Scene
    {
        private readonly IServiceProvider _services;

        public Scene(ClaimsPrincipal? principal, string scheme, bool writerThrows = false)
        {
            Writer = new FakeWriter(writerThrows);
            _services = new ServiceCollection()
                .AddSingleton<IAccessLogWriter>(Writer)
                .AddSingleton<TimeProvider>(new FakeTimeProvider(Now))
                .AddSingleton<IAuthenticationService>(new FakeAuthentication(principal, scheme))
                .AddSingleton<ILoggerFactory>(new CapturingLoggerFactory(Logs))
                .BuildServiceProvider();
        }

        public static Scene SignedIn(bool writerThrows = false) => new(Principal(Provider), AuthSchemes.ProviderCookie, writerThrows);

        public FakeWriter Writer { get; }
        public List<LogLine> Logs { get; } = [];

        public HttpContext Request(string? resource, Guid? patientRoute = null)
        {
            var http = new DefaultHttpContext { RequestServices = _services };
            var metadata = resource is null ? new EndpointMetadataCollection() : new EndpointMetadataCollection(new LogsReadMetadata(resource));
            var pattern = patientRoute is null ? "/api/phi/test/{noteId}" : "/api/phi/test/{patientId}";
            http.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), 0, metadata, "test"));
            if (patientRoute is { } patient)
            {
                http.Request.RouteValues[ReadLogFilter.PatientRouteValue] = patient.ToString();
            }
            return http;
        }

        public async Task<object?> InvokeAsync(HttpContext http, object? answer, Action<HttpContext>? before = null)
        {
            var context = new DefaultEndpointFilterInvocationContext(http);
            return await ReadLogFilter.InvokeAsync(context, c =>
            {
                before?.Invoke(c.HttpContext);
                return ValueTask.FromResult(answer);
            });
        }
    }

    private sealed class FakeWriter(bool throws) : IAccessLogWriter
    {
        public List<AccessRead> Reads { get; } = [];

        public Task WriteAsync(AccessRead read, CancellationToken ct)
        {
            if (throws)
            {
                throw new InvalidOperationException("segredo " + read.PatientId);
            }
            Reads.Add(read);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAuthentication(ClaimsPrincipal? principal, string scheme) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? requested) =>
            Task.FromResult(principal is not null && requested == scheme
                ? AuthenticateResult.Success(new AuthenticationTicket(principal, scheme))
                : AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? s, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? s, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? s, ClaimsPrincipal p, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? s, AuthenticationProperties? properties) => Task.CompletedTask;
    }

    private sealed class CapturingLoggerFactory(List<LogLine> lines) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(lines);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
    }

    private sealed class CapturingLogger(List<LogLine> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(new LogLine(logLevel, eventId, formatter(state, exception)));
    }

    private sealed class FakeConventionBuilder : Microsoft.AspNetCore.Builder.IEndpointConventionBuilder
    {
        public List<object> Metadata { get; } = [];

        public void Add(Action<Microsoft.AspNetCore.Builder.EndpointBuilder> convention)
        {
            var builder = new RouteEndpointBuilder(_ => Task.CompletedTask, RoutePatternFactory.Parse("/x"), 0);
            convention(builder);
            Metadata.AddRange(builder.Metadata);
        }
    }
}
