using System.Security.Claims;
using System.Threading.RateLimiting;
using Anamnys.Server;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.Appointments;
using Anamnys.Server.Appointments.Series;
using Anamnys.Server.Availability;
using Anamnys.Server.Auth;
using Anamnys.Server.Backup;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.DocumentFacts;
using Anamnys.Server.DocumentReading;
using Anamnys.Server.Documents;
using Anamnys.Server.Dossiers;
using Anamnys.Server.Exports;
using Anamnys.Server.Integrity;
using Anamnys.Server.Intakes;
using Anamnys.Server.ExternalDocuments;
using Anamnys.Server.Excerpts;
using Anamnys.Server.Email;
using Anamnys.Server.LiveSession;
using Anamnys.Server.NoteStructuring;
using Anamnys.Server.Notes;
using Anamnys.Server.Notifications;
using Anamnys.Server.OwnRoom;
using Anamnys.Server.Patients;
using Anamnys.Server.PatientPortal;
using Anamnys.Server.Profile;
using Anamnys.Server.Pseudonymization;
using Anamnys.Server.RecordingConsents;
using Anamnys.Server.Retention;
using Anamnys.Server.Tiss;
using Anamnys.Server.Analysis;
using Anamnys.Server.Attendance;
using Anamnys.Server.Medications;
using Anamnys.Server.Scales;
using Anamnys.Server.Sharing;
using Anamnys.Server.Storage;
using Anamnys.Server.Themes;
using Microsoft.AspNetCore.Authentication;

var builder = WebApplication.CreateBuilder(args);

// Add service defaults & Aspire client integrations.
builder.AddServiceDefaults();
builder.AddRedisClientBuilder("cache")
    .WithOutputCache();

builder.AddNpgsqlDbContext<AnamnysDbContext>("anamnysdb");
builder.AddNoteStorage();
// QuestPDF Community license: free below US$ 1M annual revenue.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
builder.Services.AddHostedService<DatabaseInitializer>();
builder.AddLiveSession();
builder.AddNoteStructuring();
// F-27: third-party pseudonymisation before any transcript is written (shares the structuring model and LlmGate).
builder.AddPseudonymization();
builder.AddAccountExport();
builder.AddExternalDocuments();
builder.AddDocumentReading();
builder.AddDocumentFacts();
// F-45: TSA options (required outside Development), the timestamp authority and the retroactive sealing at startup.
builder.AddIntegrity();
// F-44: the patient dossier worker and its restart handling and daily sweep.
builder.AddPatientDossier();
// H2-1: the own room's options and TURN credentials; outside Development an enabled room needs a TURN secret and a
// turns: URL, or the server does not start.
builder.AddOwnRoom();

builder.AddAnamnysAuthentication();
builder.AddEmail();
// F-46: Backup:Enabled (off by default) turns on the freshness monitor; AlertEmail receives the alerts.
var backupOptions = builder.Configuration.GetSection(BackupOptions.Section).Get<BackupOptions>() ?? new BackupOptions();
builder.Services.AddSingleton(backupOptions);
// F-50: Billing:Enabled (off by default: every key, nothing charged); switching it on requires Billing:EnabledAt, the start
// of the launch trial.
var billingOptions = builder.Configuration.GetSection(BillingOptions.Section).Get<BillingOptions>() ?? new BillingOptions();
if (billingOptions is { Enabled: true, EnabledAt: null })
{
    throw new InvalidOperationException("Billing:EnabledAt is required when Billing:Enabled is true.");
}
builder.Services.AddSingleton(billingOptions);

builder.Services.AddSingleton(TimeProvider.System);
// S-2: provider reads of patient data (design/specs/2026-12-06-phi-read-logging-design.md §4).
builder.Services.AddScoped<IAccessLogWriter, AccessLogWriter>();
if (builder.Configuration.GetValue("Notifications:WorkerEnabled", true))
{
    builder.Services.AddHostedService<AppointmentNotificationWorker>();
    // The daily retention run creates bell notifications too (design/specs/2026-10-28-retention-panel-design.md §3).
    builder.Services.AddHostedService<RetentionJob>();
    // The nightly timestamp and chain check (design/specs/2026-11-03-integrity-chain-design.md §7).
    builder.Services.AddHostedService<IntegrityJob>();
    // The 15-minute backup freshness check (design/specs/2026-11-05-backup-restore-design.md §2.4); does nothing unless Backup:Enabled.
    builder.Services.AddHostedService<BackupMonitorJob>();
    // The daily extension of recurring appointments (design/specs/2026-11-09-appointment-series-design.md §3).
    builder.Services.AddHostedService<SeriesExtensionJob>();
    // F-28: the daily transcript purge at a fixed hour in the practice zone (design/specs/2026-11-19-transcript-source-design.md §3).
    builder.Services.AddHostedService<TranscriptPurgeJob>();
    // F-21: the daily insurer authorization alerts (design/specs/2026-12-02-insurer-authorizations-design.md §3).
    builder.Services.AddHostedService<Anamnys.Server.Tiss.AuthorizationAlertJob>();
}

