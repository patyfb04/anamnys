import type { SpeechDirection, SpeechMarkerKind } from "@anamnys/shared/lib/speechFormat";

// ─── Domain types ─────────────────────────────────────────────────────────────

// Patient records (/api/phi/providers/me/patients). See
// design/specs/2026-10-01-patient-records-design.md §4. Dates are "YYYY-MM-DD".
export interface DiagnosisInput {
  description: string;
  icdCode?: string | null;
  resolvedOn?: string | null;
}

export interface MedicationInput {
  drug: string;
  dose?: string | null;
  posology?: string | null;
  startedOn: string | null;
  endedOn?: string | null;
}

export interface ObjectiveInput {
  description: string;
  termId?: string | null;
}

export interface CreatePatientRequest {
  firstName: string;
  lastName: string;
  contactEmail: string;
  dateOfBirth: string | null;
  diagnoses?: DiagnosisInput[];
  medications?: MedicationInput[];
  treatmentObjectives?: string[];
  // F-72: the patient's own session price in cents; null = the provider's default applies.
  sessionPriceCents?: number | null;
  // F-69 receipt data: CPF masked or bare (the server stores 11 digits); payer name and CPF go together.
  cpf?: string | null;
  payerName?: string | null;
  payerCpf?: string | null;
}

export interface UpdatePatientRequest {
  firstName: string;
  lastName: string;
  contactEmail: string;
  dateOfBirth: string | null;
  // Whole replacement: null clears the patient's own price, CPF and payer.
  sessionPriceCents?: number | null;
  cpf?: string | null;
  payerName?: string | null;
  payerCpf?: string | null;
}

export interface DiagnosisItem {
  id: string;
  description: string;
  icdCode: string | null;
  recordedAt: string;
  resolvedOn: string | null;
}

export interface MedicationItem {
  id: string;
  drug: string;
  dose: string | null;
  posology: string | null;
  startedOn: string;
  endedOn: string | null;
}

export interface ObjectiveItem {
  id: string;
  description: string;
  createdAt: string;
  termId: string | null;
  termLabel: string | null;
}

// Plan adherence and follow-ups (F-14). Days are yyyy-MM-dd, instants are ISO.
export interface PlanAdherenceObjective {
  objectiveId: string;
  description: string;
  createdAt: string;
  term: { termId: string; label: string } | null;
  firstOn: string | null;
  lastOn: string | null;
  lastNoteId: string | null;
  sessionsSince: number | null;
  daysSince: number | null;
}

export interface FollowUp {
  id: string;
  description: string;
  createdAt: string;
  noteId: string | null;
  excerpt: { excerptId: string; section: string; quote: string | null } | null;
  resolvedAt: string | null;
  resolvedNoteId: string | null;
  sessionsSince: number;
  originOn: string | null;
}

export interface PlanAdherence {
  plan: { planId: string | null; reviewedAt: string | null };
  objectives: PlanAdherenceObjective[];
  followUps: FollowUp[];
}

// Patient quotes (F-15): passages the provider marked; the text is the note's own passage.
export interface PatientQuote {
  id: string;
  text: string;
  /** Session date (practice-local, yyyy-MM-dd). */
  on: string;
  noteId: string;
  excerptId: string;
  /** Section key, not the title; null when the reference has no section. */
  section: string | null;
  term: { termId: string; label: string } | null;
}

export interface PatientQuotePage {
  items: PatientQuote[];
  total: number;
  page: number;
  pageSize: number;
}

export interface RecordQuoteRequest {
  sectionKey: string;
  offsetStart: number;
  offsetEnd: number;
  quote: string;
  termId?: string;
}

export interface FollowUpRequest {
  description: string;
  sectionKey?: string;
  offsetStart?: number;
  offsetEnd?: number;
  quote?: string;
}

export interface NoteSummary {
  id: string;
  status: string;
  format: string;
  createdAt: string;
  signedAt: string | null;
}

// Patient-portal access for a record (design/specs/2026-10-03-portal-invitation-design.md).
export type PortalStatus = "none" | "invited" | "expired" | "active";

export interface PatientDetail {
  id: string;
  firstName: string;
  lastName: string;
  dateOfBirth: string | null;
  contactEmail: string | null;
  portalEmail: string | null; // login email; set only when hasPortalAccount
  phone: string | null;
  hasPortalAccount: boolean;
  archivedAt: string | null;
  lastVisit: string | null;
  nextAppointmentAt: string | null;
  noteStatus: NoteStatusGroup;
  canDelete: boolean;
  diagnoses: DiagnosisItem[];
  medications: MedicationItem[];
  objectives: ObjectiveItem[];
  recentNotes: NoteSummary[];
  portalStatus: PortalStatus;
  invitationSentAt: string | null;
  invitationExpiresAt: string | null;
  sessionPriceCents: number | null;
  cpf?: string | null;
  payerName?: string | null;
  payerCpf?: string | null;
}

// Keep in sync with the backend's ClinicalDraft.Domain.SupportedLanguages.
export const SUPPORTED_LANGUAGES: { code: string; label: string }[] = [
  { code: "pt", label: "Portuguese" },
];

export interface Note {
  id: string;
  patientId: string;
  providerId: string;
  status: NoteStatus;
  inputMode: InputMode;
  rawTranscript?: string;
  structuredContent?: StructuredNote;
  billingCodes?: BillingCode[];
  priorAuthLetter?: string;
  auditTrail: AuditEntry[];
  createdAt: string;
  signedAt?: string;
}

export type NoteStatus =
  | "draft"
  | "processing"
  | "ready_for_review"
  | "signed"
  | "exported";

