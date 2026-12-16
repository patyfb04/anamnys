using System.Text.Json;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Anamnys.Server.Data;

public class AnamnysDbContext(DbContextOptions<AnamnysDbContext> options) : DbContext(options)
{
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<PatientAccount> PatientAccounts => Set<PatientAccount>();
    public DbSet<PatientInvitation> PatientInvitations => Set<PatientInvitation>();
    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<BreakGlassGrant> BreakGlassGrants => Set<BreakGlassGrant>();
    public DbSet<AccessLog> AccessLogs => Set<AccessLog>();
    public DbSet<AppointmentHistoryEntry> AppointmentHistory => Set<AppointmentHistoryEntry>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<AppointmentSeries> AppointmentSeries => Set<AppointmentSeries>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<NoteSection> NoteSections => Set<NoteSection>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<PatientDiagnosis> PatientDiagnoses => Set<PatientDiagnosis>();
    public DbSet<MedicationEntry> MedicationEntries => Set<MedicationEntry>();
    public DbSet<TreatmentPlan> TreatmentPlans => Set<TreatmentPlan>();
    public DbSet<PlanObjective> PlanObjectives => Set<PlanObjective>();
    public DbSet<AppointmentConfirmation> AppointmentConfirmations => Set<AppointmentConfirmation>();
    public DbSet<AppointmentConfirmationToken> AppointmentConfirmationTokens => Set<AppointmentConfirmationToken>();
    public DbSet<Reminder> Reminders => Set<Reminder>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<BookingPolicy> BookingPolicies => Set<BookingPolicy>();
    public DbSet<Instrument> Instruments => Set<Instrument>();
    public DbSet<ScaleApplication> ScaleApplications => Set<ScaleApplication>();
    public DbSet<ProviderInstrumentOptIn> ProviderInstrumentOptIns => Set<ProviderInstrumentOptIn>();
    public DbSet<ClinicalDocument> ClinicalDocuments => Set<ClinicalDocument>();
    public DbSet<ConformityRuleset> ConformityRulesets => Set<ConformityRuleset>();
    public DbSet<ConformityCheck> ConformityChecks => Set<ConformityCheck>();
    public DbSet<ThemeVocabulary> ThemeVocabularies => Set<ThemeVocabulary>();
    public DbSet<ThemeTerm> ThemeTerms => Set<ThemeTerm>();
    public DbSet<ThemeTag> ThemeTags => Set<ThemeTag>();
    public DbSet<ThemeTermSuccession> ThemeTermSuccessions => Set<ThemeTermSuccession>();
    public DbSet<ThemeTermChange> ThemeTermChanges => Set<ThemeTermChange>();
    public DbSet<AccountExport> AccountExports => Set<AccountExport>();
    public DbSet<Dossier> Dossiers => Set<Dossier>();
    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();
    public DbSet<BackupAlert> BackupAlerts => Set<BackupAlert>();
    public DbSet<ExcerptRef> ExcerptRefs => Set<ExcerptRef>();
    public DbSet<ExternalDocument> ExternalDocuments => Set<ExternalDocument>();
    public DbSet<ExternalDocumentPage> ExternalDocumentPages => Set<ExternalDocumentPage>();
    public DbSet<ExtractedFact> ExtractedFacts => Set<ExtractedFact>();
    public DbSet<RetentionRule> RetentionRules => Set<RetentionRule>();
    public DbSet<DisposalTerm> DisposalTerms => Set<DisposalTerm>();
    public DbSet<FollowUpItem> FollowUpItems => Set<FollowUpItem>();
    public DbSet<PatientQuote> PatientQuotes => Set<PatientQuote>();
    public DbSet<DisclosureAuthorization> DisclosureAuthorizations => Set<DisclosureAuthorization>();
    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();
    public DbSet<ShareAccess> ShareAccesses => Set<ShareAccess>();
    public DbSet<IntegritySeal> IntegritySeals => Set<IntegritySeal>();
    public DbSet<IntegrityAnchor> IntegrityAnchors => Set<IntegrityAnchor>();
    public DbSet<AvailabilityRuleVersion> AvailabilityVersions => Set<AvailabilityRuleVersion>();
    public DbSet<AvailabilityRule> AvailabilityRules => Set<AvailabilityRule>();
    public DbSet<AvailabilityException> AvailabilityExceptions => Set<AvailabilityException>();
    public DbSet<ProviderHolidaySettings> ProviderHolidaySettings => Set<ProviderHolidaySettings>();
    public DbSet<IntakeTemplate> IntakeTemplates => Set<IntakeTemplate>();
    public DbSet<IntakeQuestion> IntakeQuestions => Set<IntakeQuestion>();
    public DbSet<Intake> Intakes => Set<Intake>();
    public DbSet<IntakeResponse> IntakeResponses => Set<IntakeResponse>();
    public DbSet<IntakeTransfer> IntakeTransfers => Set<IntakeTransfer>();
    public DbSet<ProviderIntakeSettings> ProviderIntakeSettings => Set<ProviderIntakeSettings>();
    public DbSet<RecordingConsent> RecordingConsents => Set<RecordingConsent>();
    public DbSet<ConsentEvent> ConsentEvents => Set<ConsentEvent>();
    public DbSet<AudioDestructionLog> AudioDestructionLogs => Set<AudioDestructionLog>();
    public DbSet<PatientPseudonymSecret> PatientPseudonymSecrets => Set<PatientPseudonymSecret>();
    public DbSet<PseudonymToken> PseudonymTokens => Set<PseudonymToken>();
    public DbSet<PseudonymizationBackfill> PseudonymizationBackfills => Set<PseudonymizationBackfill>();
    public DbSet<RoomSession> RoomSessions => Set<RoomSession>();
    public DbSet<SessionMark> SessionMarks => Set<SessionMark>();
    public DbSet<SpeechMarker> SpeechMarkers => Set<SpeechMarker>();
    public DbSet<Insurer> Insurers => Set<Insurer>();
    public DbSet<InsurerPrice> InsurerPrices => Set<InsurerPrice>();
    public DbSet<InsurerRule> InsurerRules => Set<InsurerRule>();
    public DbSet<DenialFlag> DenialFlags => Set<DenialFlag>();
    public DbSet<Denial> Denials => Set<Denial>();
    public DbSet<DenialReason> DenialReasons => Set<DenialReason>();
    public DbSet<TussProcedure> TussProcedures => Set<TussProcedure>();
    public DbSet<PatientPlan> PatientPlans => Set<PatientPlan>();
    public DbSet<InsurerAuthorization> InsurerAuthorizations => Set<InsurerAuthorization>();
    public DbSet<TissGuide> TissGuides => Set<TissGuide>();
    public DbSet<TissBatch> TissBatches => Set<TissBatch>();
    public DbSet<SafetyPlan> SafetyPlans => Set<SafetyPlan>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<PlanFeature> PlanFeatures => Set<PlanFeature>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<TrialClaim> TrialClaims => Set<TrialClaim>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Provider>(e =>
        {
            e.ToTable("Providers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ExternalSubject).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
        });

        modelBuilder.Entity<PatientAccount>(e =>
        {
            e.ToTable("PatientAccounts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ExternalSubject).IsUnique();
        });

        modelBuilder.Entity<Patient>(e =>
        {
            e.ToTable("Patients");
            e.HasKey(x => x.Id);
            e.HasOne<PatientAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.AccountId, x.ProviderId }).IsUnique();
        });