// Public routes (/api/public/...) are anonymous: 30 requests per minute per client IP.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(ConfirmationEndpoints.RateLimitPolicy, http =>
        RateLimitPartition.GetFixedWindowLimiter(
            ShareNetwork.PartitionKey(http.Connection.RemoteIpAddress),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    o.AddShareRateLimits();
});
builder.Services.AddSingleton(new ShareAttemptLimiter());

// Add services to the container.
builder.Services.AddExceptionHandler<DiscardedPatientExceptionHandler>();
builder.Services.AddProblemDetails();

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Appointment e-mails carry a link into the patient portal: with a sender configured the
// base URL is required (design/specs/2026-10-07-appointment-notifications-design.md §4).
if (app.Services.GetService<IEmailSender>() is not null
    && string.IsNullOrWhiteSpace(app.Configuration["PatientPortal:BaseUrl"]))
{
    throw new InvalidOperationException(
        "PatientPortal:BaseUrl must be set when an e-mail sender is configured (Email:Provider).");
}

// Share links are handed to providers built from this value, never from a request's Host header.
ShareNetwork.RequirePortalUrl(app.Environment.IsDevelopment(), app.Configuration["PatientPortal:BaseUrl"]);
await ShareSecrets.WarmAsync();

// Fails closed outside Development if either dev-only Keycloak service-account
// client (anamnys-test-provider, anamnys-test-owner) still exists in its realm.
// Those clients carry a literal, publicly-known secret because the real BFF
// clients disable the password grant — fine for local development, and a PHI
// exposure everywhere else. Mirrors the fail-closed philosophy of the
// DataProtection certificate gate in AuthenticationSetup: if the check itself
// cannot run outside Development, that is also a startup failure, not a pass.
using (var gateTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
{
    await DevOnlyTestClientGuard.EnsureNoDevOnlyTestClientsExistAsync(
        app.Environment.IsDevelopment(),
        app.Configuration["KEYCLOAK_ADMIN_USERNAME"],
        app.Configuration["KEYCLOAK_ADMIN_PASSWORD"],
        app.Configuration["KEYCLOAK_ADMIN_BASE_ADDRESS"],
        gateTimeout.Token);
}

// Configure the HTTP request pipeline.
app.UseForwardedClientAddress();
app.UseExceptionHandler();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    var schemeProvider = app.Services.GetRequiredService<IAuthenticationSchemeProvider>();
    var registeredSchemes = (await schemeProvider.GetAllSchemesAsync())
        .Select(scheme => scheme.Name)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();
    app.Logger.LogInformation(
        "Registered authentication schemes ({Count}): {Schemes}",
        registeredSchemes.Length,
        string.Join(", ", registeredSchemes));
}

app.UseOutputCache();

// The /api/phi group (PhiApi.cs): every PHI endpoint, the provider/patient cookie schemes and the read log.
app.MapPhiApi();
app.MapPublicShareEndpoints();
app.MapPublicConsentEndpoints();
app.MapPublicRoomEndpoints();

// Owners-realm registration is open: an owners cookie proves identity, a staff role
// in the token proves access. Missing role = 403; another realm's cookie stays 401
// because the scheme list is unchanged.
var admin = app.MapGroup("/api/admin")
    .RequireAuthorization(policy => policy
        .AddAuthenticationSchemes(AuthSchemes.OwnerCookie)
        .RequireAuthenticatedUser()
        .RequireClaim("roles", StaffRoles.All));

admin.MapGet("probe", (ClaimsPrincipal principal) => Results.Ok(new { localId = principal.LocalIdOrNull() }));
admin.MapThemeAdminEndpoints();

app.MapAuthEndpoints();
app.MapLiveSessionHubs();
// H2-1: the own room's signalling hub (provider cookie, or the patient's room cookie with ?role=patient).
app.MapRoomHub();

app.MapDefaultEndpoints();

app.UseFileServer();

// Published builds serve each SPA from wwwroot/<app>; a deep link (/patient/s/{token}, /patient/convite/..., a provider
// route after a reload) has no file, so it falls back to that app's index.html. API routes are matched before the fallback
// and keep their 404s. In development the apps are Vite dev servers and these files don't exist, so the fallback is inert.
app.MapFallbackToFile("provider/{**path}", "provider/index.html");
app.MapFallbackToFile("patient/{**path}", "patient/index.html");
app.MapFallbackToFile("admin/{**path}", "admin/index.html");

app.Run();