export type InputMode =
  | "voice_batch"
  | "voice_live"
  | "voice_appointment"
  | "text";

export type Specialty = "mental_health" | "physical_therapy";

export type NoteFormat = "DAP" | "SOAP" | "PT_FUNCTIONAL" | "BIOPSYCHOSOCIAL";

export interface StructuredNote {
  format: NoteFormat;
  sections: Record<string, string>;
  generatedAt: string;
}

export interface BillingCode {
  cptCode: string;
  icd10Code: string;
  description: string;
  confidenceScore: number; // 0–1
  denialRiskScore: number; // 0–100
  modifiers?: string[];
  missingDocumentation?: string[];
}

export interface AuditEntry {
  timestamp: string;
  action: "ai_draft" | "provider_edit" | "signed" | "exported";
  fieldChanged?: string;
  previousValue?: string;
  newValue?: string;
  actorId: string;
}

// ─── Pipeline / job types ─────────────────────────────────────────────────────

export interface TranscribeJobResponse {
  jobId: string;
  status: "queued" | "processing" | "completed" | "failed";
  progress?: PipelineProgress;
  noteId?: string;
}

export interface PipelineProgress {
  step: PipelineStep;
  label: string;
  percentage: number;
}

export type PipelineStep =
  | "transcribing"
  | "structuring"
  | "extracting"
  | "billing"
  | "qa"
  | "done";

// ─── Auth types ────────────────────────────────────────────────────────────────

// Mirrors MeResponse from the server. There is deliberately no token field:
// tokens live in the server-side ticket store and never reach JavaScript.
export interface AuthUser {
  id: string;
  email: string;
  name: string;
  realm: string;
  roles: string[];
}

// ─── API response wrapper ──────────────────────────────────────────────────────

export interface ApiResponse<T> {
  data: T;
  success: boolean;
  message?: string;
}

export interface PaginatedResponse<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}

// Patient list (POST /api/phi/providers/me/patients/search). See
// design/specs/2026-09-27-patient-list-design.md §4.
export type NoteStatusGroup = "pending" | "signed" | "none";
export type PatientSortBy = "name" | "lastVisit" | "nextVisit" | "noteStatus";
export type SortDir = "asc" | "desc";

export interface PatientFilters {
  name?: string;
  email?: string;
  noteStatus?: NoteStatusGroup[];
  lastVisitFrom?: string; // "YYYY-MM-DD"
  lastVisitTo?: string;
  nextVisitFrom?: string;
  nextVisitTo?: string;
  archived?: boolean; // true: archived patients only
}

export interface PatientSearchRequest extends PatientFilters {
  search?: string;
  sortBy?: PatientSortBy;
  sortDir?: SortDir;
  page?: number;
  pageSize?: number;
}

export interface PatientListItem {
  id: string;
  firstName: string;
  lastName: string;
  contactEmail: string | null;
  lastVisit: string | null;
  nextAppointmentAt: string | null;
  noteStatus: NoteStatusGroup;
}

export interface PatientSearchResponse {
  items: PatientListItem[];
  totalCount: number;
  page: number;
  pageSize: number;
}

// Patient portal (design/specs/2026-10-04-patient-portal-sessions-design.md): schedule
// fields only, never clinical content.
export type SessionStatus = "scheduled" | "confirmed" | "attended" | "cancelled" | "no_show";

export interface PortalSession {
  id: string;
  startsAt: string;
  endsAt: string;
  timezone: string;
  modality: string; // "online" | "presencial"
  status: SessionStatus;
}

export interface PortalProvider {
  providerId: string;
  name: string;
  crp: string | null;
  councilType: "CRP" | "CREFITO" | null;
  nextSession: PortalSession | null;
}

export interface PortalSessionsPage {
  items: PortalSession[];
  totalCount: number;
  page: number;
  pageSize: number;
}

// Provider calendar (design/specs/2026-10-05-provider-calendar-design.md).
export type AppointmentStatus = "scheduled" | "confirmed" | "attended" | "cancelled" | "no_show";
export type AppointmentModality = "online" | "presencial";

export interface Appointment {
  id: string;
  patientId: string;
  patientName: string;
  startsAt: string; // ISO instant
  endsAt: string;
  timezone: string;
  modality: AppointmentModality;
  status: AppointmentStatus;
  cancellationReason: string | null;
  confirmationDeadlineAt: string | null;
  patientHasEmail: boolean;
  hasNote: boolean;
  // Recurring series (design/specs/2026-11-09-appointment-series-design.md); null/false for single appointments.
  seriesId?: string | null;
  seriesIndex?: number | null;
  detached?: boolean;
  seriesDescription?: string | null; // e.g. "toda terça às 14:00"
  // Session finance (F-72); billingType is null until the appointment first became a billable session.
  billingType?: "particular" | "convenio" | null;
  priceCents?: number | null;
  paymentStatus?: "pending" | "paid" | "exempt" | null;
  paidOn?: string | null; // yyyy-MM-dd
  paymentMethod?: "pix" | "cash" | "card" | "transfer" | null;
  receiptIssuedOn?: string | null; // F-69: Receita Saúde receipt date, paid particular sessions only
  chargeNoShow?: boolean;
  guideStatus?: string | null; // a convenio session's TISS guide status
  guideId?: string | null; // the matched guide, for the link
  patientArchived?: boolean; // finance changes are refused
}

// Public confirmation link (design/specs/2026-10-07-appointment-notifications-design.md).
export interface ConfirmationView {
  status: "pending" | "confirmed" | "invalid";
  providerName: string | null;
  startsAt: string | null;
  endsAt: string | null;
  timezone: string | null;
  modality: string | null;
}

