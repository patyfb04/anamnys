using System.Security.Claims;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.Analysis;
using Anamnys.Server.Appointments;
using Anamnys.Server.Appointments.Series;
using Anamnys.Server.Attendance;
using Anamnys.Server.Auth;
using Anamnys.Server.Availability;
using Anamnys.Server.Billing;
using Anamnys.Server.Dashboard;
using Anamnys.Server.DocumentFacts;
using Anamnys.Server.Documents;
using Anamnys.Server.Dossiers;
using Anamnys.Server.Excerpts;
using Anamnys.Server.Exports;
using Anamnys.Server.ExternalDocuments;
using Anamnys.Server.Finance;
using Anamnys.Server.Intakes;
using Anamnys.Server.Integrity;
using Anamnys.Server.LiveSession;
using Anamnys.Server.Medications;
using Anamnys.Server.Notes;
using Anamnys.Server.Notifications;
using Anamnys.Server.OwnRoom;
using Anamnys.Server.PatientPortal;
using Anamnys.Server.Patients;
using Anamnys.Server.Profile;
using Anamnys.Server.Pseudonymization;
using Anamnys.Server.RecordingConsents;
using Anamnys.Server.Retention;
using Anamnys.Server.SafetyPlans;
using Anamnys.Server.Scales;
using Anamnys.Server.Sharing;
using Anamnys.Server.SpeechMarkers;
using Anamnys.Server.Themes;
using Anamnys.Server.Tiss;

namespace Anamnys.Server;

// The /api/phi group and every endpoint in it, in one place so ReadLogCoverageTests maps exactly what Program.cs maps.
public static class PhiApi
{
    public static RouteGroupBuilder MapPhiApi(this WebApplication app)
    {
        // PHI lives behind provider and patient credentials only. The owners realm is
        // absent from this list on purpose: an owner credential is not an
        // authenticated principal here at all, so it fails with 401 rather than 403.
        // See design/specs/2026-09-05-keycloak-implementation-design.md §2 and §4.
        //
        // Cookie schemes only. The three bearer schemes stay registered (see
        // AuthenticationSetup) but are deliberately not mounted on any group yet:
        // FirstLoginProvisioner runs on the OIDC handler, so AnamnysClaims.LocalId is
        // minted on the cookie path alone, and CurrentUser.LocalId — the one
        // sanctioned way to resolve a local row id, per spec §5 — throws for a bearer
        // principal. Nothing calls these routes with a bearer token today, so mounting
        // them buys nothing and guarantees a 500 for the first PHI endpoint that uses
        // the documented identity path. When the spec §10.3 mobile client ships, add
        // the bearer schemes back here *and* mint LocalId on JwtBearerEvents
        // .OnTokenValidated in the same change.
        var phi = app.MapGroup("/api/phi")
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(
                    AuthSchemes.ProviderCookie,
                    AuthSchemes.PatientCookie)
                .RequireAuthenticatedUser())
            // S-2: records provider reads of patient data on the routes marked .LogsRead(kind)
            // (design/specs/2026-12-06-phi-read-logging-design.md §4).
            .AddReadLog()
            // F-51: refuses the routes marked .RequiresFeature(key) when the provider's plan lacks the key
            // (design/specs/2026-12-13-plan-entitlements-design.md §5).
            .AddFeatureGate();

        phi.MapGet("probe", (ClaimsPrincipal principal) => Results.Ok(new { localId = principal.LocalIdOrNull() }))
            .NoReadLog("own_profile");
        phi.MapProfileEndpoints();
        phi.MapPatientEndpoints();
        phi.MapPatientRecordEndpoints();
        phi.MapPatientInvitationEndpoints();
        phi.MapPatientPortalEndpoints();
        phi.MapAppointmentEndpoints();
        phi.MapAvailabilityEndpoints();
        phi.MapSeriesEndpoints();
        phi.MapNoteEndpoints();
        phi.MapPseudonymizationEndpoints();
        phi.MapBackfillEndpoints();
        phi.MapScaleEndpoints();
        phi.MapDocumentEndpoints();
        phi.MapThemeEndpoints();
        phi.MapExcerptEndpoints();
        phi.MapMarkEndpoints();
        phi.MapSpeechMarkerEndpoints();
        phi.MapExportEndpoints();
        phi.MapExternalDocumentEndpoints();
        phi.MapFactEndpoints();
        phi.MapMedicationEndpoints();
        phi.MapAttendanceEndpoints();
        phi.MapCaseAnalysisEndpoints();
        phi.MapPlanAdherenceEndpoints();
        phi.MapPatientQuotesEndpoints();
        phi.MapRecordSearchEndpoints();
        phi.MapRetentionEndpoints();
        phi.MapTranscriptRetentionEndpoints();
        phi.MapDiscardEndpoints();
        phi.MapProviderNotificationEndpoints();
        phi.MapShareEndpoints();
        phi.MapIntegrityEndpoints();
        phi.MapDossierEndpoints();
        phi.MapIntakeEndpoints();
        phi.MapSafetyPlanEndpoints();
        phi.MapRecordingConsentEndpoints();
        phi.MapRoomEndpoints();
        phi.MapInsurerEndpoints();
        phi.MapInsurerRuleEndpoints();
        phi.MapPatientPlanEndpoints();
        phi.MapAuthorizationEndpoints();
        phi.MapCatalogEndpoints();
        phi.MapGuideEndpoints();
        phi.MapDenialEndpoints();
        phi.MapBatchEndpoints();
        phi.MapAccessLogEndpoints();
        phi.MapEntitlementEndpoints();
        phi.MapFinanceEndpoints();
        phi.MapDashboardEndpoints();
        app.MapConfirmationEndpoints(phi);
        return phi;
    }
}