        modelBuilder.Entity<PatientInvitation>(e =>
        {
            e.ToTable("PatientInvitations");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PatientAccount>().WithMany().HasForeignKey(x => x.AcceptedAccountId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Staff>(e =>
        {
            e.ToTable("Staff");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ExternalSubject).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
        });

        modelBuilder.Entity<BreakGlassGrant>(e =>
        {
            e.ToTable("BreakGlassGrants");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.StaffId);
            e.HasIndex(x => x.ProviderId);
        });

        modelBuilder.Entity<AccessLog>(e =>
        {
            e.ToTable("AccessLogs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ProviderId);
            e.HasIndex(x => new { x.ProviderId, x.PatientId, x.LastAt });
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        // S-2 (design/specs/2026-12-06-phi-read-logging-design.md §3). The database holds the composite (PatientId, ProviderId) key.
        modelBuilder.Entity<AppointmentHistoryEntry>(e =>
        {
            e.ToTable("AppointmentHistory");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProviderId, x.AppointmentId, x.At });
            e.HasIndex(x => new { x.ProviderId, x.PatientId, x.At });
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Appointment>(e =>
        {
            e.ToTable("Appointments");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<AppointmentSeries>(e =>
        {
            e.ToTable("AppointmentSeries");
            e.HasKey(x => x.Id);
            e.HasOne<AppointmentSeries>().WithMany().HasForeignKey(x => x.PreviousSeriesId).OnDelete(DeleteBehavior.SetNull);
        });

        // Mapped so a series and its occurrences saved together are inserted in FK order explicitly.
        modelBuilder.Entity<Appointment>()
            .HasOne<AppointmentSeries>().WithMany().HasForeignKey(x => x.SeriesId).OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Note>(e =>
        {
            e.ToTable("Notes");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<NoteSection>(e =>
        {
            e.ToTable("NoteSections");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("AuditEntries");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<Session>(e =>
        {
            e.ToTable("Sessions");
            e.HasKey(x => x.Id);
        });

        // The foreign keys below mirror the schema's. Declaring them is what makes EF insert
        // a new patient before its diagnoses, medications and plan in one SaveChanges.
        modelBuilder.Entity<PatientDiagnosis>(e =>
        {
            e.ToTable("PatientDiagnoses");
            e.HasKey(x => x.Id);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MedicationEntry>(e =>
        {
            e.ToTable("MedicationEntries");
            e.HasKey(x => x.Id);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.SourceNoteId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TreatmentPlan>(e =>
        {
            e.ToTable("TreatmentPlans");
            e.HasKey(x => x.Id);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlanObjective>(e =>
        {
            e.ToTable("PlanObjectives");
            e.HasKey(x => x.Id);
            e.HasOne<TreatmentPlan>().WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.TermId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<FollowUpItem>(e =>
        {
            e.ToTable("FollowUpItems");
            e.HasKey(x => x.Id);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.ResolvedNoteId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ExcerptRef>().WithMany().HasForeignKey(x => x.ExcerptRefId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.PatientId, x.ResolvedAt });
        });

        modelBuilder.Entity<PatientQuote>(e =>
        {
            e.ToTable("PatientQuotes");
            e.HasKey(x => x.Id);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.TermId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ExcerptRef>().WithMany().HasForeignKey(x => x.ExcerptRefId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.NoteId);
        });

        modelBuilder.Entity<AppointmentConfirmation>(e =>
        {
            e.ToTable("AppointmentConfirmations");
            e.HasKey(x => x.Id);
            e.HasOne<Appointment>().WithMany().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppointmentConfirmationToken>(e =>
        {
            e.ToTable("AppointmentConfirmationTokens");
            e.HasKey(x => x.Id);
            e.HasOne<AppointmentConfirmation>().WithMany().HasForeignKey(x => x.ConfirmationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Reminder>(e =>
        {
            e.ToTable("Reminders");
            e.HasKey(x => x.Id);
            e.HasOne<Appointment>().WithMany().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AppointmentConfirmation>().WithMany().HasForeignKey(x => x.ConfirmationId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Notification>(e =>
        {
            e.ToTable("Notifications");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<ExternalDocument>(e =>
        {
            e.ToTable("ExternalDocuments");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<ExternalDocumentPage>(e =>
        {
            e.ToTable("ExternalDocumentPages");
            e.HasKey(x => x.Id);
            e.HasOne<ExternalDocument>().WithMany().HasForeignKey(x => x.ExternalDocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ExternalDocumentId, x.PageNumber }).IsUnique();
        });

        modelBuilder.Entity<ExtractedFact>(e =>
        {
            e.ToTable("ExtractedFacts");
            e.HasKey(x => x.Id);
            e.HasOne<ExternalDocument>().WithMany().HasForeignKey(x => x.ExternalDocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ExcerptRef>().WithMany().HasForeignKey(x => x.ExcerptRefId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AccountExport>(e =>
        {
            e.ToTable("AccountExports");
            e.HasKey(x => x.Id);
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BackupRun>(e =>
        {
            e.ToTable("BackupRuns");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Kind, x.FinishedAt });
        });

        modelBuilder.Entity<BackupAlert>(e =>
        {
            e.ToTable("BackupAlerts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Check).IsUnique().HasFilter("\"ClosedAt\" IS NULL");
        });

        modelBuilder.Entity<Dossier>(e =>
        {
            e.ToTable("Dossiers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Manifest).HasColumnType("jsonb");
            e.HasIndex(x => new { x.ProviderId, x.Number }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RetentionRule>(e =>
        {
            e.ToTable("RetentionRules");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProviderId, x.RecordKind }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DisposalTerm>(e =>
        {
            e.ToTable("DisposalTerms");
            e.HasKey(x => x.Id);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.Counts).HasColumnType("jsonb").HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<Dictionary<string, int>>(v, (JsonSerializerOptions?)null) ?? new(),
                new ValueComparer<Dictionary<string, int>>(
                    (a, b) => a != null && b != null && a.Count == b.Count && !a.Except(b).Any(),
                    v => v.Aggregate(0, (h, kv) => HashCode.Combine(h, kv.Key, kv.Value)),
                    v => new Dictionary<string, int>(v)));
            e.HasIndex(x => x.PatientId).IsUnique();
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AvailabilityRuleVersion>(e =>
        {
            e.ToTable("AvailabilityVersions");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<AvailabilityRule>(e =>
        {
            e.ToTable("AvailabilityRules");
            e.HasKey(x => x.Id);
            e.HasOne<AvailabilityRuleVersion>().WithMany().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AvailabilityException>(e =>
        {
            e.ToTable("AvailabilityExceptions");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<ProviderHolidaySettings>(e =>
        {
            e.ToTable("ProviderHolidaySettings");
            e.HasKey(x => x.ProviderId);
        });

        // F-31 (design/specs/2026-11-12-structured-intake-design.md §2). The foreign keys mirror the schema's, so a
        // template and its questions, or an intake and its responses, saved together are inserted in order.
        modelBuilder.Entity<IntakeTemplate>(e =>
        {
            e.ToTable("IntakeTemplates");
            e.HasKey(x => x.Id);
            e.HasOne<IntakeTemplate>().WithMany().HasForeignKey(x => x.BasedOnTemplateId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<IntakeQuestion>(e =>
        {
            e.ToTable("IntakeQuestions");
            e.HasKey(x => x.Id);
            e.HasOne<IntakeTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Intake>(e =>
        {
            e.ToTable("Intakes");
            e.HasKey(x => x.Id);
            e.HasOne<IntakeTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<IntakeResponse>(e =>
        {
            e.ToTable("IntakeResponses");
            e.HasKey(x => x.Id);
            e.HasOne<Intake>().WithMany().HasForeignKey(x => x.IntakeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IntakeTransfer>(e =>
        {
            e.ToTable("IntakeTransfers");
            e.HasKey(x => x.Id);
            e.HasOne<Intake>().WithMany().HasForeignKey(x => x.IntakeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProviderIntakeSettings>(e =>
        {
            e.ToTable("ProviderIntakeSettings");
            e.HasKey(x => x.ProviderId);
        });

        modelBuilder.Entity<BookingPolicy>(e =>
        {
            e.ToTable("BookingPolicies");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<Instrument>(e =>
        {
            e.ToTable("Instruments");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<ScaleApplication>(e =>
        {
            e.ToTable("ScaleApplications");
            e.HasKey(x => x.Id);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Session>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProviderInstrumentOptIn>(e =>
        {
            e.ToTable("ProviderInstrumentOptIns");
            e.HasKey(x => x.Id);
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ConformityRuleset>(e =>
        {
            e.ToTable("ConformityRulesets");
            e.HasKey(x => x.Id);
            e.Property(x => x.Elements).HasColumnType("jsonb");
            e.Property(x => x.Prohibitions).HasColumnType("jsonb");
        });

        modelBuilder.Entity<ClinicalDocument>(e =>
        {
            e.ToTable("ClinicalDocuments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Fields).HasColumnType("jsonb").HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null) ?? new(),
                new ValueComparer<Dictionary<string, string>>(
                    (a, b) => a != null && b != null && a.Count == b.Count && !a.Except(b).Any(),
                    v => v.Aggregate(0, (h, kv) => HashCode.Combine(h, kv.Key, kv.Value)),
                    v => new Dictionary<string, string>(v)));
            e.Property(x => x.Confirmations).HasColumnType("jsonb");
            e.Property(x => x.Team).HasColumnType("jsonb").HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<TeamMember>>(v, (JsonSerializerOptions?)null) ?? new(),
                new ValueComparer<List<TeamMember>>(
                    (a, b) => a != null && b != null && a.SequenceEqual(b),
                    v => v.Aggregate(0, (h, m) => HashCode.Combine(h, m)),
                    v => v.ToList()));
            e.HasOne<ConformityRuleset>().WithMany().HasForeignKey(x => x.RulesetId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DisclosureAuthorization>(e =>
        {
            e.ToTable("DisclosureAuthorizations");
            e.HasKey(x => x.Id);
            e.HasOne<ClinicalDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ShareLink>(e =>
        {
            e.ToTable("ShareLinks");
            e.HasKey(x => x.Id);
            e.HasOne<ClinicalDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<DisclosureAuthorization>().WithMany().HasForeignKey(x => x.AuthorizationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ShareAccess>(e =>
        {
            e.ToTable("ShareAccesses");
            e.HasKey(x => x.Id);
            e.HasOne<ShareLink>().WithMany().HasForeignKey(x => x.ShareLinkId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IntegritySeal>(e =>
        {
            e.ToTable("IntegritySeals");
            e.HasKey(x => x.Id);
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IntegrityAnchor>(e =>
        {
            e.ToTable("IntegrityAnchors");
            e.HasKey(x => x.Id);
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ConformityCheck>(e =>
        {
            e.ToTable("ConformityChecks");
            e.HasKey(x => x.Id);
            e.Property(x => x.MissingElements).HasColumnType("jsonb");
            e.Property(x => x.ForbiddenFound).HasColumnType("jsonb");
            e.HasOne<ClinicalDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ConformityRuleset>().WithMany().HasForeignKey(x => x.RulesetId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ThemeVocabulary>(e =>
        {
            e.ToTable("ThemeVocabularies");
            e.HasKey(x => x.Id);
        });

        modelBuilder.Entity<ThemeTerm>(e =>
        {
            e.ToTable("ThemeTerms");
            e.HasKey(x => x.Id);
            e.HasOne<ThemeVocabulary>().WithMany().HasForeignKey(x => x.VocabularyId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.ParentTermId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.SupersededByTermId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ExcerptRef>(e =>
        {
            e.ToTable("ExcerptRefs");
            e.HasKey(x => x.Id);
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ThemeTag>(e =>
        {
            e.ToTable("ThemeTags");
            e.HasKey(x => x.Id);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.TermId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ExcerptRef>().WithMany().HasForeignKey(x => x.ExcerptRefId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ThemeTermSuccession>(e =>
        {
            e.ToTable("ThemeTermSuccessions");
            e.HasKey(x => x.Id);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.FromTermId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.ToTermId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ThemeTermChange>(e =>
        {
            e.ToTable("ThemeTermChanges");
            e.HasKey(x => x.Id);
            e.HasOne<ThemeTerm>().WithMany().HasForeignKey(x => x.TermId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecordingConsent>(e =>
        {
            e.ToTable("RecordingConsents");
            e.HasKey(x => x.Id);
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ConsentEvent>(e =>
        {
            e.ToTable("ConsentEvents");
            e.HasKey(x => x.Id);
            e.HasOne<RecordingConsent>().WithMany().HasForeignKey(x => x.ConsentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AudioDestructionLog>(e =>
        {
            e.ToTable("AudioDestructionLogs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Sources).HasColumnType("text[]");
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PatientPseudonymSecret>(e =>
        {
            e.ToTable("PatientPseudonymSecrets");
            e.HasKey(x => x.PatientId);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PseudonymToken>(e =>
        {
            e.ToTable("PseudonymTokens");
            e.HasKey(x => new { x.PatientId, x.Kind, x.Fingerprint });
            e.HasIndex(x => new { x.PatientId, x.Kind, x.Number }).IsUnique();
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PseudonymizationBackfill>(e =>
        {
            e.ToTable("PseudonymizationBackfills");
            e.HasKey(x => x.ProviderId);
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
        });

        // The database also holds the (AppointmentId, ProviderId) foreign key to Appointments (RoomSessions_Appointment_fk).
        modelBuilder.Entity<RoomSession>(e =>
        {
            e.ToTable("RoomSessions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.AppointmentId).IsUnique();
            e.HasIndex(x => x.EntryTokenHash).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
        });

        // The database also holds the (NoteId, ProviderId) foreign key to Notes (SessionMarks_Note_fk).
        modelBuilder.Entity<SessionMark>(e =>
        {
            e.ToTable("SessionMarks");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProviderId, x.NoteId });
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ExcerptRef>().WithMany().HasForeignKey(x => x.ExcerptRefId).OnDelete(DeleteBehavior.SetNull);
        });

        // F-47a. The database also holds the composite (PatientId, ProviderId) and (NoteId, ProviderId) foreign keys
        // (SpeechMarkers_Patient_fk, SpeechMarkers_Note_fk) and the unique (NoteId, Kind).
        modelBuilder.Entity<SpeechMarker>(e =>
        {
            e.ToTable("SpeechMarkers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.NoteId, x.Kind }).IsUnique();
            e.HasIndex(x => new { x.ProviderId, x.PatientId, x.Place, x.Kind, x.MeasuredAt });
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
        });

        // Billing (design/specs/2026-11-28-tiss-guides-design.md §2). The database holds the composite (…, ProviderId) foreign
        // keys that keep every row inside its provider; the model maps the single-column ones.
        modelBuilder.Entity<Insurer>(e =>
        {
            e.ToTable("Insurers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProviderId, x.Name }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TussProcedure>(e =>
        {
            e.ToTable("TussProcedures");
            e.HasKey(x => x.Code);
        });

        modelBuilder.Entity<InsurerPrice>(e =>
        {
            e.ToTable("InsurerPrices");
            e.HasKey(x => x.Id);
            e.Property(x => x.UnitValue).HasColumnType("numeric(10,2)");
            e.HasIndex(x => new { x.InsurerId, x.ProcedureCode, x.ValidFrom }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Insurer>().WithMany().HasForeignKey(x => x.InsurerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TussProcedure>().WithMany().HasForeignKey(x => x.ProcedureCode).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InsurerRule>(e =>
        {
            e.ToTable("InsurerRules");
            e.HasKey(x => x.Id);
            e.Property(x => x.CidPrefixes).HasColumnType("text[]");
            e.HasIndex(x => new { x.InsurerId, x.ProcedureCode }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Insurer>().WithMany().HasForeignKey(x => x.InsurerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TussProcedure>().WithMany().HasForeignKey(x => x.ProcedureCode).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DenialFlag>(e =>
        {
            e.ToTable("DenialFlags");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.GuideId, x.RuleKey, x.Fingerprint }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TissGuide>().WithMany().HasForeignKey(x => x.GuideId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DenialReason>(e =>
        {
            e.ToTable("DenialReasons");
            e.HasKey(x => x.Code);
        });

        modelBuilder.Entity<Denial>(e =>
        {
            e.ToTable("Denials");
            e.HasKey(x => x.Id);
            e.Property(x => x.Amount).HasColumnType("numeric(10,2)");
            e.Property(x => x.RecoveredAmount).HasColumnType("numeric(10,2)");
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TissGuide>().WithMany().HasForeignKey(x => x.GuideId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<DenialReason>().WithMany().HasForeignKey(x => x.ReasonCode).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PatientPlan>(e =>
        {
            e.ToTable("PatientPlans");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProviderId, x.PatientId });
            e.HasIndex(x => x.PatientId).IsUnique().HasFilter("\"IsPrimary\"").HasDatabaseName("PatientPlans_PatientId_primary_key");
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Insurer>().WithMany().HasForeignKey(x => x.InsurerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InsurerAuthorization>(e =>
        {
            e.ToTable("InsurerAuthorizations");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProviderId, x.PatientPlanId, x.Number }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PatientPlan>().WithMany().HasForeignKey(x => x.PatientPlanId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Insurer>().WithMany().HasForeignKey(x => x.InsurerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<TussProcedure>().WithMany().HasForeignKey(x => x.ProcedureCode).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TissBatch>(e =>
        {
            e.ToTable("TissBatches");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ProviderId, x.BatchNumber }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Insurer>().WithMany().HasForeignKey(x => x.InsurerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TissGuide>(e =>
        {
            e.ToTable("TissGuides");
            e.HasKey(x => x.Id);
            e.Property(x => x.UnitValue).HasColumnType("numeric(10,2)");
            e.HasIndex(x => x.NoteId).IsUnique();
            e.HasIndex(x => new { x.ProviderId, x.GuideNumber }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Note>().WithMany().HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PatientPlan>().WithMany().HasForeignKey(x => x.PatientPlanId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Insurer>().WithMany().HasForeignKey(x => x.InsurerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<TissBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<InsurerAuthorization>().WithMany().HasForeignKey(x => x.AuthorizationId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<TussProcedure>().WithMany().HasForeignKey(x => x.ProcedureCode).OnDelete(DeleteBehavior.Restrict);
        });

        // F-65 (design/specs/2026-12-12-safety-plan-design.md §2). The database holds the composite (PatientId, ProviderId) key and
        // the partial unique indexes (one draft, one signed per patient).
        modelBuilder.Entity<SafetyPlan>(e =>
        {
            e.ToTable("SafetyPlans");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.PatientId, x.Version }).IsUnique();
            e.Property(x => x.Contacts).HasColumnType("jsonb").HasConversion(
                v => JsonSerializer.Serialize(v, SafetyPlanJson),
                v => JsonSerializer.Deserialize<List<SafetyPlanContact>>(v, SafetyPlanJson) ?? new(),
                new ValueComparer<List<SafetyPlanContact>>(
                    (a, b) => a != null && b != null && a.SequenceEqual(b),
                    v => v.Aggregate(0, (h, c) => HashCode.Combine(h, c)),
                    v => v.ToList()));
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        // F-50 (design/specs/2026-12-13-plan-entitlements-design.md §3). Plans, PlanFeatures and Subscriptions as declared in
        // anamnys-db-script.sql; TrialClaims from design/migrations/2026-12-13-plan-entitlements.sql.
        modelBuilder.Entity<Plan>(e =>
        {
            e.ToTable("Plans");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Code, x.Version }).IsUnique();
        });

        modelBuilder.Entity<PlanFeature>(e =>
        {
            e.ToTable("PlanFeatures");
            e.HasKey(x => new { x.PlanId, x.FeatureKey });
            e.HasOne<Plan>().WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Subscription>(e =>
        {
            e.ToTable("Subscriptions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ProviderId).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Plan>().WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TrialClaim>(e =>
        {
            e.ToTable("TrialClaims");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CouncilType, x.CouncilNumber, x.CouncilState }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    // SafetyPlans.Contacts holds camelCase { name, phone, note }.
    private static readonly JsonSerializerOptions SafetyPlanJson = new(JsonSerializerDefaults.Web);
}