export interface UpdateAppointmentRequest {
  startsAt: string; // ISO instant
  durationMinutes: number;
  modality: AppointmentModality;
  // Save even when the slot falls outside the provider's availability (409 outside_availability otherwise).
  acknowledgeOutsideAvailability?: boolean;
}

// Availability, blocks and calendar overlay (design/specs/2026-11-09-availability-design.md).
export interface AvailabilityInterval {
  start: string; // "HH:mm"
  end: string;
}

export interface AvailabilityDay {
  weekday: number; // 0 = Sunday
  intervals: AvailabilityInterval[];
}

export interface AvailabilityVersion {
  effectiveFrom: string; // "yyyy-MM-dd"
  days: AvailabilityDay[];
}

export interface AvailabilityResponse {
  current: AvailabilityVersion | null;
  upcoming: AvailabilityVersion[];
}

export interface HolidayItem {
  key: string;
  name: string;
  date: string; // "yyyy-MM-dd"
}

export interface HolidaySettings {
  worksOnHolidays: boolean;
  disabledHolidays: string[];
  holidays: HolidayItem[];
}

export type BlockKind = "block" | "vacation" | "holiday";

export interface BlockItem {
  id: string;
  kind: BlockKind;
  startsAt: string; // ISO instant
  endsAt: string;
  allDay: boolean;
  reason: string | null;
}

export interface BlockRequest {
  kind: BlockKind;
  startsAt: string; // ISO instant with Z
  endsAt: string;
  allDay: boolean;
  reason?: string;
  cancelAffected?: boolean;
  expectedAppointmentIds?: string[];
}

export interface AffectedAppointment {
  id: string;
  startsAt: string;
  endsAt: string;
  patientId: string;
  patientName: string;
}

export interface CalendarOverlayDay {
  date: string; // "yyyy-MM-dd"
  windows: { startsAt: string; endsAt: string }[];
  holiday: { key: string; name: string } | null;
}

export interface CalendarOverlay {
  days: CalendarOverlayDay[];
  blocks: BlockItem[];
}

export type OutsideAvailabilityKind = "outside_hours" | "block" | "holiday";

export interface OutsideAvailabilityReason {
  kind: OutsideAvailabilityKind;
  from?: string;
  to?: string;
  blockKind?: BlockKind;
  holidayName?: string;
}

export interface CreateAppointmentRequest extends UpdateAppointmentRequest {
  patientId: string;
}

// Recurring appointments (design/specs/2026-11-09-appointment-series-design.md §4). Dates "yyyy-MM-dd", times "HH:mm".
export type SeriesInterval = 1 | 2;

export interface CreateSeriesRequest {
  patientId: string;
  startsAt: string; // ISO instant; weekday and time are taken from it in America/Sao_Paulo
  durationMinutes: number;
  modality: AppointmentModality;
  interval: SeriesInterval;
  endsOn?: string;
  occurrenceCount?: number;
  acknowledgeOutsideAvailability?: boolean;
}

// An occurrence not created because its slot was already taken.
export interface SkippedOccurrence {
  seriesIndex: number;
  startsAt: string; // ISO instant
}

export interface SeriesCreated {
  seriesId: string;
  firstAppointmentId: string;
  generated: number;
  skipped: SkippedOccurrence[];
}

export interface SeriesSummary {
  id: string;
  patientId: string;
  interval: SeriesInterval;
  weekday: number; // 0 = Sunday … 6 = Saturday
  startTime: string;
  timezone: string;
  startsOn: string;
  endsOn: string | null;
  occurrenceCount: number | null;
  active: boolean;
  description: string; // e.g. "toda terça às 14:00"
}

export interface SeriesOccurrence {
  id: string;
  startsAt: string;
  status: AppointmentStatus;
  seriesIndex: number | null;
  detached: boolean;
}

export interface SeriesDetail extends SeriesSummary {
  upcoming: SeriesOccurrence[];
}

export interface SplitSeriesRequest {
  fromAppointmentId: string;
  weekday: number;
  startTime: string;
  durationMinutes: number;
  modality: AppointmentModality;
  acknowledgeOutsideAvailability?: boolean;
}

export interface SplitPreview {
  newFirstStartsAt: string;
  moving: number;
  staying: { id: string; startsAt: string; reason: "detached" | "confirmed" }[];
}

export interface SplitResult {
  newSeriesId: string;
  skipped: SkippedOccurrence[];
}

// Provider notifications and booking policy (/api/phi/providers/me/...).
export type NotificationKind =
  | "appointment_confirmed"
  | "appointment_auto_cancelled"
  | "account_export_ready"
  | "unsigned_note"
  | "retention_due"
  | "integrity_problem"
  | "dossier_ready"
  | "series_occurrence_skipped"
  | "consent_signed"
  | "consent_revoked"
  | "authorization_low"
  | "authorization_closed";

export interface ProviderNotification {
  id: string;
  kind: NotificationKind;
  appointmentId: string | null;
  patientName: string | null;
  startsAt: string | null; // ISO instant
  exportId: string | null;
  patientId?: string | null; // dossier_ready / series_occurrence_skipped: the patient page
  seriesId?: string | null; // series_occurrence_skipped: the series; startsAt is the start the session would have had
  createdAt: string;
  readAt: string | null;
}

// Patient dossier (design/specs/2026-11-04-patient-dossier-design.md).
export type DossierStatus = "queued" | "running" | "done" | "failed" | "expired";
export type DossierReason = "crp" | "court" | "patient_request" | "other";

export interface DossierItem {
  id: string;
  number: number;
  status: DossierStatus;
  reason: DossierReason;
  periodFrom: string | null; // YYYY-MM-DD
  periodTo: string | null;
  requestedAt: string;
  generatedAt: string | null;
  expiresAt: string | null;
  sizeBytes: number | null;
  anchored: boolean;
  integrityVerified: boolean | null;
}

export interface DossierPage {
  items: DossierItem[];
  total: number;
  page: number;
  pageSize: number;
}

export interface DossierRequest {
  reason: DossierReason;
  reasonNote?: string;
  periodFrom?: string;
  periodTo?: string;
}

// Full account export (design/specs/2026-10-23-account-export-design.md).
export type AccountExportStatus = "queued" | "running" | "done" | "failed" | "expired";

export interface AccountExport {
  id: string;
  status: AccountExportStatus;
  requestedAt: string;
  completedAt: string | null;
  sizeBytes: number | null;
  expiresAt: string | null;
}

export interface AccountExportDownload {
  url: string;
  expiresAt: string;
}

export interface NotificationsPage {
  items: ProviderNotification[];
  unreadCount: number;
  page: number;
  pageSize: number;
}

export type AutoCancelMode = "off" | "after_email" | "before_session";

export interface BookingPolicy {
  autoCancelMode: AutoCancelMode;
  autoCancelHours: number;
}

// Live session (design/specs/2026-10-10-live-session-transcription-design.md).
export type LiveNoteFormat = "DAP" | "SOAP" | "Biopsychosocial";
// Portuguese only while the product serves Brazil.
export type LiveLanguage = "pt";

// Server status strings, as stored in Notes.Status.
export type NoteDetailStatus = "Draft" | "Processing" | "ReadyForReview" | "Signed" | "Exported" | "Failed";
export type NoteFailureReason = "no_speech" | "transcription_error" | "server_restart" | "pseudonymization_failed";

// Third-party pseudonymisation (F-27): progress of the backfill of old transcripts.
export interface PseudonymizationBackfillStatus {
  pending: number;
  running: boolean;
  total: number;
  done: number;
  failed: number;
  startedAt: string | null;
  finishedAt: string | null;
}

export type StructureStatus = "pending" | "done" | "failed";
export type StructureFailure = "model_error" | "too_long" | "server_restart";

export interface NoteSectionView {
  key: string;
  // The template section title for Anamnese notes (F-31); null for the fixed formats.
  title?: string | null;
  content: string;
  position: number;
  generatedAt: string;
  editedAt: string | null;
  revision: number;
}

export interface NoteDetail {
  id: string;
  patientId: string;
  patientName: string;
  sessionId: string | null;
  status: NoteDetailStatus;
  inputMode: string;
  format: string;
  rawTranscript: string | null;
  failureReason: NoteFailureReason | null;
  createdAt: string;
  structureStatus: StructureStatus | null;
  structureFailure: StructureFailure | null;
  sections: NoteSectionView[];
  signedAt: string | null;
  signedByCrp: string | null;
  providerHasCrp: boolean;
  sectionsByAi: boolean;
  exportedAt: string | null;
  // Set on an Anamnese note generated from an intake (F-31).
  intakeId?: string | null;
  // Audio destruction record of the recording the note came from (F-26); null when it did not come from one.
  audioDestroyedAt?: string | null;
  audioOutcome?: AudioOutcome | null;
  audioSources?: RecordingSource[] | null;
  // F-27: the stored transcript carries codes ([P1], [Empresa 1]…) instead of third-party names.
  transcriptPseudonymized?: boolean;
  pseudonymizationFailedAt?: string | null;
  // A failed note whose original text is still held in memory, so "Tentar de novo" can work.
  pseudonymizationRetryable?: boolean;
  // F-28: set when the transcript was deleted by the retention period; kept-until is the date of the run that deletes it.
  transcriptPurgedAt?: string | null;
  transcriptKeptUntil?: string | null;
}

// Transcript retention (F-28): null = same period as the record.
export type TranscriptRetentionDays = 0 | 30 | 90 | 365 | null;

export interface TranscriptRetention {
  days: TranscriptRetentionDays;
  purgeStartsAt: string;
  pendingCount: number;
  nextPurgeAt: string | null;
}

// How a recording's audio ended (AudioDestructionLogs.Outcome).
export type AudioOutcome = "transcribed" | "failed" | "abandoned";
// Where a recording's audio came from (F-25): the microphone in person, the call's tab/screen, the call on speaker, or
// the own room (H2-1: the provider's microphone mixed with the patient's call audio; session mode only).
export type RecordingSource = "in_person" | "online_capture" | "online_speaker" | "room";

export type NoteListFilter = "pending" | "signed" | "failed";
export type NoteMode = "ai" | "manual";

export interface NoteListItem {
  id: string;
  patientId: string;
  patientName: string;
  status: NoteDetailStatus;
  structureStatus: StructureStatus | null;
  inputMode: string;
  format: string;
  createdAt: string;
  signedAt: string | null;
  appointmentStartsAt: string | null;
  excerptId?: string | null;
  excerptKind?: ExcerptKind | null;
  snippet?: string | null;
}

export interface NoteSearchRequest {
  status?: NoteListFilter;
  patientId?: string;
  name?: string;
  termId?: string;
  page?: number;
  pageSize?: number;
}

export interface NoteSearchResponse {
  items: NoteListItem[];
  hasMore: boolean;
}

export type ThemeTermStatus = "active" | "retired" | "superseded";

export interface ThemeTerm {
  id: string;
  code: string;
  label: string;
  parentId: string | null;
  status: ThemeTermStatus;
  successorIds: string[];
}

export interface NoteTheme {
  id: string;
  termId: string;
  code: string;
  label: string;
  parentLabel: string | null;
  termStatus: ThemeTermStatus;
  origin: "ai" | "human";
  proposed: boolean;
  addedAt: string;
  excerptId: string | null;
  excerptKind: ExcerptKind | null;
}

export type ExcerptKind = "exact" | "section";

export interface ThemeSelection {
  sectionKey: string;
  start?: number;
  end?: number;
}

/** A selection with the text it covered when marking started (F-15). */
export interface QuoteSelection extends ThemeSelection {
  quote: string;
}

export interface ExcerptPassage {
  id: string;
  /** "note", "document" or "transcript" (a marked moment, F-42). */
  sourceType?: "note" | "document" | "transcript";
  kind: ExcerptKind;
  patientId: string;
  datedAt: string;
  start?: number;
  end?: number;
  // Note passage.
  noteId?: string;
  sessionStartsAt?: string | null;
  sectionKey?: string;
  sectionTitle?: string;
  sectionText?: string;
  // Document passage: one page of the read text.
  documentId?: string;
  documentKind?: ExternalDocumentKind;
  pageNumber?: number;
  pageText?: string;
}

// The passage of a transcript reference (F-42 marks): the note's transcript with the quote's range, or only the
// stored quote once the retention rule removed the transcript (purged).
export type TranscriptPassage =
  | { sourceType: "transcript"; noteId: string; quote: string; start: number; end: number; text: string; purged?: false }
  | { sourceType: "transcript"; noteId: string; quote: string; purged: true };

export interface ThemeSuggestion {
  id: string;
  code: string;
  label: string;
}

export interface NoteCandidate {
  appointmentId: string;
  startsAt: string;
  modality: AppointmentModality;
  status: AppointmentStatus;
}

export interface CreateNoteRequest {
  patientId: string;
  appointmentId: string | null;
  format: LiveNoteFormat;
  mode: NoteMode;
  text: string | null;
}

export interface NoteSnapshot {
  status: NoteDetailStatus;
  queuePosition: number;
  failureReason: NoteFailureReason | null;
}

export type ScaleRegime = "available" | "needs_opt_in" | "opted_in" | "unavailable";

export interface InstrumentItem {
  id: string;
  code: string;
  name: string;
  minScore: number;
  maxScore: number;
  regime: ScaleRegime;
  explanation: string;
}

export interface ScaleEntry {
  id: string;
  score: number;
  appliedAt: string;
  sessionId: string | null;
  appointmentStartsAt: string | null;
}

export interface ScaleSeries {
  instrumentId: string;
  code: string;
  name: string;
  minScore: number;
  maxScore: number;
  entries: ScaleEntry[];
}

export type DocumentStatus = "draft" | "signed" | "superseded";
export type DocumentElementOrigin = "system" | "pdf" | "provider";
export type DocumentCheckMode = "blocking" | "advisory";

export interface DocumentElement {
  code: string;
  origin: DocumentElementOrigin;
  label: string;
  hint: string | null;
}

export interface DocumentProhibition {
  code: string;
  byConstruction: boolean;
  confirmationText: string | null;
}

export interface DocumentKindInfo {
  kind: string;
  title: string;
  rulesetVersion: string;
  elements: DocumentElement[];
  prohibitions: DocumentProhibition[];
}

export interface DocumentSummary {
  id: string;
  kind: string;
  title: string;
  status: DocumentStatus;
  createdAt: string;
  signedAt: string | null;
  supersededBy: string | null;
}

export interface DocumentListItem {
  id: string;
  patientId: string;
  patientName: string;
  kind: string;
  title: string;
  status: DocumentStatus;
  createdAt: string;
  signedAt: string | null;
  supersededBy: string | null;
}

export interface DocumentSearchRequest {
  status?: DocumentStatus;
  patientId?: string;
  name?: string;
  page?: number;
}

export interface DocumentSearchResponse {
  items: DocumentListItem[];
  hasMore: boolean;
}

export interface DocumentCheck {
  missingElements: string[];
  missingConfirmations: string[];
  elementsComplete: boolean;
  confirmationsComplete: boolean;
}

export interface DocumentTeamMember {
  name: string;
  category: string;
  registry: string;
  analysis: string;
}

export interface DocumentDetail {
  team: DocumentTeamMember[];
  id: string;
  patientId: string;
  patientName: string;
  kind: string;
  title: string;
  status: DocumentStatus;
  fields: Record<string, string>;
  confirmations: string[];
  check: DocumentCheck;
  mode: DocumentCheckMode;
  createdAt: string;
  signedAt: string | null;
  signedByCrp: string | null;
  supersededBy: string | null;
  exportedAt: string | null;
  providerHasCrp: boolean;
  hasPracticeCity: boolean;
  /** Frozen at signing; null for drafts. */
  signedCity: string | null;
  signedByName: string | null;
  signedPatientName: string | null;
}

export interface RecordScaleRequest {
  instrumentId: string;
  score: number;
  appliedAt: string;
  sessionId: string | null;
}

export type ExternalDocumentKind = "laudo" | "receita" | "exame" | "encaminhamento" | "relatorio_externo" | "outro";
export type ExternalScanStatus = "pending" | "clean" | "infected" | "failed";

export interface ExternalDocumentItem {
  id: string;
  patientId: string;
  patientName: string | null;
  /** Only in the provider-wide search; null in a patient's own list. */
  patientArchived?: boolean | null;
  fileName: string;
  kind: ExternalDocumentKind;
  documentDate: string | null;
  description: string | null;
  scanStatus: ExternalScanStatus;
  byteSize: number;
  uploadedAt: string;
  scannedAt: string | null;
  /** Reading of the text (F-08); null until the scan is clean. */
  readStatus?: ExternalReadStatus | null;
  pendingFacts?: number;
  /** Facts are being extracted right now. */
  extracting?: boolean;
}

export type ExternalReadStatus = "pending" | "reading" | "done" | "failed";
export type FactKind = "issuer" | "registration" | "issue_date" | "icd" | "medication" | "conclusion";
export type FactStatus = "pending" | "confirmed" | "corrected" | "discarded";

export interface DocumentFact {
  id: string;
  kind: FactKind;
  /** As read from the document. */
  value: string;
  correctedValue: string | null;
  page: number | null;
  quote: string | null;
  status: FactStatus;
  excerptRefId: string | null;
  createdAt: string;
  confirmedAt: string | null;
  /** True when a medication record was made from this fact (F-09); absent until the server reports it. */
  recorded?: boolean;
}

export interface DocumentFacts {
  documentId: string;
  readStatus: ExternalReadStatus | null;
  pageCount: number | null;
  pagesTruncated: boolean;
  extracting: boolean;
  facts: DocumentFact[];
}

/** A confirmed or corrected fact of the patient record. `value` is the correction when there is one. */
export interface DeclaredFact {
  id: string;
  documentId: string;
  documentKind: ExternalDocumentKind;
  documentDate: string | null;
  uploadedAt: string;
  kind: FactKind;
  value: string;
  readValue: string;
  corrected: boolean;
  page: number | null;
  quote: string | null;
  excerptRefId: string | null;
  confirmedAt: string | null;
}

export interface ExternalDocumentSearchRequest {
  kind?: ExternalDocumentKind;
  patientId?: string;
  name?: string;
  page?: number;
}

export interface ExternalDocumentSearchResponse {
  items: ExternalDocumentItem[];
  hasMore: boolean;
}

export interface ExternalDocumentUploadInput {
  file: File;
  kind: ExternalDocumentKind;
  documentDate?: string;
  description?: string;
}

// Medication timeline (F-09). Dates are yyyy-MM-dd.
export type MedicationFactAction = "new" | "dose_change" | "stop";

export interface MedicationDraft {
  factId: string;
  value: string;
  quote: string | null;
  page: number | null;
  status: FactStatus;
  recorded: boolean;
  prefill: {
    drug: string | null;
    dose: string | null;
    posology: string | null;
    startedOn: string | null;
    endedOn: string | null;
  };
  activeMatches: {
    id: string;
    treatmentId: string;
    drug: string;
    dose: string | null;
    posology: string | null;
    startedOn: string;
  }[];
}

export interface MedicationFromFactRequest {
  action: MedicationFactAction;
  targetMedicationId?: string;
  drug: string;
  dose?: string;
  posology?: string;
  startedOn: string;
  endedOn?: string;
}

export interface TimelineOrigin {
  kind: "manual" | "document" | "document_deleted" | "intake";
  documentId: string | null;
  // The signed Anamnese note an intake medication came from (kind "intake").
  noteId?: string | null;
  documentKind: ExternalDocumentKind | null;
  documentDate: string | null;
  page: number | null;
  excerptId: string | null;
}

export interface TimelineSegment {
  medicationId: string;
  dose: string | null;
  posology: string | null;
  startedOn: string;
  endedOn: string | null;
  origin: TimelineOrigin;
}

export interface TimelineMedication {
  treatmentId: string;
  drug: string;
  segments: TimelineSegment[];
}

export interface TimelineScale {
  instrumentId: string;
  code: string;
  name: string;
  minScore: number;
  maxScore: number;
  points: { applicationId: string; score: number; appliedOn: string }[];
}

export type AttendanceKind =
  | "attended"
  | "attended_unscheduled"
  | "no_show"
  | "cancelled_provider"
  | "cancelled_patient"
  | "unrecorded";

export interface TimelineAppointment {
  id: string;
  on: string;
  kind: AttendanceKind;
}

export interface PatientTimeline {
  appointments: TimelineAppointment[];
  medications: TimelineMedication[];
  scales: TimelineScale[];
}

export interface AttendanceSummary {
  counts: {
    attended: number;
    attendedUnscheduled: number;
    noShow: number;
    cancelledByProvider: number;
    cancelledByPatient: number;
    unrecorded: number;
  };
  cancellationLeadHours: { median: number; min: number; max: number; count: number } | null;
  intervalDays: { median: number; min: number; max: number; last: number } | null;
  daysSinceLast: number | null;
}

// Retention and compliance panel (F-06): /api/phi/providers/me/compliance, settings/retention, disposal terms.
export interface UnsignedNoteItem {
  noteId: string;
  patientId: string;
  patientName: string;
  createdAt: string;
  ageDays: number;
}

export interface RetentionItem {
  patientId: string;
  patientName: string;
  lastRecordAt: string; // yyyy-MM-dd
  retentionUntil: string; // yyyy-MM-dd
  expired: boolean;
  hasFutureAppointment: boolean;
}

export interface ComplianceDocumentItem {
  documentId: string;
  patientId: string;
  patientName: string;
  kind: string;
  status: "draft" | "signed";
  missing: string[]; // element codes
  createdAt: string;
}

export interface ComplianceSummary {
  unsignedNotes: UnsignedNoteItem[];
  retention: RetentionItem[];
  documents: ComplianceDocumentItem[];
}

export interface RetentionSettings {
  guardYears: number;
  unsignedNoteDays: number;
}

export interface DisposalTerm {
  id: string;
  patientId: string;
  patientName: string;
  createdAt: string;
  periodFrom: string;
  periodTo: string;
  guardYears: number;
  basis: string;
  counts: Record<string, number>;
}

// Case analysis (F-10): signed sessions as columns, theme lanes with the passage that originated each
// occurrence. When "available" is false only the counts are filled (the other members are null/absent).
export interface AnalysisSession {
  noteId: string;
  on: string;
  sessionId?: string | null;
  appointmentId?: string | null;
}

export interface AnalysisOccurrence {
  noteId: string;
  on: string;
  excerptId?: string | null;
  section?: string | null;
  quote?: string | null;
}

export interface AnalysisTheme {
  termId: string;
  code: string;
  label: string;
  parentId?: string | null;
  active: boolean;
  supersededBy: { termId: string; label: string }[];
  occurrences: AnalysisOccurrence[];
}

export interface AnalysisPair {
  a: string;
  b: string;
  sessions: number;
}

export interface CaseAnalysis {
  available: boolean;
  signedSessions: number;
  minimumSessions: number;
  sessions?: AnalysisSession[] | null;
  themes?: AnalysisTheme[] | null;
  cooccurrence?: AnalysisPair[] | null;
  /** Themes recorded repeatedly and not in the last N signed sessions (whole history, F-12). */
  absences?: AnalysisAbsence[] | null;
  absenceSessions?: number;
  /** "Marcadores de fala" (F-47a): per kind, the patient's last value with its baseline; numbers only. */
  speechMarkers?: CaseSpeechMarker[] | null;
}

/** The patient's own earlier mean (last 5 earlier sessions of the same place); null below 3. */
export interface SpeechBaseline {
  mean: number;
  count: number;
}

/** One kind in the case analysis: the last value, its baseline and where it stands (null without a baseline). */
export interface CaseSpeechMarker {
  kind: SpeechMarkerKind;
  noteId: string;
  measuredAt: string;
  value: number;
  place: "in_person" | "online";
  attribution: "channels" | "diarization" | "none";
  thresholdSeconds: number;
  baseline: SpeechBaseline | null;
  direction: SpeechDirection | null;
}

export interface AnalysisAbsence {
  termId: string;
  code: string;
  label: string;
  parentId?: string | null;
  recordedIn: number;
  spanSessions: number;
  firstOn: string;
  lastOn: string;
  sessionsSince: number;
  daysSince: number;
  lastOccurrence: { noteId: string; excerptId?: string | null; section?: string | null; quote?: string | null };
}

export interface AnalysisSettings {
  absenceSessions: number;
}

export interface RecordSearchRequest {
  question: string;
  from?: string;
  to?: string;
  page?: number;
}

export interface RecordSearchPassage {
  noteId: string;
  on: string;
  section: string;
  snippet: string;
  // UTF-16 offsets into snippet, end exclusive. Always empty on theme passages.
  highlights: { start: number; end: number }[];
  excerptId: string | null;
  matchedBy: "text" | "theme";
  term: { termId: string; label: string } | null;
}

export interface RecordSearchResult {
  passages: RecordSearchPassage[];
  total: number;
  order: "chronological" | "earliest" | "latest";
  page: number;
  pageSize: number;
}

export type ShareBlockedReason = "not_signed" | "document_superseded" | "archived";
export type DisclosureObtainedVia = "verbal_session" | "signed_term" | "in_writing";
export type ShareLinkStatus = "active" | "revoked" | "blocked" | "expired" | "capped";
export type ShareAccessOutcome = "opened" | "bad_password" | "expired" | "revoked" | "cap_reached" | "blocked";

export interface ShareAccessItem {
  at: string;
  outcome: ShareAccessOutcome;
  userAgent: string | null;
}

export interface ShareLinkItem {
  id: string;
  status: ShareLinkStatus;
  createdAt: string;
  expiresAt: string;
  viewCap: number | null;
  viewsUsed: number;
  downloadEnabled: boolean;
  revokedAt: string | null;
  blockedAt: string | null;
  /** Every access on record; `accesses` holds only the newest 100. */
  accessCount: number;
  /** Newest first. */
  accesses: ShareAccessItem[];
}

export interface DisclosureAuthorizationItem {
  id: string;
  recipientName: string;
  recipientRole: string;
  purpose: string;
  authorizedAt: string;
  obtainedVia: DisclosureObtainedVia;
  hasTerm: boolean;
  links: ShareLinkItem[];
}

export interface DocumentShares {
  documentId: string;
  canShare: boolean;
  blockedReason: ShareBlockedReason | null;
  /** Set when a newer version of the document exists. */
  supersededBy: string | null;
  authorizations: DisclosureAuthorizationItem[];
}

/** One link in the provider's overview across documents (GET providers/me/shares). */
export interface ShareOverviewItem {
  linkId: string;
  documentId: string;
  documentKind: string;
  signedAt: string;
  patientId: string;
  patientName: string;
  recipientName: string;
  recipientRole: string;
  purpose: string;
  createdAt: string;
  expiresAt: string;
  status: ShareLinkStatus;
  viewsUsed: number;
  viewCap: number | null;
  downloadEnabled: boolean;
  accessCount: number;
  lastAccessAt: string | null;
  /** The document has been corrected since: the link still shows this version. */
  newerVersionExists: boolean;
}

export interface ShareOverviewPage {
  items: ShareOverviewItem[];
  total: number;
  page: number;
  pageSize: number;
}

export interface DisclosureAuthorizationInput {
  recipientName: string;
  recipientRole: string;
  purpose: string;
  /** yyyy-MM-dd */
  authorizedAt: string;
  obtainedVia: DisclosureObtainedVia;
  term: File | null;
}

export interface CreateShareLinkRequest {
  authorizationId: string;
  expiresInDays: number;
  viewCap: number | null;
  downloadEnabled: boolean;
}

/** The only place the link and its password exist in clear: keep it out of any cache. */
export interface CreatedShareLink {
  id: string;
  url: string;
  password: string;
  expiresAt: string;
  viewCap: number | null;
  downloadEnabled: boolean;
}

export interface SharedDocument {
  blob: Blob;
  /** File name for the download button; null when the provider did not allow downloading. */
  downloadName: string | null;
}

// Document integrity hash chain (design/specs/2026-11-03-integrity-chain-design.md).
export type IntegrityStatus = "intact" | "content_changed" | "chain_broken" | "unsealed" | "discarded";

export interface RecordIntegrity {
  status: IntegrityStatus;
  sealedAt: string | null; // ISO instant
  retroactive: boolean;
  anchored: boolean;
}

export interface IntegritySummary {
  totalSeals: number;
  discarded: number;
  // subjectType is null for sequence_gap and anchor_invalid (the problem is at a chain position, not a record).
  firstProblem: { sequence: number; subjectType: string | null; kind: string } | null;
  lastAnchor: { sequence: number; anchoredAt: string; tsaUrl: string } | null;
  verifiedAt: string;
}

// Structured intake (F-31, design/specs/2026-11-12-structured-intake-design.md §4).
export type IntakeAnswerType = "text" | "number" | "date" | "boolean" | "choice";
export type IntakeTargetField =
  | "patient.dateOfBirth"
  | "patient.phone"
  | "patient.contactEmail"
  | "medication"
  | "diagnosis"
  | "plan.objective";
export const INTAKE_ANSWER_TYPES: IntakeAnswerType[] = ["text", "number", "date", "boolean", "choice"];
export const INTAKE_TARGET_FIELDS: IntakeTargetField[] = [
  "patient.dateOfBirth",
  "patient.phone",
  "patient.contactEmail",
  "medication",
  "diagnosis",
  "plan.objective",
];

export interface IntakeQuestion {
  id: string;
  key: string;
  label: string;
  helpText: string | null;
  answerType: IntakeAnswerType;
  choices: string[] | null;
  required: boolean;
  targetField: IntakeTargetField | null;
  disabled: boolean;
  position: number;
}

export interface IntakeSection {
  key: string;
  title: string;
  questions: IntakeQuestion[];
}

export interface IntakeTemplateSummary {
  id: string;
  name: string;
  version: string;
  isDefault: boolean;
  basedOnTemplateId: string | null;
  archived: boolean;
  inUse: boolean;
}

export interface IntakeTemplateList {
  defaultTemplateId: string;
  templates: IntakeTemplateSummary[];
}

export interface IntakeTemplateDetail extends IntakeTemplateSummary {
  sections: IntakeSection[];
}

export interface IntakeTemplateQuestionInput {
  key: string;
  sectionKey: string;
  sectionTitle: string;
  label: string;
  helpText: string | null;
  answerType: IntakeAnswerType;
  choices: string[] | null;
  required: boolean;
  targetField: IntakeTargetField | null;
  disabled: boolean;
}

export interface UpdateIntakeTemplateRequest {
  name?: string;
  questions: IntakeTemplateQuestionInput[];
}

export type IntakeStatus = "draft" | "signed";

export interface IntakeListItem {
  id: string;
  status: IntakeStatus;
  createdAt: string;
  signedAt: string | null;
  noteId: string | null;
  pendingTransfers: number;
}

export interface IntakeAnswer {
  questionId: string;
  answer: string;
  updatedAt: string;
}

export interface IntakeDetail {
  id: string;
  patientId: string;
  status: IntakeStatus;
  createdAt: string;
  updatedAt: string;
  signedAt: string | null;
  noteId: string | null;
  noteStatus: string | null;
  pendingTransfers: number;
  template: { id: string; name: string; version: string };
  sections: IntakeSection[];
  answers: IntakeAnswer[];
}

export interface IntakeAnswerInput {
  questionId: string;
  answer: string | null;
}

export type IntakeTransferStatus = "pending" | "confirmed" | "ignored";

export interface IntakeTransfer {
  id: string;
  questionId: string;
  questionLabel: string;
  sectionKey: string;
  targetField: IntakeTargetField;
  value: string;
  currentValue: string | null;
  status: IntakeTransferStatus;
  decidedAt: string | null;
  resultId: string | null;
}

// Safety plan (design/specs/2026-12-12-safety-plan-design.md §4). Dates are "yyyy-MM-dd", instants ISO with offset.
export interface SafetyPlanContact {
  name: string;
  phone: string | null;
  note: string | null;
}

export interface SafetyPlan {
  id: string;
  version: number;
  status: "draft" | "signed" | "superseded";
  warningSigns: string;
  copingStrategies: string;
  contacts: SafetyPlanContact[];
  meansRestriction: string;
  reviewOn: string | null;
  signedAt: string | null;
  signedByName: string | null;
  signedByCrp: string | null;
  supersededAt: string | null;
  reviewOverdue: boolean;
}

export interface SafetyPlanHistoryItem {
  id: string;
  version: number;
  signedAt: string | null;
  supersededAt: string | null;
}

export interface SafetyPlanOverview {
  current: SafetyPlan | null;
  draft: SafetyPlan | null;
  history: SafetyPlanHistoryItem[];
}

export interface SafetyPlanDraftInput {
  warningSigns: string;
  copingStrategies: string;
  contacts: SafetyPlanContact[];
  meansRestriction: string;
  reviewOn: string | null;
}
