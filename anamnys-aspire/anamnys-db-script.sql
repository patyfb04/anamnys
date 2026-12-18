CREATE EXTENSION IF NOT EXISTS btree_gist;
CREATE EXTENSION IF NOT EXISTS unaccent;
CREATE TEXT SEARCH CONFIGURATION anamnys_pt (COPY = portuguese);
ALTER TEXT SEARCH CONFIGURATION anamnys_pt ALTER MAPPING FOR hword, hword_part, word WITH unaccent, portuguese_stem;
CREATE TABLE "AccessLogs" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"ActorType" text NOT NULL,
	"Actor" text NOT NULL,
	"Scope" text NOT NULL,
	"TicketRef" text,
	"AuthorizedAt" timestamp with time zone,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "AccessLogs_ActorType_ck" CHECK (("ActorType" = ANY (ARRAY['provider'::text, 'patient'::text, 'staff'::text, 'system'::text])))
);
CREATE TABLE "AccountExports" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"RequestedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"CompletedAt" timestamp with time zone,
	"ObjectKey" text,
	"Format" text DEFAULT 'zip' NOT NULL,
	"Scope" text DEFAULT 'full' NOT NULL,
	"Status" text DEFAULT 'queued' NOT NULL,
	"FailureReason" text,
	"SizeBytes" bigint,
	"ExpiredAt" timestamp with time zone,
	CONSTRAINT "AccountExports_Status_ck" CHECK (("Status" = ANY (ARRAY['queued'::text, 'running'::text, 'done'::text, 'failed'::text, 'expired'::text]))),
	CONSTRAINT "AccountExports_Completed_ck" CHECK ((("CompletedAt" IS NOT NULL) = ("Status" = ANY (ARRAY['done'::text, 'expired'::text])))),
	CONSTRAINT "AccountExports_ObjectKey_ck" CHECK ((("ObjectKey" IS NULL) OR ("Status" = 'done')))
);
CREATE TABLE "AppointmentConfirmations" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"AppointmentId" uuid NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ExpiresAt" timestamp with time zone NOT NULL,
	"DeadlineAt" timestamp with time zone,
	"ConfirmedAt" timestamp with time zone,
	"ConfirmedBy" text,
	"ClosedAt" timestamp with time zone,
	CONSTRAINT "AppointmentConfirmations_ConfirmedBy_ck" CHECK ((("ConfirmedBy" IS NULL) = ("ConfirmedAt" IS NULL)) AND (("ConfirmedBy" IS NULL) OR ("ConfirmedBy" = ANY (ARRAY['patient'::text, 'provider'::text])))),
	CONSTRAINT "AppointmentConfirmations_Closed_ck" CHECK (("ConfirmedAt" IS NULL) OR ("ClosedAt" IS NULL))
);
CREATE TABLE "AppointmentConfirmationTokens" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ConfirmationId" uuid NOT NULL,
	"TokenHash" bytea NOT NULL CONSTRAINT "AppointmentConfirmationTokens_TokenHash_key" UNIQUE,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE "Appointments" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"SeriesId" uuid,
	"SessionId" uuid,
	"HoldId" uuid,
	"OfferingId" uuid,
	"ConnectionId" uuid,
	"StartsAt" timestamp with time zone NOT NULL,
	"EndsAt" timestamp with time zone NOT NULL,
	"Timezone" text DEFAULT 'America/Sao_Paulo' NOT NULL,
	"Modality" text DEFAULT 'online' NOT NULL,
	"Status" text DEFAULT 'scheduled' NOT NULL,
	"CreatedBy" text DEFAULT 'provider' NOT NULL,
	"PriceCentsSnapshot" integer,
	"OverridesSeries" boolean DEFAULT false NOT NULL,
	"ExternalEventId" text,
	"CancelledAt" timestamp with time zone,
	"CancelledBy" text,
	"CancellationReason" text,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"Slot" tstzrange GENERATED ALWAYS AS (CASE WHEN "Status" <> 'cancelled' THEN tstzrange("StartsAt", "EndsAt", '[)') END) STORED,
	CONSTRAINT "Appointments_Cancel_ck" CHECK ((("Status" = 'cancelled'::text) = ("CancelledAt" IS NOT NULL))),
	CONSTRAINT "Appointments_CancelledBy_ck" CHECK ((("CancelledBy" IS NULL) OR ("CancelledBy" = ANY (ARRAY['provider'::text, 'patient'::text, 'system'::text])))),
	CONSTRAINT "Appointments_CreatedBy_ck" CHECK (("CreatedBy" = ANY (ARRAY['provider'::text, 'patient'::text]))),
	CONSTRAINT "Appointments_no_overlap" UNIQUE ("ProviderId", "Slot" WITHOUT OVERLAPS),
	CONSTRAINT "Appointments_Price_ck" CHECK ((("PriceCentsSnapshot" IS NULL) OR ("PriceCentsSnapshot" >= 0))),
	CONSTRAINT "Appointments_Range_ck" CHECK (("EndsAt" > "StartsAt")),
	CONSTRAINT "Appointments_Status_ck" CHECK (("Status" = ANY (ARRAY['scheduled'::text, 'confirmed'::text, 'attended'::text, 'cancelled'::text, 'no_show'::text])))
);
CREATE TABLE "AppointmentSeries" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"RecurrenceRule" text NOT NULL,
	"StartsOn" date NOT NULL,
	"EndsOn" date,
	"DefaultMinutes" integer DEFAULT 50 NOT NULL,
	"DefaultModality" text DEFAULT 'online' NOT NULL,
	"CancelledAt" timestamp with time zone,
	CONSTRAINT "AppointmentSeries_Modality_ck" CHECK (("DefaultModality" = ANY (ARRAY['presencial'::text, 'online'::text])))
);
CREATE TABLE "AudioDestructionLogs" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"SessionId" uuid NOT NULL,
	"DestroyedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"Outcome" text NOT NULL,
	CONSTRAINT "AudioDestructionLogs_Outcome_ck" CHECK (("Outcome" = ANY (ARRAY['transcribed'::text, 'failed'::text])))
);
CREATE TABLE "AuditEntries" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"NoteId" uuid,
	"DocumentId" uuid,
	"ActorId" uuid,
	"Action" text NOT NULL,
	"FieldChanged" text,
	"PreviousValue" text,
	"NewValue" text,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text]))))
);
CREATE TABLE "AvailabilityExceptions" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"StartsAt" timestamp with time zone NOT NULL,
	"EndsAt" timestamp with time zone NOT NULL,
	"AllDay" boolean DEFAULT false NOT NULL,
	"Kind" text DEFAULT 'block' NOT NULL,
	"Reason" text,
	CONSTRAINT "AvailabilityExceptions_Kind_ck" CHECK (("Kind" = ANY (ARRAY['block'::text, 'vacation'::text, 'holiday'::text]))),
	CONSTRAINT "AvailabilityExceptions_Range_ck" CHECK (("EndsAt" > "StartsAt"))
);
CREATE TABLE "AvailabilityRules" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Weekday" integer NOT NULL,
	"StartsAtTime" time NOT NULL,
	"EndsAtTime" time NOT NULL,
	"SlotMinutes" integer DEFAULT 50 NOT NULL,
	"EffectiveFrom" date NOT NULL,
	"EffectiveTo" date,
	"Timezone" text DEFAULT 'America/Sao_Paulo' NOT NULL,
	CONSTRAINT "AvailabilityRules_Range_ck" CHECK ((("EffectiveTo" IS NULL) OR ("EffectiveTo" >= "EffectiveFrom"))),
	CONSTRAINT "AvailabilityRules_Slot_ck" CHECK (("SlotMinutes" > 0)),
	CONSTRAINT "AvailabilityRules_Time_ck" CHECK (("EndsAtTime" > "StartsAtTime")),
	CONSTRAINT "AvailabilityRules_Weekday_ck" CHECK ((("Weekday" >= 0) AND ("Weekday" <= 6)))
);
CREATE TABLE "BillingCodes" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"NoteId" uuid NOT NULL,
	"System" integer DEFAULT 2 NOT NULL,
	"ProcedureCode" text NOT NULL,
	"DiagnosisCode" text,
	"Description" text,
	"Confidence" numeric(4, 3),
	"DenialRisk" integer,
	"Modifiers" text[] DEFAULT '{}' NOT NULL,
	"ConfirmedBy" uuid,
	"ConfirmedAt" timestamp with time zone,
	CONSTRAINT "BillingCodes_DenialRisk_ck" CHECK ((("DenialRisk" IS NULL) OR (("DenialRisk" >= 0) AND ("DenialRisk" <= 100))))
);
CREATE TABLE "BookingHolds" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid,
	"StartsAt" timestamp with time zone NOT NULL,
	"EndsAt" timestamp with time zone NOT NULL,
	"ExpiresAt" timestamp with time zone NOT NULL,
	"CreatedBy" text DEFAULT 'patient' NOT NULL,
	"ConvertedAppointmentId" uuid,
	"ReleasedAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"Slot" tstzrange GENERATED ALWAYS AS (CASE WHEN "ReleasedAt" IS NULL THEN tstzrange("StartsAt", "EndsAt", '[)') END) STORED,
	CONSTRAINT "BookingHolds_CreatedBy_ck" CHECK (("CreatedBy" = ANY (ARRAY['provider'::text, 'patient'::text]))),
	CONSTRAINT "BookingHolds_no_overlap" UNIQUE ("ProviderId", "Slot" WITHOUT OVERLAPS),
	CONSTRAINT "BookingHolds_Range_ck" CHECK (("EndsAt" > "StartsAt"))
);
CREATE TABLE "BookingPolicies" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL CONSTRAINT "BookingPolicies_ProviderId_key" UNIQUE,
	"MinLeadHours" integer DEFAULT 24 NOT NULL,
	"MaxHorizonDays" integer DEFAULT 60 NOT NULL,
	"CancelLeadHours" integer DEFAULT 24 NOT NULL,
	"RescheduleLeadHours" integer DEFAULT 24 NOT NULL,
	"MaxOpenAppointments" integer DEFAULT 4 NOT NULL,
	"AllowNewPatients" boolean DEFAULT false NOT NULL,
	"AutoCancelMode" text DEFAULT 'after_email' NOT NULL,
	"AutoCancelHours" integer DEFAULT 1 NOT NULL,
	"RequiresConfirmation" boolean DEFAULT true NOT NULL,
	CONSTRAINT "BookingPolicies_Windows_ck" CHECK ((("MinLeadHours" >= 0) AND ("MaxHorizonDays" > 0) AND ("CancelLeadHours" >= 0) AND ("RescheduleLeadHours" >= 0) AND ("MaxOpenAppointments" > 0))),
	CONSTRAINT "BookingPolicies_AutoCancel_ck" CHECK (("AutoCancelMode" = ANY (ARRAY['off'::text, 'after_email'::text, 'before_session'::text])) AND ("AutoCancelHours" >= 1) AND ("AutoCancelHours" <= 168))
);
CREATE TABLE "BreakGlassGrants" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"StaffId" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"TicketRef" text NOT NULL,
	"Reason" text NOT NULL,
	"AuthorizedBy" uuid NOT NULL,
	"AuthorizedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ExpiresAt" timestamp with time zone NOT NULL,
	"RevokedAt" timestamp with time zone,
	CONSTRAINT "BreakGlassGrants_TwoPerson_ck" CHECK (("AuthorizedBy" <> "StaffId")),
	CONSTRAINT "BreakGlassGrants_Window_ck" CHECK (("ExpiresAt" > "AuthorizedAt"))
);
CREATE TABLE "CalendarConnections" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL CONSTRAINT "CalendarConnections_ProviderId_key" UNIQUE,
	"AccountEmail" text NOT NULL,
	"RefreshToken" text NOT NULL,
	"SyncToken" text,
	"ChannelId" text,
	"ChannelResourceId" text,
	"ChannelExpiresAt" timestamp with time zone,
	"Direction" text DEFAULT 'two_way' NOT NULL,
	"ConnectedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"RevokedAt" timestamp with time zone,
	CONSTRAINT "CalendarConnections_Direction_ck" CHECK (("Direction" = ANY (ARRAY['push_only'::text, 'two_way'::text])))
);
CREATE TABLE "ClinicalDocuments" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"NoteId" uuid,
	"Kind" text NOT NULL,
	"Body" text DEFAULT '' NOT NULL,
	"SignedAt" timestamp with time zone,
	"RetentionUntil" date,
	"SupersededBy" uuid,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"Fields" jsonb DEFAULT '{}' NOT NULL,
	"Confirmations" jsonb DEFAULT '[]' NOT NULL,
	"Team" jsonb DEFAULT '[]'::jsonb NOT NULL,
	"RulesetId" uuid,
	"SignedByCrp" text,
	"SignedCity" text,
	"SignedByName" text,
	"SignedPatientName" text,
	"PdfObjectKey" text,
	"PdfSha256" text,
	"ExportedAt" timestamp with time zone,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "ClinicalDocuments_Signed_ck" CHECK ((("SignedAt" IS NULL) = ("SignedByCrp" IS NULL) AND ("SignedAt" IS NULL) = ("SignedCity" IS NULL) AND ("SignedAt" IS NULL) = ("SignedByName" IS NULL) AND ("SignedAt" IS NULL) = ("SignedPatientName" IS NULL))),
	CONSTRAINT "ClinicalDocuments_Pdf_ck" CHECK ((("PdfObjectKey" IS NULL AND "PdfSha256" IS NULL AND "ExportedAt" IS NULL) OR ("PdfObjectKey" IS NOT NULL AND "PdfSha256" IS NOT NULL AND "ExportedAt" IS NOT NULL AND "SignedAt" IS NOT NULL))),
	CONSTRAINT "ClinicalDocuments_Kind_ck" CHECK (("Kind" = ANY (ARRAY['declaracao'::text, 'atestado'::text, 'relatorio'::text, 'relatorio_multiprofissional'::text, 'laudo'::text, 'parecer'::text]))),
	CONSTRAINT "ClinicalDocuments_Team_array" CHECK (jsonb_typeof("Team") = 'array')
);
CREATE TABLE "ConformityChecks" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"DocumentId" uuid NOT NULL,
	"RulesetId" uuid NOT NULL,
	"MissingElements" jsonb DEFAULT '[]' NOT NULL,
	"ForbiddenFound" jsonb DEFAULT '[]' NOT NULL,
	"Mode" text DEFAULT 'advisory' NOT NULL,
	"Passed" boolean NOT NULL,
	"CheckedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "ConformityChecks_Mode_ck" CHECK (("Mode" = ANY (ARRAY['blocking'::text, 'advisory'::text])))
);
CREATE TABLE "ConformityRulesets" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"DocumentKind" text NOT NULL,
	"Version" text NOT NULL,
	"Elements" jsonb NOT NULL,
	"Prohibitions" jsonb DEFAULT '[]' NOT NULL,
	"SourceRef" text DEFAULT 'Res. CFP 006/2019' NOT NULL,
	"ArticleRef" text,
	"EffectiveFrom" date NOT NULL,
	CONSTRAINT "ConformityRulesets_Kind_Version_key" UNIQUE("DocumentKind","Version"),
	CONSTRAINT "ConformityRulesets_Elements_ck" CHECK ((jsonb_typeof("Elements") = 'array'::text)),
	CONSTRAINT "ConformityRulesets_Kind_ck" CHECK (("DocumentKind" = ANY (ARRAY['declaracao'::text, 'atestado'::text, 'relatorio'::text, 'relatorio_multiprofissional'::text, 'laudo'::text, 'parecer'::text]))),
	CONSTRAINT "ConformityRulesets_Prohibitions_ck" CHECK ((jsonb_typeof("Prohibitions") = 'array'::text))
);
CREATE TABLE "ConsentEvents" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ConsentId" uuid NOT NULL,
	"FromState" text NOT NULL,
	"ToState" text NOT NULL,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	"ActorId" uuid,
	"Reason" text
);
CREATE TABLE "ContactMessages" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"FullName" text NOT NULL,
	"Email" text NOT NULL,
	"Phone" text,
	"Message" text NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE "DenialFlags" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"GuideId" uuid NOT NULL,
	"RuleKey" text NOT NULL,
	"Message" text NOT NULL,
	"RaisedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"DismissedAt" timestamp with time zone
);
CREATE TABLE "Denials" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"GuideId" uuid NOT NULL,
	"ReasonCode" text NOT NULL,
	"ReasonText" text,
	"ReceivedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ResolvedAt" timestamp with time zone
);
CREATE TABLE "DisclosureAuthorizations" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"DocumentId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"RecipientName" text NOT NULL,
	"RecipientRole" text NOT NULL,
	"Purpose" text NOT NULL,
	"AuthorizedAt" timestamp with time zone NOT NULL,
	"RecordedBy" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"ObtainedVia" text NOT NULL,
	"TermObjectKey" text,
	"ConfirmedAt" timestamp with time zone NOT NULL,
	CONSTRAINT "DisclosureAuthorizations_ObtainedVia_ck" CHECK (("ObtainedVia" = ANY (ARRAY['verbal_session'::text, 'signed_term'::text, 'in_writing'::text])))
);
CREATE TABLE "DisposalRecords" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"DocumentId" uuid,
	"DisposedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"TermObjectKey" text,
	"PerformedBy" uuid
);
CREATE TABLE "DisposalTerms" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ObjectKey" text NOT NULL,
	"PeriodFrom" date NOT NULL,
	"PeriodTo" date NOT NULL,
	"GuardYears" integer NOT NULL,
	"Basis" text NOT NULL,
	"Counts" jsonb DEFAULT '{}'::jsonb NOT NULL,
	"RetentionUntil" date NOT NULL,
	CONSTRAINT "DisposalTerms_PatientId_key" UNIQUE("PatientId"),
	CONSTRAINT "DisposalTerms_Period_ck" CHECK (("PeriodFrom" <= "PeriodTo")),
	CONSTRAINT "DisposalTerms_GuardYears_ck" CHECK (("GuardYears" >= 5)),
	CONSTRAINT "DisposalTerms_Counts_ck" CHECK ((jsonb_typeof("Counts") = 'object'::text))
);
CREATE TABLE "Dossiers" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"GeneratedAt" timestamp with time zone,
	"ObjectKey" text,
	"Manifest" jsonb,
	"IntegrityVerified" boolean DEFAULT false NOT NULL,
	"ProviderId" uuid NOT NULL,
	"Number" integer NOT NULL,
	"Status" text DEFAULT 'queued' NOT NULL,
	"Reason" text NOT NULL,
	"ReasonNote" text,
	"PeriodFrom" date,
	"PeriodTo" date,
	"RequestedAt" timestamp with time zone NOT NULL,
	"ExpiresAt" timestamp with time zone,
	"ExpiredAt" timestamp with time zone,
	"SizeBytes" bigint,
	"ZipSha256" text,
	"AnchorToken" bytea,
	"AnchoredAt" timestamp with time zone,
	"FailureReason" text,
	CONSTRAINT "Dossiers_Provider_Number_key" UNIQUE("ProviderId","Number"),
	CONSTRAINT "Dossiers_Number_ck" CHECK (("Number" >= 1)),
	CONSTRAINT "Dossiers_Status_ck" CHECK (("Status" = ANY (ARRAY['queued'::text, 'running'::text, 'done'::text, 'failed'::text, 'expired'::text]))),
	CONSTRAINT "Dossiers_Reason_ck" CHECK (("Reason" = ANY (ARRAY['crp'::text, 'court'::text, 'patient_request'::text, 'other'::text]))),
	CONSTRAINT "Dossiers_ReasonNote_ck" CHECK (((("Reason" = 'other'::text) = ("ReasonNote" IS NOT NULL)) AND (("ReasonNote" IS NULL) OR ((char_length("ReasonNote") >= 1) AND (char_length("ReasonNote") <= 200))))),
	CONSTRAINT "Dossiers_Period_ck" CHECK ((("PeriodFrom" IS NULL) OR ("PeriodTo" IS NULL) OR ("PeriodFrom" <= "PeriodTo"))),
	CONSTRAINT "Dossiers_Generated_ck" CHECK ((("GeneratedAt" IS NOT NULL) = ("Status" = ANY (ARRAY['done'::text, 'expired'::text])))),
	CONSTRAINT "Dossiers_ObjectKey_ck" CHECK ((("ObjectKey" IS NULL) OR ("Status" = 'done'::text))),
	CONSTRAINT "Dossiers_FailureReason_ck" CHECK ((("FailureReason" IS NULL) OR ("FailureReason" = ANY (ARRAY['dossier_error'::text, 'interrupted'::text]))))
);
CREATE TABLE "ExcerptRefs" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"SourceType" text NOT NULL,
	"SourceId" uuid NOT NULL,
	"OffsetStart" integer,
	"OffsetEnd" integer,
	"DatedAt" timestamp with time zone NOT NULL,
	"ProviderId" uuid NOT NULL,
	"SectionKey" text,
	"Quote" text,
	"Kind" text NOT NULL,
	"PageNumber" integer,
	CONSTRAINT "ExcerptRefs_Offsets_ck" CHECK ((("OffsetEnd" IS NULL) OR ("OffsetStart" IS NULL) OR ("OffsetEnd" >= "OffsetStart"))),
	CONSTRAINT "ExcerptRefs_SourceType_ck" CHECK (("SourceType" = ANY (ARRAY['note'::text, 'transcript'::text, 'document'::text]))),
	CONSTRAINT "ExcerptRefs_Kind_ck" CHECK (("Kind" = ANY (ARRAY['exact'::text, 'section'::text]))),
	CONSTRAINT "ExcerptRefs_Exact_ck" CHECK (((("Kind" = 'exact') AND ("OffsetStart" IS NOT NULL) AND ("OffsetEnd" IS NOT NULL) AND ("Quote" IS NOT NULL)) OR (("Kind" = 'section') AND ("OffsetStart" IS NULL) AND ("OffsetEnd" IS NULL)))),
	CONSTRAINT "ExcerptRefs_Quote_ck" CHECK ((("Quote" IS NULL) OR (char_length("Quote") <= 200))),
	CONSTRAINT "ExcerptRefs_NoteSection_ck" CHECK ((("SourceType" <> 'note') OR ("SectionKey" IS NOT NULL))),
	CONSTRAINT "ExcerptRefs_DocumentPage_ck" CHECK (((("SourceType" <> 'document') AND ("PageNumber" IS NULL)) OR (("SourceType" = 'document') AND ("PageNumber" IS NOT NULL) AND ("PageNumber" >= 1))))
);
CREATE TABLE "ExternalDocuments" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"Filename" text NOT NULL,
	"MimeType" text NOT NULL,
	"ObjectKey" text CONSTRAINT "ExternalDocuments_ObjectKey_key" UNIQUE,
	"ByteSize" bigint NOT NULL,
	"ScanStatus" text DEFAULT 'pending' NOT NULL,
	"UploadedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"Kind" text NOT NULL,
	"DocumentDate" date,
	"Description" text,
	"ScannedAt" timestamp with time zone,
	"ScanAttempts" integer DEFAULT 0 NOT NULL,
	"DeletedAt" timestamp with time zone,
	"ReadStatus" text,
	"ReadAttempts" integer DEFAULT 0 NOT NULL,
	"ReadAt" timestamp with time zone,
	"PageCount" integer,
	"PagesTruncated" boolean DEFAULT false NOT NULL,
	"ExtractAttempts" integer DEFAULT 0 NOT NULL,
	CONSTRAINT "ExternalDocuments_ScanStatus_ck" CHECK (("ScanStatus" = ANY (ARRAY['pending'::text, 'clean'::text, 'infected'::text, 'failed'::text]))),
	CONSTRAINT "ExternalDocuments_Kind_ck" CHECK (("Kind" = ANY (ARRAY['laudo'::text, 'receita'::text, 'exame'::text, 'encaminhamento'::text, 'relatorio_externo'::text, 'outro'::text]))),
	CONSTRAINT "ExternalDocuments_Description_ck" CHECK ((("Description" IS NULL) OR (char_length("Description") <= 200))),
	CONSTRAINT "ExternalDocuments_ObjectKey_ck" CHECK ((("ObjectKey" IS NOT NULL) OR ("ScanStatus" = 'infected') OR ("DeletedAt" IS NOT NULL))),
	CONSTRAINT "ExternalDocuments_ReadStatus_ck" CHECK ((("ReadStatus" IS NULL) OR ("ReadStatus" = ANY (ARRAY['pending'::text, 'reading'::text, 'done'::text, 'failed'::text])))),
	CONSTRAINT "ExternalDocuments_ReadClean_ck" CHECK ((("ReadStatus" IS NULL) OR ("ScanStatus" = 'clean'))),
	CONSTRAINT "ExternalDocuments_PageCount_ck" CHECK ((("PageCount" IS NULL) OR ("PageCount" >= 0)))
);
CREATE TABLE "ExternalDocumentPages" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ExternalDocumentId" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"PageNumber" integer NOT NULL,
	"Text" text NOT NULL,
	"FromOcr" boolean DEFAULT false NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "ExternalDocumentPages_Document_Page_key" UNIQUE ("ExternalDocumentId","PageNumber"),
	CONSTRAINT "ExternalDocumentPages_PageNumber_ck" CHECK (("PageNumber" >= 1))
);
CREATE TABLE "ExtractedFacts" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ExternalDocumentId" uuid NOT NULL,
	"Kind" text NOT NULL,
	"Value" text NOT NULL,
	"CorrectedValue" text,
	"PageRef" integer,
	"ExcerptRefId" uuid,
	"ConfirmedBy" uuid,
	"ConfirmedAt" timestamp with time zone,
	"ProviderId" uuid NOT NULL,
	"Status" text DEFAULT 'pending' NOT NULL,
	"Quote" text,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"DiscardedAt" timestamp with time zone,
	CONSTRAINT "ExtractedFacts_Kind_ck" CHECK (("Kind" = ANY (ARRAY['issuer'::text, 'registration'::text, 'issue_date'::text, 'icd'::text, 'medication'::text, 'conclusion'::text]))),
	CONSTRAINT "ExtractedFacts_Status_ck" CHECK (("Status" = ANY (ARRAY['pending'::text, 'confirmed'::text, 'corrected'::text, 'discarded'::text]))),
	CONSTRAINT "ExtractedFacts_Corrected_ck" CHECK ((("Status" <> 'corrected') OR ("CorrectedValue" IS NOT NULL))),
	CONSTRAINT "ExtractedFacts_Reviewed_ck" CHECK ((("Status" <> ALL (ARRAY['confirmed'::text, 'corrected'::text])) OR (("ConfirmedBy" IS NOT NULL) AND ("ConfirmedAt" IS NOT NULL)))),
	CONSTRAINT "ExtractedFacts_Discarded_ck" CHECK ((("Status" <> 'discarded') OR ("DiscardedAt" IS NOT NULL)))
);
CREATE TABLE "FocusAreas" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"Code" text NOT NULL CONSTRAINT "FocusAreas_Code_key" UNIQUE,
	"Label" text NOT NULL,
	"ParentId" uuid,
	"VocabularyVersion" text DEFAULT '1' NOT NULL,
	"Active" boolean DEFAULT true NOT NULL
);
CREATE TABLE "FollowUpItems" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"NoteId" uuid,
	"Description" text NOT NULL,
	"ResolvedAt" timestamp with time zone,
	"ResolvedNoteId" uuid,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ProviderId" uuid NOT NULL,
	"ExcerptRefId" uuid,
	"ResolvedById" uuid
);
CREATE TABLE "Instruments" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"Code" text NOT NULL CONSTRAINT "Instruments_Code_key" UNIQUE,
	"Name" text NOT NULL,
	"ItemCount" integer,
	"MinScore" integer DEFAULT 0 NOT NULL,
	"MaxScore" integer NOT NULL,
	"SatepsiStatus" text DEFAULT 'sem_classificacao' NOT NULL,
	"SatepsiCheckedOn" date,
	"LicenseMode" text DEFAULT 'proprietario' NOT NULL,
	"MayRenderItems" boolean DEFAULT false NOT NULL,
	"SourceRef" text,
	"StatusExplanation" text NOT NULL,
	"Enabled" boolean DEFAULT false NOT NULL,
	"Version" text DEFAULT '1' NOT NULL,
	CONSTRAINT "Instruments_Checked_ck" CHECK ((("SatepsiStatus" = 'sem_classificacao'::text) OR ("SatepsiCheckedOn" IS NOT NULL))),
	CONSTRAINT "Instruments_Enabled_ck" CHECK ((("Enabled" = false) OR ("SatepsiStatus" = ANY (ARRAY['nao_privativo'::text, 'favoravel'::text])))),
	CONSTRAINT "Instruments_Explanation_ck" CHECK ((length(TRIM(BOTH FROM "StatusExplanation")) > 20)),
	CONSTRAINT "Instruments_License_ck" CHECK (("LicenseMode" = ANY (ARRAY['livre'::text, 'dominio_publico'::text, 'autorizacao_necessaria'::text, 'proprietario'::text, 'vedado_digital'::text]))),
	CONSTRAINT "Instruments_Range_ck" CHECK (("MaxScore" > "MinScore")),
	CONSTRAINT "Instruments_Render_ck" CHECK ((("MayRenderItems" = false) OR (("LicenseMode" = ANY (ARRAY['livre'::text, 'dominio_publico'::text])) AND ("SatepsiStatus" = ANY (ARRAY['nao_privativo'::text, 'favoravel'::text]))))),
	CONSTRAINT "Instruments_Satepsi_ck" CHECK (("SatepsiStatus" = ANY (ARRAY['nao_privativo'::text, 'favoravel'::text, 'desfavoravel'::text, 'nao_avaliado'::text, 'sem_classificacao'::text])))
);
CREATE TABLE "InsurerAuthorizations" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"Number" text NOT NULL,
	"SessionsAuthorized" integer NOT NULL,
	"SessionsPerformed" integer DEFAULT 0 NOT NULL,
	"ValidFrom" date NOT NULL,
	"ValidUntil" date NOT NULL,
	CONSTRAINT "InsurerAuthorizations_Dates_ck" CHECK (("ValidUntil" >= "ValidFrom")),
	CONSTRAINT "InsurerAuthorizations_Sessions_ck" CHECK ((("SessionsPerformed" >= 0) AND ("SessionsAuthorized" > 0)))
);
CREATE TABLE "Insurers" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Name" text NOT NULL,
	"AnsRegistry" text,
	"PortalUrl" text,
	CONSTRAINT "Insurers_Provider_Name_key" UNIQUE("ProviderId","Name")
);
CREATE TABLE "IntegritySeals" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Sequence" bigint NOT NULL,
	"SubjectType" text NOT NULL,
	"SubjectId" uuid NOT NULL,
	"ContentHash" text NOT NULL,
	"PreviousHash" text,
	"Hash" text NOT NULL,
	"SealedAt" timestamp with time zone NOT NULL,
	"Retroactive" boolean DEFAULT false NOT NULL,
	"DiscardedAt" timestamp with time zone,
	CONSTRAINT "IntegritySeals_Provider_Sequence_key" UNIQUE("ProviderId","Sequence"),
	CONSTRAINT "IntegritySeals_Subject_key" UNIQUE("SubjectType","SubjectId"),
	CONSTRAINT "IntegritySeals_SubjectType_ck" CHECK (("SubjectType" = ANY (ARRAY['note'::text, 'document'::text]))),
	CONSTRAINT "IntegritySeals_Previous_ck" CHECK ((("Sequence" = 1) = ("PreviousHash" IS NULL)))
);
CREATE TABLE "IntegrityAnchors" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Sequence" bigint NOT NULL,
	"HeadHash" text NOT NULL,
	"TsaUrl" text NOT NULL,
	"Token" bytea NOT NULL,
	"AnchoredAt" timestamp with time zone NOT NULL,
	CONSTRAINT "IntegrityAnchors_Provider_Sequence_key" UNIQUE("ProviderId","Sequence")
);
CREATE TABLE "IntakeQuestions" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"TemplateId" uuid NOT NULL,
	"Key" text NOT NULL,
	"Label" text NOT NULL,
	"AnswerType" text DEFAULT 'text' NOT NULL,
	"Position" integer DEFAULT 0 NOT NULL,
	"TargetField" text,
	"Required" boolean DEFAULT false NOT NULL,
	CONSTRAINT "IntakeQuestions_Template_Key_key" UNIQUE("TemplateId","Key"),
	CONSTRAINT "IntakeQuestions_AnswerType_ck" CHECK (("AnswerType" = ANY (ARRAY['text'::text, 'number'::text, 'date'::text, 'boolean'::text, 'choice'::text])))
);
CREATE TABLE "IntakeResponses" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"SessionId" uuid,
	"QuestionId" uuid NOT NULL,
	"Answer" text,
	"RecordedAt" timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE "IntakeTemplates" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Name" text NOT NULL,
	"Version" text DEFAULT '1' NOT NULL,
	"Active" boolean DEFAULT true NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "IntakeTemplates_Provider_Name_Version_key" UNIQUE("ProviderId","Name","Version")
);
CREATE TABLE "MedicationEntries" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"Drug" text NOT NULL,
	"Dose" text,
	"Posology" text,
	"StartedOn" date NOT NULL,
	"EndedOn" date,
	"SourceFactId" uuid,
	"TreatmentId" uuid DEFAULT gen_random_uuid() NOT NULL,
	"FromDocument" boolean DEFAULT false NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "MedicationEntries_Dates_ck" CHECK ((("EndedOn" IS NULL) OR ("EndedOn" >= "StartedOn")))
);
CREATE TABLE "Notes" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"SessionId" uuid,
	"Status" text DEFAULT 'Draft' NOT NULL,
	"InputMode" text NOT NULL,
	"Format" text DEFAULT 'DAP' NOT NULL,
	"RawTranscript" text,
	"SignedAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"FailureReason" text,
	"RecordingId" uuid,
	"StructureStatus" text,
	"StructureFailure" text,
	"SignedByCrp" text,
	"PdfObjectKey" text,
	"PdfSha256" text,
	"ExportedAt" timestamp with time zone,
	CONSTRAINT "Notes_Format_ck" CHECK (("Format" = ANY (ARRAY['DAP'::text, 'SOAP'::text, 'Biopsychosocial'::text, 'PtFunctional'::text]))),
	CONSTRAINT "Notes_InputMode_ck" CHECK (("InputMode" = ANY (ARRAY['VoiceBatch'::text, 'VoiceLive'::text, 'VoiceAppointment'::text, 'Text'::text]))),
	CONSTRAINT "Notes_Signed_ck" CHECK ((("Status" = ANY (ARRAY['Signed'::text, 'Exported'::text])) = ("SignedAt" IS NOT NULL))),
	CONSTRAINT "Notes_Status_ck" CHECK (("Status" = ANY (ARRAY['Draft'::text, 'Processing'::text, 'ReadyForReview'::text, 'Signed'::text, 'Exported'::text, 'Failed'::text]))),
	CONSTRAINT "Notes_FailureReason_ck" CHECK ((("Status" = 'Failed'::text) = ("FailureReason" IS NOT NULL)) AND (("FailureReason" IS NULL) OR ("FailureReason" = ANY (ARRAY['no_speech'::text, 'transcription_error'::text, 'server_restart'::text])))),
	CONSTRAINT "Notes_StructureStatus_ck" CHECK ((("StructureStatus" IS NULL) OR ("StructureStatus" = ANY (ARRAY['pending'::text, 'done'::text, 'failed'::text])))),
	CONSTRAINT "Notes_StructureFailure_ck" CHECK (((("StructureStatus" IS NOT DISTINCT FROM 'failed'::text) = ("StructureFailure" IS NOT NULL)) AND (("StructureFailure" IS NULL) OR ("StructureFailure" = ANY (ARRAY['model_error'::text, 'too_long'::text, 'server_restart'::text]))))),
	CONSTRAINT "Notes_SignedByCrp_ck" CHECK ((("SignedAt" IS NULL) = ("SignedByCrp" IS NULL))),
	CONSTRAINT "Notes_Exported_ck" CHECK (((("Status" = 'Exported') = ("PdfObjectKey" IS NOT NULL)) AND (("PdfObjectKey" IS NULL) = ("PdfSha256" IS NULL)) AND (("PdfObjectKey" IS NULL) = ("ExportedAt" IS NULL))))
);
CREATE TABLE "NoteSections" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"NoteId" uuid NOT NULL,
	"Key" text NOT NULL,
	"Content" text DEFAULT '' NOT NULL,
	"Position" integer DEFAULT 0 NOT NULL,
	"GeneratedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"EditedAt" timestamp with time zone,
	"Revision" integer DEFAULT 0 NOT NULL,
	CONSTRAINT "NoteSections_NoteId_Key_key" UNIQUE("NoteId","Key")
);
CREATE TABLE "Notifications" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Kind" text NOT NULL,
	"SubjectType" text,
	"SubjectId" uuid,
	"Channel" text DEFAULT 'email' NOT NULL,
	"ScheduledFor" timestamp with time zone NOT NULL,
	"SentAt" timestamp with time zone,
	"DeliveryStatus" text DEFAULT 'pending' NOT NULL,
	"ReadAt" timestamp with time zone,
	"DedupeKey" text,
	CONSTRAINT "Notifications_Channel_ck" CHECK (("Channel" = ANY (ARRAY['email'::text, 'push'::text, 'in_app'::text]))),
	CONSTRAINT "Notifications_Status_ck" CHECK (("DeliveryStatus" = ANY (ARRAY['pending'::text, 'sent'::text, 'failed'::text, 'cancelled'::text])))
);
CREATE TABLE "PatientQuotes" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"NoteId" uuid NOT NULL,
	"TermId" uuid,
	"Text" text NOT NULL,
	"ExcerptRefId" uuid,
	"RecordedAt" timestamp with time zone NOT NULL,
	"AddedById" uuid,
	"RemovedAt" timestamp with time zone,
	"RemovedById" uuid,
	CONSTRAINT "PatientQuotes_Removed_ck" CHECK ((("RemovedAt" IS NULL) = ("RemovedById" IS NULL)))
);
CREATE TABLE "PatientAccounts" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ExternalSubject" uuid NOT NULL CONSTRAINT "PatientAccounts_ExternalSubject_key" UNIQUE,
	"Email" text NOT NULL,
	"FirstName" text NOT NULL,
	"LastName" text NOT NULL,
	"Phone" text,
	"DateOfBirth" date,
	"LastLoginAt" timestamp with time zone,
	"TermsAcceptedAt" timestamp with time zone,
	"DisabledAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE "Patients" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"AccountId" uuid,
	"FirstName" text NOT NULL,
	"LastName" text NOT NULL,
	"DateOfBirth" date,
	"PreferredLanguage" text,
	"LastVisit" timestamp with time zone,
	"ContactEmail" text,
	"Phone" text,
	"ArchivedAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"LastRecordAt" date,
	"RetentionUntil" date,
	"DiscardedAt" timestamp with time zone,
	CONSTRAINT "Patients_Id_ProviderId_key" UNIQUE("Id","ProviderId"),
	CONSTRAINT "Patients_Account_Provider_key" UNIQUE("AccountId","ProviderId")
);
CREATE TABLE "PatientInvitations" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"Email" text NOT NULL,
	"TokenHash" bytea NOT NULL CONSTRAINT "PatientInvitations_TokenHash_key" UNIQUE,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ExpiresAt" timestamp with time zone NOT NULL,
	"AcceptedAt" timestamp with time zone,
	"AcceptedAccountId" uuid,
	"RevokedAt" timestamp with time zone,
	CONSTRAINT "PatientInvitations_Closed_ck" CHECK (("AcceptedAt" IS NULL) OR ("RevokedAt" IS NULL)),
	CONSTRAINT "PatientInvitations_Accepted_ck" CHECK (("AcceptedAccountId" IS NULL) OR ("AcceptedAt" IS NOT NULL))
);
CREATE TABLE "PatientDiagnoses" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"Description" text NOT NULL,
	"IcdCode" text,
	"RecordedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ResolvedOn" date
);
CREATE TABLE "PlanFeatures" (
	"PlanId" uuid,
	"FeatureKey" text,
	CONSTRAINT "PlanFeatures_pkey" PRIMARY KEY("PlanId","FeatureKey")
);
CREATE TABLE "PlanObjectives" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PlanId" uuid NOT NULL,
	"Description" text NOT NULL,
	"TermId" uuid,
	"LastRecordedSessionId" uuid,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE "Plans" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"Code" text NOT NULL,
	"Name" text NOT NULL,
	"Version" integer DEFAULT 1 NOT NULL,
	"Active" boolean DEFAULT true NOT NULL,
	"MonthlyPriceId" text,
	"AnnualPriceId" text,
	CONSTRAINT "Plans_Code_Version_key" UNIQUE("Code","Version")
);
CREATE TABLE "ProfileListingEvents" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProfileId" uuid NOT NULL,
	"FromState" text NOT NULL,
	"ToState" text NOT NULL,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	"ActorId" uuid,
	"TermsVersion" text,
	"Reason" text
);
CREATE TABLE "ProviderFocusAreas" (
	"ProfileId" uuid,
	"FocusAreaId" uuid,
	"DisplayOrder" integer DEFAULT 0 NOT NULL,
	CONSTRAINT "ProviderFocusAreas_pkey" PRIMARY KEY("ProfileId","FocusAreaId")
);
CREATE TABLE "ProviderInstrumentOptIns" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"InstrumentId" uuid NOT NULL,
	"AcknowledgedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ExplanationShown" text NOT NULL,
	"RevokedAt" timestamp with time zone,
	CONSTRAINT "ProviderInstrumentOptIns_key" UNIQUE("ProviderId","InstrumentId")
);
CREATE TABLE "ProviderProfiles" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL CONSTRAINT "ProviderProfiles_ProviderId_key" UNIQUE,
	"Slug" text NOT NULL CONSTRAINT "ProviderProfiles_Slug_key" UNIQUE,
	"DisplayName" text NOT NULL,
	"Headline" text,
	"Bio" text,
	"PhotoObjectKey" text,
	"Languages" text[] DEFAULT '{pt-BR}' NOT NULL,
	"Modalities" text[] DEFAULT '{online}' NOT NULL,
	"City" text,
	"State" text,
	"ListingState" text DEFAULT 'never_listed' NOT NULL,
	"ListingOptedInAt" timestamp with time zone,
	"ListingTermsVersion" text,
	"ListingWithdrawnAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "ProviderProfiles_ListingState_ck" CHECK (("ListingState" = ANY (ARRAY['never_listed'::text, 'listed'::text, 'withdrawn'::text]))),
	CONSTRAINT "ProviderProfiles_OptIn_ck" CHECK ((("ListingState" <> 'listed'::text) OR (("ListingOptedInAt" IS NOT NULL) AND ("ListingTermsVersion" IS NOT NULL))))
);
CREATE TABLE "Providers" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"Email" text NOT NULL CONSTRAINT "Providers_Email_unique" UNIQUE,
	"ExternalSubject" uuid NOT NULL CONSTRAINT "Providers_ExternalSubject_unique" UNIQUE,
	"Name" text NOT NULL,
	"CrpNumber" text,
	"CrpRegion" text,
	"Specialty" text DEFAULT 'MentalHealth' NOT NULL,
	"PreferredNoteFormat" text DEFAULT 'DAP' NOT NULL,
	"BillingSystem" integer DEFAULT 2 NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"PracticeCity" text,
	"DocumentCheckMode" text DEFAULT 'blocking' NOT NULL,
	"UnsignedNoteDays" integer DEFAULT 7 NOT NULL,
	"AbsenceSessions" integer DEFAULT 4 NOT NULL,
	CONSTRAINT "Providers_UnsignedNoteDays_ck" CHECK (("UnsignedNoteDays" >= 1)),
	CONSTRAINT "Providers_AbsenceSessions_ck" CHECK ((("AbsenceSessions" >= 2) AND ("AbsenceSessions" <= 20))),
	CONSTRAINT "Providers_DocumentCheckMode_ck" CHECK (("DocumentCheckMode" = ANY (ARRAY['blocking'::text, 'advisory'::text]))),
	CONSTRAINT "Providers_Crp_ck" CHECK ((("CrpNumber" IS NULL) = ("CrpRegion" IS NULL))),
	CONSTRAINT "Providers_NoteFormat_ck" CHECK (("PreferredNoteFormat" = ANY (ARRAY['DAP'::text, 'SOAP'::text, 'Biopsychosocial'::text, 'PtFunctional'::text])))
);
CREATE TABLE "RecordingConsents" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"TreatmentPlanId" uuid,
	"State" text DEFAULT 'NOT_REQUESTED' NOT NULL,
	"TemplateVersion" text,
	"IssuedAt" timestamp with time zone,
	"SignedAt" timestamp with time zone,
	"SignatureEvidence" text,
	"ValidUntil" timestamp with time zone,
	"RevokedAt" timestamp with time zone,
	"GuardianName" text,
	"AssentRecordedAt" timestamp with time zone,
	CONSTRAINT "RecordingConsents_Signed_ck" CHECK ((("State" <> 'SIGNED'::text) OR (("SignedAt" IS NOT NULL) AND ("SignatureEvidence" IS NOT NULL)))),
	CONSTRAINT "RecordingConsents_State_ck" CHECK (("State" = ANY (ARRAY['NOT_REQUESTED'::text, 'SENT'::text, 'SIGNED'::text, 'REVOKED'::text, 'EXPIRED'::text])))
);
CREATE TABLE "Reminders" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"AppointmentId" uuid NOT NULL,
	"Channel" text DEFAULT 'whatsapp' NOT NULL,
	"TemplateKey" text NOT NULL,
	"ScheduledFor" timestamp with time zone NOT NULL,
	"SentAt" timestamp with time zone,
	"DeliveryStatus" text DEFAULT 'pending' NOT NULL,
	"Attempts" integer DEFAULT 0 NOT NULL,
	"ConfirmationId" uuid,
	CONSTRAINT "Reminders_Channel_ck" CHECK (("Channel" = ANY (ARRAY['whatsapp'::text, 'email'::text, 'sms'::text]))),
	CONSTRAINT "Reminders_Status_ck" CHECK (("DeliveryStatus" = ANY (ARRAY['pending'::text, 'sent'::text, 'failed'::text, 'cancelled'::text])))
);
CREATE TABLE "RetentionRules" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"RecordKind" text NOT NULL,
	"GuardYears" integer DEFAULT 5 NOT NULL,
	"Basis" text DEFAULT 'Res. CFP 001/2009' NOT NULL,
	CONSTRAINT "RetentionRules_Provider_Kind_key" UNIQUE("ProviderId","RecordKind"),
	CONSTRAINT "RetentionRules_GuardYears_ck" CHECK (("GuardYears" >= 5))
);
CREATE TABLE "ScaleApplications" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"SessionId" uuid,
	"InstrumentId" uuid NOT NULL,
	"Score" integer NOT NULL,
	"AppliedAt" timestamp with time zone NOT NULL,
	"AppliedBy" uuid,
	"RawAnswers" jsonb,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"RemovedAt" timestamp with time zone,
	"RemovedBy" uuid,
	CONSTRAINT "ScaleApplications_Removed_ck" CHECK ((("RemovedAt" IS NULL) = ("RemovedBy" IS NULL))),
	CONSTRAINT "ScaleApplications_Score_ck" CHECK (("Score" >= 0))
);
CREATE TABLE "ServiceOfferings" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Kind" text NOT NULL,
	"DurationMinutes" integer DEFAULT 50 NOT NULL,
	"PriceCents" integer NOT NULL,
	"Currency" char(3) DEFAULT 'BRL' NOT NULL,
	"IsPublic" boolean DEFAULT true NOT NULL,
	"Active" boolean DEFAULT true NOT NULL,
	"EffectiveFrom" date DEFAULT CURRENT_DATE NOT NULL,
	"EffectiveTo" date,
	CONSTRAINT "ServiceOfferings_Duration_ck" CHECK (("DurationMinutes" > 0)),
	CONSTRAINT "ServiceOfferings_Kind_ck" CHECK (("Kind" = ANY (ARRAY['first_consultation'::text, 'session'::text, 'couple'::text, 'document'::text, 'group'::text]))),
	CONSTRAINT "ServiceOfferings_Price_ck" CHECK (("PriceCents" >= 0)),
	CONSTRAINT "ServiceOfferings_Range_ck" CHECK ((("EffectiveTo" IS NULL) OR ("EffectiveTo" >= "EffectiveFrom")))
);
CREATE TABLE "Sessions" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"ProviderId" uuid NOT NULL,
	"ScheduledStart" timestamp with time zone,
	"ScheduledMinutes" integer,
	"ActualStart" timestamp with time zone,
	"ActualEnd" timestamp with time zone,
	"Modality" text,
	"Attendance" text DEFAULT 'scheduled' NOT NULL,
	"CancelledAt" timestamp with time zone,
	"CancellationLeadHours" numeric(6, 2),
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "Sessions_Attendance_ck" CHECK (("Attendance" = ANY (ARRAY['scheduled'::text, 'attended'::text, 'cancelled'::text, 'no_show'::text]))),
	CONSTRAINT "Sessions_Modality_ck" CHECK ((("Modality" IS NULL) OR ("Modality" = ANY (ARRAY['presencial'::text, 'online'::text])))),
	CONSTRAINT "Sessions_Times_ck" CHECK ((("ActualEnd" IS NULL) OR ("ActualStart" IS NULL) OR ("ActualEnd" > "ActualStart")))
);
CREATE TABLE "ShareAccesses" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ShareLinkId" uuid NOT NULL,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	"Outcome" text NOT NULL,
	"CoarseGeo" text,
	"UserAgent" text,
	CONSTRAINT "ShareAccesses_Outcome_ck" CHECK (("Outcome" = ANY (ARRAY['opened'::text, 'bad_password'::text, 'expired'::text, 'revoked'::text, 'cap_reached'::text, 'blocked'::text])))
);
CREATE TABLE "ShareLinks" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"DocumentId" uuid NOT NULL,
	"AuthorizationId" uuid NOT NULL,
	"TokenHash" text NOT NULL CONSTRAINT "ShareLinks_TokenHash_key" UNIQUE,
	"PasswordHash" text NOT NULL,
	"ExpiresAt" timestamp with time zone NOT NULL,
	"ViewCap" integer,
	"ViewsUsed" integer DEFAULT 0 NOT NULL,
	"DownloadEnabled" boolean DEFAULT false NOT NULL,
	"RevokedAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"WrongPasswordCount" integer DEFAULT 0 NOT NULL,
	"BlockedAt" timestamp with time zone,
	CONSTRAINT "ShareLinks_Expiry_ck" CHECK ((("ExpiresAt" > "CreatedAt") AND ("ExpiresAt" <= ("CreatedAt" + '30 days'::interval)))),
	CONSTRAINT "ShareLinks_ViewCap_ck" CHECK ((("ViewCap" IS NULL) OR ("ViewCap" > 0))),
	CONSTRAINT "ShareLinks_ViewsUsed_ck" CHECK ((("ViewsUsed" >= 0) AND (("ViewCap" IS NULL) OR ("ViewsUsed" <= "ViewCap")))),
	CONSTRAINT "ShareLinks_WrongPasswordCount_ck" CHECK ((("WrongPasswordCount" >= 0) AND ("WrongPasswordCount" <= 5)))
);
CREATE TABLE "SpecialistTitles" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"Title" text NOT NULL,
	"GrantedAt" date,
	"RegistryRef" text,
	"EvidenceObjectKey" text,
	"VerifiedAt" timestamp with time zone,
	CONSTRAINT "SpecialistTitles_Provider_Title_key" UNIQUE("ProviderId","Title")
);
CREATE TABLE "SpeechMarkers" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"SessionId" uuid NOT NULL,
	"Kind" text NOT NULL,
	"Value" numeric NOT NULL,
	"PatientBaseline" numeric,
	"MeasuredAt" timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE "Staff" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ExternalSubject" uuid NOT NULL CONSTRAINT "Staff_ExternalSubject_unique" UNIQUE,
	"Email" text NOT NULL CONSTRAINT "Staff_Email_unique" UNIQUE,
	"Name" text NOT NULL,
	"Role" text,
	"DisabledAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "Staff_Role_ck" CHECK (("Role" = ANY (ARRAY['owner'::text, 'support'::text, 'ops'::text])))
);
CREATE TABLE "Subscriptions" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL CONSTRAINT "Subscriptions_ProviderId_key" UNIQUE,
	"PlanId" uuid NOT NULL,
	"Status" text DEFAULT 'trialing' NOT NULL,
	"PeriodStart" timestamp with time zone,
	"PeriodEnd" timestamp with time zone,
	"TrialEndsAt" timestamp with time zone,
	"PaddleCustomerId" text,
	"PaddleSubscriptionId" text,
	"CancelledAt" timestamp with time zone,
	"SuspendedAt" timestamp with time zone,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "Subscriptions_Status_ck" CHECK (("Status" = ANY (ARRAY['trialing'::text, 'active'::text, 'past_due'::text, 'paused'::text, 'cancelled'::text, 'suspended'::text])))
);
CREATE TABLE "ThemeTags" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"NoteId" uuid NOT NULL,
	"TermId" uuid NOT NULL,
	"ExcerptRefId" uuid,
	"Confidence" numeric(4, 3),
	"CreatedBy" text DEFAULT 'ai' NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"RemovedAt" timestamp with time zone,
	"AddedById" uuid,
	"RemovedById" uuid,
	CONSTRAINT "ThemeTags_CreatedBy_ck" CHECK (("CreatedBy" = ANY (ARRAY['ai'::text, 'human'::text]))),
	CONSTRAINT "ThemeTags_Removed_ck" CHECK ((("RemovedAt" IS NULL) OR ("RemovedById" IS NOT NULL)))
);
CREATE TABLE "ThemeTermChanges" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"TermId" uuid NOT NULL,
	"Kind" text NOT NULL,
	"PreviousLabel" text,
	"NewLabel" text,
	"StaffId" uuid NOT NULL,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "ThemeTermChanges_Kind_ck" CHECK (("Kind" = ANY (ARRAY['add'::text, 'rename'::text, 'retire'::text, 'split'::text, 'merge'::text])))
);
CREATE TABLE "ThemeTermSuccessions" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"FromTermId" uuid NOT NULL,
	"ToTermId" uuid NOT NULL,
	"Kind" text NOT NULL,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	"StaffId" uuid NOT NULL,
	CONSTRAINT "ThemeTermSuccessions_From_To_key" UNIQUE("FromTermId","ToTermId"),
	CONSTRAINT "ThemeTermSuccessions_Kind_ck" CHECK (("Kind" = ANY (ARRAY['split'::text, 'merge'::text])))
);
CREATE TABLE "ThemeTerms" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"VocabularyId" uuid NOT NULL,
	"Code" text NOT NULL,
	"Label" text NOT NULL,
	"ParentTermId" uuid,
	"IntroducedOn" date DEFAULT CURRENT_DATE NOT NULL,
	"Status" text DEFAULT 'active' NOT NULL,
	"SupersededByTermId" uuid,
	CONSTRAINT "ThemeTerms_Vocab_Code_key" UNIQUE("VocabularyId","Code"),
	CONSTRAINT "ThemeTerms_Status_ck" CHECK (("Status" = ANY (ARRAY['active'::text, 'superseded'::text, 'retired'::text])))
);
CREATE TABLE "ThemeVocabularies" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"Version" text NOT NULL CONSTRAINT "ThemeVocabularies_Version_key" UNIQUE,
	"PublishedAt" timestamp with time zone,
	"Active" boolean DEFAULT false NOT NULL
);
CREATE TABLE "TissGuides" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"NoteId" uuid NOT NULL,
	"SessionId" uuid,
	"InsurerId" uuid NOT NULL,
	"AuthorizationId" uuid,
	"GuideNumber" text,
	"Payload" jsonb,
	"Status" text DEFAULT 'draft' NOT NULL,
	"SubmittedAt" timestamp with time zone,
	CONSTRAINT "TissGuides_Status_ck" CHECK (("Status" = ANY (ARRAY['draft'::text, 'ready'::text, 'submitted'::text, 'paid'::text, 'denied'::text])))
);
CREATE TABLE "TreatmentPlans" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"PatientId" uuid NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ReviewedAt" timestamp with time zone,
	"ClosedAt" timestamp with time zone
);
CREATE TABLE "UsageCounters" (
	"ProviderId" uuid,
	"Period" text,
	"CapturedSessions" integer DEFAULT 0 NOT NULL,
	"Cap" integer,
	"WarnedAt" timestamp with time zone,
	CONSTRAINT "UsageCounters_pkey" PRIMARY KEY("ProviderId","Period"),
	CONSTRAINT "UsageCounters_Counts_ck" CHECK ((("CapturedSessions" >= 0) AND (("Cap" IS NULL) OR ("Cap" > 0))))
);
CREATE TABLE "WebhookEvents" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ExternalEventId" text NOT NULL CONSTRAINT "WebhookEvents_ExternalEventId_key" UNIQUE,
	"Type" text NOT NULL,
	"OccurredAt" timestamp with time zone,
	"ReceivedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"ProcessedAt" timestamp with time zone,
	"Payload" jsonb NOT NULL
);
CREATE INDEX "AccessLogs_ProviderId_At_idx" ON "AccessLogs" ("ProviderId","At");
CREATE INDEX "AccountExports_ProviderId_idx" ON "AccountExports" ("ProviderId","RequestedAt");
CREATE UNIQUE INDEX "AccountExports_Provider_active_key" ON "AccountExports" ("ProviderId") WHERE "Status" = ANY (ARRAY['queued'::text, 'running'::text]);
CREATE INDEX "AppointmentConfirmations_AppointmentId_idx" ON "AppointmentConfirmations" ("AppointmentId");
CREATE INDEX "AppointmentConfirmations_Deadline_idx" ON "AppointmentConfirmations" ("DeadlineAt") WHERE "ConfirmedAt" IS NULL AND "ClosedAt" IS NULL AND "DeadlineAt" IS NOT NULL;
CREATE INDEX "AppointmentConfirmationTokens_ConfirmationId_idx" ON "AppointmentConfirmationTokens" ("ConfirmationId");
CREATE INDEX "Appointments_ExternalEventId_idx" ON "Appointments" ("ExternalEventId");
CREATE INDEX "Appointments_Patient_Starts_idx" ON "Appointments" ("PatientId","StartsAt");
CREATE INDEX "Appointments_Provider_Starts_idx" ON "Appointments" ("ProviderId","StartsAt");
CREATE INDEX "AppointmentSeries_ProviderId_idx" ON "AppointmentSeries" ("ProviderId");
CREATE INDEX "AudioDestructionLogs_SessionId_idx" ON "AudioDestructionLogs" ("SessionId");
CREATE INDEX "AuditEntries_At_idx" ON "AuditEntries" ("At");
CREATE INDEX "AuditEntries_DocumentId_At_idx" ON "AuditEntries" ("DocumentId","At");
CREATE INDEX "AuditEntries_NoteId_At_idx" ON "AuditEntries" ("NoteId","At");
CREATE INDEX "AvailabilityExceptions_Provider_Range_idx" ON "AvailabilityExceptions" ("ProviderId","StartsAt","EndsAt");
CREATE INDEX "AvailabilityRules_Provider_idx" ON "AvailabilityRules" ("ProviderId","Weekday");
CREATE INDEX "BillingCodes_NoteId_idx" ON "BillingCodes" ("NoteId");
CREATE INDEX "BillingCodes_ProcedureCode_idx" ON "BillingCodes" ("ProcedureCode");
CREATE INDEX "BookingHolds_ExpiresAt_idx" ON "BookingHolds" ("ExpiresAt");
CREATE INDEX "BookingHolds_Provider_Starts_idx" ON "BookingHolds" ("ProviderId","StartsAt");
CREATE INDEX "BreakGlassGrants_StaffId_idx" ON "BreakGlassGrants" ("StaffId");
CREATE INDEX "BreakGlassGrants_ProviderId_idx" ON "BreakGlassGrants" ("ProviderId");
CREATE INDEX "BreakGlassGrants_ExpiresAt_idx" ON "BreakGlassGrants" ("ExpiresAt");
CREATE INDEX "CalendarConnections_ChannelExpiresAt_idx" ON "CalendarConnections" ("ChannelExpiresAt");
CREATE INDEX "ClinicalDocuments_PatientId_idx" ON "ClinicalDocuments" ("PatientId");
CREATE INDEX "ClinicalDocuments_RetentionUntil_idx" ON "ClinicalDocuments" ("RetentionUntil");
CREATE INDEX "ConformityChecks_DocumentId_idx" ON "ConformityChecks" ("DocumentId");
CREATE INDEX "ConsentEvents_ConsentId_At_idx" ON "ConsentEvents" ("ConsentId","At");
CREATE INDEX "ContactMessages_CreatedAt_idx" ON "ContactMessages" ("CreatedAt");
CREATE INDEX "DenialFlags_GuideId_idx" ON "DenialFlags" ("GuideId");
CREATE INDEX "Denials_ReasonCode_idx" ON "Denials" ("ReasonCode");
CREATE INDEX "DisclosureAuthorizations_DocumentId_idx" ON "DisclosureAuthorizations" ("DocumentId");
CREATE UNIQUE INDEX "DisclosureAuthorizations_Recipient_key" ON "DisclosureAuthorizations" ("DocumentId", lower("RecipientName"), lower("RecipientRole"), lower("Purpose"));
CREATE INDEX "DisposalRecords_PatientId_idx" ON "DisposalRecords" ("PatientId");
CREATE INDEX "DisposalTerms_Provider_Created_idx" ON "DisposalTerms" ("ProviderId", "CreatedAt" DESC);
CREATE INDEX "Dossiers_PatientId_idx" ON "Dossiers" ("PatientId","RequestedAt");
CREATE UNIQUE INDEX "Dossiers_Patient_active_key" ON "Dossiers" ("PatientId") WHERE "Status" = ANY (ARRAY['queued'::text, 'running'::text]);
CREATE INDEX "ExcerptRefs_Provider_Source_idx" ON "ExcerptRefs" ("ProviderId","SourceType","SourceId");
CREATE INDEX "ExternalDocuments_PatientId_idx" ON "ExternalDocuments" ("PatientId");
CREATE INDEX "ExternalDocuments_Provider_Uploaded_idx" ON "ExternalDocuments" ("ProviderId","UploadedAt" DESC);
CREATE INDEX "ExtractedFacts_DocumentId_idx" ON "ExtractedFacts" ("ExternalDocumentId");
CREATE INDEX "FollowUpItems_PatientId_idx" ON "FollowUpItems" ("PatientId");
CREATE INDEX "FollowUpItems_Patient_Resolved_idx" ON "FollowUpItems" ("PatientId", "ResolvedAt");
CREATE INDEX "InsurerAuthorizations_ValidUntil_idx" ON "InsurerAuthorizations" ("ValidUntil");
CREATE INDEX "IntakeResponses_PatientId_idx" ON "IntakeResponses" ("PatientId");
CREATE INDEX "MedicationEntries_Patient_Started_idx" ON "MedicationEntries" ("PatientId","StartedOn");
CREATE INDEX "MedicationEntries_Treatment_idx" ON "MedicationEntries" ("TreatmentId");
CREATE UNIQUE INDEX "MedicationEntries_SourceFactId_key" ON "MedicationEntries" ("SourceFactId") WHERE "SourceFactId" IS NOT NULL;
CREATE INDEX "Notes_PatientId_idx" ON "Notes" ("PatientId");
CREATE INDEX "Notes_Patient_Created_idx" ON "Notes" ("PatientId","CreatedAt" DESC);
CREATE INDEX "Notes_ProviderId_idx" ON "Notes" ("ProviderId");
CREATE INDEX "Notes_Status_idx" ON "Notes" ("Status");
CREATE UNIQUE INDEX "Notes_RecordingId_key" ON "Notes" ("RecordingId");
CREATE INDEX "NoteSections_NoteId_idx" ON "NoteSections" ("NoteId");
CREATE INDEX "NoteSections_Content_fts_idx" ON "NoteSections" USING gin (to_tsvector('anamnys_pt', "Content"));
CREATE INDEX "Notifications_due_idx" ON "Notifications" ("ScheduledFor");
CREATE INDEX "Notifications_Provider_Scheduled_idx" ON "Notifications" ("ProviderId", "ScheduledFor" DESC);
CREATE UNIQUE INDEX "Notifications_Provider_DedupeKey_key" ON "Notifications" ("ProviderId", "DedupeKey") WHERE "DedupeKey" IS NOT NULL;
CREATE INDEX "PatientQuotes_NoteId_idx" ON "PatientQuotes" ("NoteId");
CREATE INDEX "Patients_ProviderId_idx" ON "Patients" ("ProviderId");
CREATE INDEX "Patients_Provider_RetentionUntil_idx" ON "Patients" ("ProviderId", "RetentionUntil");
CREATE UNIQUE INDEX "PatientAccounts_Email_key" ON "PatientAccounts" (lower("Email"));
CREATE UNIQUE INDEX "PatientInvitations_OnePending_key" ON "PatientInvitations" ("PatientId") WHERE "AcceptedAt" IS NULL AND "RevokedAt" IS NULL;
CREATE INDEX "PatientDiagnoses_PatientId_idx" ON "PatientDiagnoses" ("PatientId");
CREATE INDEX "PlanObjectives_PlanId_idx" ON "PlanObjectives" ("PlanId");
CREATE INDEX "ProfileListingEvents_ProfileId_At_idx" ON "ProfileListingEvents" ("ProfileId","At");
CREATE INDEX "ProviderFocusAreas_FocusAreaId_idx" ON "ProviderFocusAreas" ("FocusAreaId");
CREATE INDEX "ProviderProfiles_listed_idx" ON "ProviderProfiles" ("City","State");
CREATE UNIQUE INDEX "Providers_Id_key" ON "Providers" ("Id");
CREATE INDEX "RecordingConsents_PatientId_idx" ON "RecordingConsents" ("PatientId");
CREATE INDEX "Reminders_due_idx" ON "Reminders" ("ScheduledFor");
CREATE INDEX "ScaleApplications_Patient_Applied_idx" ON "ScaleApplications" ("PatientId","InstrumentId","AppliedAt");
CREATE INDEX "ServiceOfferings_Provider_idx" ON "ServiceOfferings" ("ProviderId");
CREATE INDEX "Sessions_PatientId_Start_idx" ON "Sessions" ("PatientId","ScheduledStart");
CREATE INDEX "Sessions_ProviderId_Start_idx" ON "Sessions" ("ProviderId","ScheduledStart");
CREATE INDEX "ShareAccesses_ShareLinkId_At_idx" ON "ShareAccesses" ("ShareLinkId","At");
CREATE INDEX "ShareLinks_DocumentId_idx" ON "ShareLinks" ("DocumentId");
CREATE INDEX "SpeechMarkers_SessionId_idx" ON "SpeechMarkers" ("SessionId");
CREATE INDEX "Subscriptions_PaddleSubscriptionId_idx" ON "Subscriptions" ("PaddleSubscriptionId");
CREATE INDEX "ThemeTags_NoteId_idx" ON "ThemeTags" ("NoteId");
CREATE INDEX "ThemeTags_TermId_idx" ON "ThemeTags" ("TermId");
CREATE UNIQUE INDEX "ThemeTags_Note_Term_active_key" ON "ThemeTags" ("NoteId","TermId") WHERE "RemovedAt" IS NULL;
CREATE INDEX "ThemeTermChanges_TermId_idx" ON "ThemeTermChanges" ("TermId");
CREATE INDEX "ThemeTerms_VocabularyId_idx" ON "ThemeTerms" ("VocabularyId");
CREATE UNIQUE INDEX "ThemeVocabularies_single_active_key" ON "ThemeVocabularies" ("Active") WHERE "Active";
CREATE INDEX "TissGuides_InsurerId_idx" ON "TissGuides" ("InsurerId");
CREATE INDEX "TissGuides_NoteId_idx" ON "TissGuides" ("NoteId");
CREATE INDEX "TreatmentPlans_PatientId_idx" ON "TreatmentPlans" ("PatientId");
CREATE INDEX "WebhookEvents_unprocessed_idx" ON "WebhookEvents" ("ReceivedAt");
ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "AccountExports" ADD CONSTRAINT "AccountExports_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "AppointmentConfirmations" ADD CONSTRAINT "AppointmentConfirmations_Appointment_fk" FOREIGN KEY ("AppointmentId") REFERENCES "Appointments"("Id") ON DELETE CASCADE;
ALTER TABLE "AppointmentConfirmationTokens" ADD CONSTRAINT "AppointmentConfirmationTokens_Confirmation_fk" FOREIGN KEY ("ConfirmationId") REFERENCES "AppointmentConfirmations"("Id") ON DELETE CASCADE;
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Connection_fk" FOREIGN KEY ("ConnectionId") REFERENCES "CalendarConnections"("Id") ON DELETE SET NULL;
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Hold_fk" FOREIGN KEY ("HoldId") REFERENCES "BookingHolds"("Id") ON DELETE SET NULL;
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Offering_fk" FOREIGN KEY ("OfferingId") REFERENCES "ServiceOfferings"("Id") ON DELETE SET NULL;
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE RESTRICT;
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_SeriesId_fkey" FOREIGN KEY ("SeriesId") REFERENCES "AppointmentSeries"("Id") ON DELETE SET NULL;
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_SessionId_fkey" FOREIGN KEY ("SessionId") REFERENCES "Sessions"("Id") ON DELETE SET NULL;
ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE CASCADE;
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_SessionId_fkey" FOREIGN KEY ("SessionId") REFERENCES "Sessions"("Id") ON DELETE CASCADE;
ALTER TABLE "AuditEntries" ADD CONSTRAINT "AuditEntries_DocumentId_fkey" FOREIGN KEY ("DocumentId") REFERENCES "ClinicalDocuments"("Id") ON DELETE RESTRICT;
ALTER TABLE "AuditEntries" ADD CONSTRAINT "AuditEntries_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE RESTRICT;
ALTER TABLE "AvailabilityExceptions" ADD CONSTRAINT "AvailabilityExceptions_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "AvailabilityRules" ADD CONSTRAINT "AvailabilityRules_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "BillingCodes" ADD CONSTRAINT "BillingCodes_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE CASCADE;
ALTER TABLE "BookingHolds" ADD CONSTRAINT "BookingHolds_ConvertedAppointmentId_fkey" FOREIGN KEY ("ConvertedAppointmentId") REFERENCES "Appointments"("Id") ON DELETE SET NULL;
ALTER TABLE "BookingHolds" ADD CONSTRAINT "BookingHolds_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "BookingHolds" ADD CONSTRAINT "BookingHolds_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "BookingPolicies" ADD CONSTRAINT "BookingPolicies_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "BreakGlassGrants" ADD CONSTRAINT "BreakGlassGrants_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "BreakGlassGrants" ADD CONSTRAINT "BreakGlassGrants_StaffId_fkey" FOREIGN KEY ("StaffId") REFERENCES "Staff"("Id") ON DELETE RESTRICT;
ALTER TABLE "BreakGlassGrants" ADD CONSTRAINT "BreakGlassGrants_AuthorizedBy_fkey" FOREIGN KEY ("AuthorizedBy") REFERENCES "Staff"("Id") ON DELETE RESTRICT;
ALTER TABLE "CalendarConnections" ADD CONSTRAINT "CalendarConnections_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "ClinicalDocuments" ADD CONSTRAINT "ClinicalDocuments_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE SET NULL;
ALTER TABLE "ClinicalDocuments" ADD CONSTRAINT "ClinicalDocuments_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE RESTRICT;
ALTER TABLE "ClinicalDocuments" ADD CONSTRAINT "ClinicalDocuments_RulesetId_fkey" FOREIGN KEY ("RulesetId") REFERENCES "ConformityRulesets"("Id") ON DELETE RESTRICT;
ALTER TABLE "ClinicalDocuments" ADD CONSTRAINT "ClinicalDocuments_SupersededBy_fkey" FOREIGN KEY ("SupersededBy") REFERENCES "ClinicalDocuments"("Id") ON DELETE SET NULL;
ALTER TABLE "ConformityChecks" ADD CONSTRAINT "ConformityChecks_DocumentId_fkey" FOREIGN KEY ("DocumentId") REFERENCES "ClinicalDocuments"("Id") ON DELETE CASCADE;
ALTER TABLE "ConformityChecks" ADD CONSTRAINT "ConformityChecks_RulesetId_fkey" FOREIGN KEY ("RulesetId") REFERENCES "ConformityRulesets"("Id") ON DELETE RESTRICT;
ALTER TABLE "ConsentEvents" ADD CONSTRAINT "ConsentEvents_ConsentId_fkey" FOREIGN KEY ("ConsentId") REFERENCES "RecordingConsents"("Id") ON DELETE CASCADE;
ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_GuideId_fkey" FOREIGN KEY ("GuideId") REFERENCES "TissGuides"("Id") ON DELETE CASCADE;
ALTER TABLE "Denials" ADD CONSTRAINT "Denials_GuideId_fkey" FOREIGN KEY ("GuideId") REFERENCES "TissGuides"("Id") ON DELETE CASCADE;
ALTER TABLE "DisclosureAuthorizations" ADD CONSTRAINT "DisclosureAuthorizations_DocumentId_fkey" FOREIGN KEY ("DocumentId") REFERENCES "ClinicalDocuments"("Id") ON DELETE CASCADE;
ALTER TABLE "DisclosureAuthorizations" ADD CONSTRAINT "DisclosureAuthorizations_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE RESTRICT;
ALTER TABLE "DisclosureAuthorizations" ADD CONSTRAINT "DisclosureAuthorizations_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT;
ALTER TABLE "DisposalRecords" ADD CONSTRAINT "DisposalRecords_DocumentId_fkey" FOREIGN KEY ("DocumentId") REFERENCES "ClinicalDocuments"("Id") ON DELETE SET NULL;
ALTER TABLE "DisposalRecords" ADD CONSTRAINT "DisposalRecords_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE RESTRICT;
ALTER TABLE "DisposalTerms" ADD CONSTRAINT "DisposalTerms_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE RESTRICT;
ALTER TABLE "IntegritySeals" ADD CONSTRAINT "IntegritySeals_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT;
ALTER TABLE "IntegrityAnchors" ADD CONSTRAINT "IntegrityAnchors_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT;
ALTER TABLE "Dossiers" ADD CONSTRAINT "Dossiers_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE RESTRICT;
ALTER TABLE "Dossiers" ADD CONSTRAINT "Dossiers_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT;
ALTER TABLE "ExternalDocuments" ADD CONSTRAINT "ExternalDocuments_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE RESTRICT;
ALTER TABLE "ExcerptRefs" ADD CONSTRAINT "ExcerptRefs_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "ExtractedFacts" ADD CONSTRAINT "ExtractedFacts_ExcerptRefId_fkey" FOREIGN KEY ("ExcerptRefId") REFERENCES "ExcerptRefs"("Id") ON DELETE SET NULL;
ALTER TABLE "ExtractedFacts" ADD CONSTRAINT "ExtractedFacts_ExternalDocumentId_fkey" FOREIGN KEY ("ExternalDocumentId") REFERENCES "ExternalDocuments"("Id") ON DELETE CASCADE;
ALTER TABLE "ExtractedFacts" ADD CONSTRAINT "ExtractedFacts_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "ExternalDocumentPages" ADD CONSTRAINT "ExternalDocumentPages_ExternalDocumentId_fkey" FOREIGN KEY ("ExternalDocumentId") REFERENCES "ExternalDocuments"("Id") ON DELETE CASCADE;
ALTER TABLE "ExternalDocumentPages" ADD CONSTRAINT "ExternalDocumentPages_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "FocusAreas" ADD CONSTRAINT "FocusAreas_ParentId_fkey" FOREIGN KEY ("ParentId") REFERENCES "FocusAreas"("Id") ON DELETE SET NULL;
ALTER TABLE "FollowUpItems" ADD CONSTRAINT "FollowUpItems_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE SET NULL;
ALTER TABLE "FollowUpItems" ADD CONSTRAINT "FollowUpItems_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "FollowUpItems" ADD CONSTRAINT "FollowUpItems_ResolvedNoteId_fkey" FOREIGN KEY ("ResolvedNoteId") REFERENCES "Notes"("Id") ON DELETE SET NULL;
ALTER TABLE "FollowUpItems" ADD CONSTRAINT "FollowUpItems_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE CASCADE;
ALTER TABLE "FollowUpItems" ADD CONSTRAINT "FollowUpItems_ExcerptRefId_fkey" FOREIGN KEY ("ExcerptRefId") REFERENCES "ExcerptRefs"("Id") ON DELETE SET NULL;
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_InsurerId_fkey" FOREIGN KEY ("InsurerId") REFERENCES "Insurers"("Id") ON DELETE RESTRICT;
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "Insurers" ADD CONSTRAINT "Insurers_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "IntakeQuestions" ADD CONSTRAINT "IntakeQuestions_TemplateId_fkey" FOREIGN KEY ("TemplateId") REFERENCES "IntakeTemplates"("Id") ON DELETE CASCADE;
ALTER TABLE "IntakeResponses" ADD CONSTRAINT "IntakeResponses_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "IntakeResponses" ADD CONSTRAINT "IntakeResponses_QuestionId_fkey" FOREIGN KEY ("QuestionId") REFERENCES "IntakeQuestions"("Id") ON DELETE RESTRICT;
ALTER TABLE "IntakeResponses" ADD CONSTRAINT "IntakeResponses_SessionId_fkey" FOREIGN KEY ("SessionId") REFERENCES "Sessions"("Id") ON DELETE SET NULL;
ALTER TABLE "IntakeTemplates" ADD CONSTRAINT "IntakeTemplates_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "MedicationEntries" ADD CONSTRAINT "MedicationEntries_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "MedicationEntries" ADD CONSTRAINT "MedicationEntries_SourceFactId_fkey" FOREIGN KEY ("SourceFactId") REFERENCES "ExtractedFacts"("Id") ON DELETE SET NULL;
ALTER TABLE "Notes" ADD CONSTRAINT "Notes_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE RESTRICT;
ALTER TABLE "Notes" ADD CONSTRAINT "Notes_Session_fk" FOREIGN KEY ("SessionId") REFERENCES "Sessions"("Id") ON DELETE SET NULL;
ALTER TABLE "NoteSections" ADD CONSTRAINT "NoteSections_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE CASCADE;
ALTER TABLE "Notifications" ADD CONSTRAINT "Notifications_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "PatientQuotes" ADD CONSTRAINT "PatientQuotes_ExcerptRefId_fkey" FOREIGN KEY ("ExcerptRefId") REFERENCES "ExcerptRefs"("Id") ON DELETE SET NULL;
ALTER TABLE "PatientQuotes" ADD CONSTRAINT "PatientQuotes_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE CASCADE;
ALTER TABLE "PatientDiagnoses" ADD CONSTRAINT "PatientDiagnoses_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "PatientQuotes" ADD CONSTRAINT "PatientQuotes_TermId_fkey" FOREIGN KEY ("TermId") REFERENCES "ThemeTerms"("Id") ON DELETE SET NULL;
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT;
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_AccountId_fkey" FOREIGN KEY ("AccountId") REFERENCES "PatientAccounts"("Id") ON DELETE SET NULL;
ALTER TABLE "PatientInvitations" ADD CONSTRAINT "PatientInvitations_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "PatientInvitations" ADD CONSTRAINT "PatientInvitations_AcceptedAccountId_fkey" FOREIGN KEY ("AcceptedAccountId") REFERENCES "PatientAccounts"("Id") ON DELETE SET NULL;
ALTER TABLE "PlanFeatures" ADD CONSTRAINT "PlanFeatures_PlanId_fkey" FOREIGN KEY ("PlanId") REFERENCES "Plans"("Id") ON DELETE CASCADE;
ALTER TABLE "PlanObjectives" ADD CONSTRAINT "PlanObjectives_PlanId_fkey" FOREIGN KEY ("PlanId") REFERENCES "TreatmentPlans"("Id") ON DELETE CASCADE;
ALTER TABLE "PlanObjectives" ADD CONSTRAINT "PlanObjectives_Session_fk" FOREIGN KEY ("LastRecordedSessionId") REFERENCES "Sessions"("Id") ON DELETE SET NULL;
ALTER TABLE "PlanObjectives" ADD CONSTRAINT "PlanObjectives_Term_fk" FOREIGN KEY ("TermId") REFERENCES "ThemeTerms"("Id") ON DELETE SET NULL;
ALTER TABLE "ProfileListingEvents" ADD CONSTRAINT "ProfileListingEvents_ProfileId_fkey" FOREIGN KEY ("ProfileId") REFERENCES "ProviderProfiles"("Id") ON DELETE CASCADE;
ALTER TABLE "ProviderFocusAreas" ADD CONSTRAINT "ProviderFocusAreas_FocusAreaId_fkey" FOREIGN KEY ("FocusAreaId") REFERENCES "FocusAreas"("Id") ON DELETE RESTRICT;
ALTER TABLE "ProviderFocusAreas" ADD CONSTRAINT "ProviderFocusAreas_ProfileId_fkey" FOREIGN KEY ("ProfileId") REFERENCES "ProviderProfiles"("Id") ON DELETE CASCADE;
ALTER TABLE "ProviderInstrumentOptIns" ADD CONSTRAINT "ProviderInstrumentOptIns_InstrumentId_fkey" FOREIGN KEY ("InstrumentId") REFERENCES "Instruments"("Id") ON DELETE RESTRICT;
ALTER TABLE "ProviderInstrumentOptIns" ADD CONSTRAINT "ProviderInstrumentOptIns_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "ProviderProfiles" ADD CONSTRAINT "ProviderProfiles_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_TreatmentPlanId_fkey" FOREIGN KEY ("TreatmentPlanId") REFERENCES "TreatmentPlans"("Id") ON DELETE SET NULL;
ALTER TABLE "Reminders" ADD CONSTRAINT "Reminders_AppointmentId_fkey" FOREIGN KEY ("AppointmentId") REFERENCES "Appointments"("Id") ON DELETE CASCADE;
ALTER TABLE "Reminders" ADD CONSTRAINT "Reminders_Confirmation_fk" FOREIGN KEY ("ConfirmationId") REFERENCES "AppointmentConfirmations"("Id") ON DELETE SET NULL;
ALTER TABLE "RetentionRules" ADD CONSTRAINT "RetentionRules_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "ScaleApplications" ADD CONSTRAINT "ScaleApplications_InstrumentId_fkey" FOREIGN KEY ("InstrumentId") REFERENCES "Instruments"("Id") ON DELETE RESTRICT;
ALTER TABLE "ScaleApplications" ADD CONSTRAINT "ScaleApplications_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "ScaleApplications" ADD CONSTRAINT "ScaleApplications_SessionId_fkey" FOREIGN KEY ("SessionId") REFERENCES "Sessions"("Id") ON DELETE SET NULL;
ALTER TABLE "ServiceOfferings" ADD CONSTRAINT "ServiceOfferings_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "Sessions" ADD CONSTRAINT "Sessions_Patient_fk" FOREIGN KEY ("PatientId","ProviderId") REFERENCES "Patients"("Id","ProviderId") ON DELETE RESTRICT;
ALTER TABLE "ShareAccesses" ADD CONSTRAINT "ShareAccesses_ShareLinkId_fkey" FOREIGN KEY ("ShareLinkId") REFERENCES "ShareLinks"("Id") ON DELETE CASCADE;
ALTER TABLE "ShareLinks" ADD CONSTRAINT "ShareLinks_AuthorizationId_fkey" FOREIGN KEY ("AuthorizationId") REFERENCES "DisclosureAuthorizations"("Id") ON DELETE RESTRICT;
ALTER TABLE "ShareLinks" ADD CONSTRAINT "ShareLinks_DocumentId_fkey" FOREIGN KEY ("DocumentId") REFERENCES "ClinicalDocuments"("Id") ON DELETE CASCADE;
ALTER TABLE "SpecialistTitles" ADD CONSTRAINT "SpecialistTitles_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_SessionId_fkey" FOREIGN KEY ("SessionId") REFERENCES "Sessions"("Id") ON DELETE CASCADE;
ALTER TABLE "Subscriptions" ADD CONSTRAINT "Subscriptions_PlanId_fkey" FOREIGN KEY ("PlanId") REFERENCES "Plans"("Id") ON DELETE RESTRICT;
ALTER TABLE "Subscriptions" ADD CONSTRAINT "Subscriptions_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT;
ALTER TABLE "ThemeTags" ADD CONSTRAINT "ThemeTags_ExcerptRefId_fkey" FOREIGN KEY ("ExcerptRefId") REFERENCES "ExcerptRefs"("Id") ON DELETE SET NULL;
ALTER TABLE "ThemeTags" ADD CONSTRAINT "ThemeTags_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE CASCADE;
ALTER TABLE "ThemeTags" ADD CONSTRAINT "ThemeTags_TermId_fkey" FOREIGN KEY ("TermId") REFERENCES "ThemeTerms"("Id") ON DELETE RESTRICT;
ALTER TABLE "ThemeTermChanges" ADD CONSTRAINT "ThemeTermChanges_StaffId_fkey" FOREIGN KEY ("StaffId") REFERENCES "Staff"("Id") ON DELETE RESTRICT;
ALTER TABLE "ThemeTermChanges" ADD CONSTRAINT "ThemeTermChanges_TermId_fkey" FOREIGN KEY ("TermId") REFERENCES "ThemeTerms"("Id") ON DELETE RESTRICT;
ALTER TABLE "ThemeTermSuccessions" ADD CONSTRAINT "ThemeTermSuccessions_FromTermId_fkey" FOREIGN KEY ("FromTermId") REFERENCES "ThemeTerms"("Id") ON DELETE RESTRICT;
ALTER TABLE "ThemeTermSuccessions" ADD CONSTRAINT "ThemeTermSuccessions_StaffId_fkey" FOREIGN KEY ("StaffId") REFERENCES "Staff"("Id") ON DELETE RESTRICT;
ALTER TABLE "ThemeTermSuccessions" ADD CONSTRAINT "ThemeTermSuccessions_ToTermId_fkey" FOREIGN KEY ("ToTermId") REFERENCES "ThemeTerms"("Id") ON DELETE RESTRICT;
ALTER TABLE "ThemeTerms" ADD CONSTRAINT "ThemeTerms_ParentTermId_fkey" FOREIGN KEY ("ParentTermId") REFERENCES "ThemeTerms"("Id") ON DELETE SET NULL;
ALTER TABLE "ThemeTerms" ADD CONSTRAINT "ThemeTerms_SupersededByTermId_fkey" FOREIGN KEY ("SupersededByTermId") REFERENCES "ThemeTerms"("Id") ON DELETE SET NULL;
ALTER TABLE "ThemeTerms" ADD CONSTRAINT "ThemeTerms_VocabularyId_fkey" FOREIGN KEY ("VocabularyId") REFERENCES "ThemeVocabularies"("Id") ON DELETE RESTRICT;
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_AuthorizationId_fkey" FOREIGN KEY ("AuthorizationId") REFERENCES "InsurerAuthorizations"("Id") ON DELETE SET NULL;
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_InsurerId_fkey" FOREIGN KEY ("InsurerId") REFERENCES "Insurers"("Id") ON DELETE RESTRICT;
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE RESTRICT;
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_SessionId_fkey" FOREIGN KEY ("SessionId") REFERENCES "Sessions"("Id") ON DELETE SET NULL;
ALTER TABLE "TreatmentPlans" ADD CONSTRAINT "TreatmentPlans_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE;
ALTER TABLE "UsageCounters" ADD CONSTRAINT "UsageCounters_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
CREATE VIEW "InstrumentSeries" AS (SELECT a."Id", a."PatientId", a."SessionId", a."InstrumentId", a."Score", a."AppliedAt", a."AppliedBy", a."RawAnswers", a."CreatedAt", i."Code" AS "InstrumentCode", i."SatepsiStatus" FROM "ScaleApplications" a JOIN "Instruments" i ON i."Id" = a."InstrumentId" WHERE i."SatepsiStatus" = ANY (ARRAY['nao_privativo'::text, 'favoravel'::text]));
-- Instrument catalog (seed). Re-running keeps rows already present.
insert into "Instruments"
  ("Code","Name","ItemCount","MinScore","MaxScore","SatepsiStatus","SatepsiCheckedOn",
   "LicenseMode","MayRenderItems","Enabled","StatusExplanation","SourceRef") values

  -- Consta na lista oficial de Instrumentos Não Privativos do SATEPSI, com
  -- análise em 07/05/2020. Isso NÃO é aprovação: significa que o CFP
  -- determinou que o PHQ-9 não é teste psicológico e portanto está fora da
  -- certificação. A qualidade psicométrica não é avaliada pelo CFP, e conferir
  -- respaldo científico é dever do profissional. Como fonte complementar
  -- (art. 4º), nunca pode ser base única de conclusão.
  -- Validação brasileira: Santos IS et al., Cad. Saúde Pública 2013;29(8):1533-43.
  ('PHQ-9', 'Patient Health Questionnaire-9', 9, 0, 27,
   'nao_privativo', date '2026-08-23', 'livre', true, true,
   'O CFP classificou o PHQ-9 como instrumento não privativo (SATEPSI, análise em 07/05/2020). Isso não é aprovação: significa que o CFP entende que ele não é teste psicológico e, por isso, está fora da certificação — o SATEPSI não avalia a qualidade psicométrica dos não privativos. Como fonte complementar (Res. CFP 31/2022, art. 4º), pode apoiar seu raciocínio, mas nunca ser a base única de uma conclusão. Conferir o respaldo científico é responsabilidade sua. A reprodução dos itens é liberada pelo detentor, sem necessidade de autorização.',
   'SATEPSI Instrumentos Não Privativos, análise 07/05/2020; rodapé do instrumento: "No permission required to reproduce, translate, display or distribute"'),

  -- Os dois inventários de "A Mente Vencendo o Humor" (Greenberger & Padesky),
  -- na lista de Não Privativos do SATEPSI. São o achado que faltava: foram
  -- desenhados PARA aplicação seriada em TCC, que é exatamente o uso do
  -- Anamnys — diferente do PHQ-9, que é rastreio adaptado a isso.
  --
  -- Só escore. A Guilford e o site oficial vedam expressamente reprodução em
  -- site, intranet ou plataforma, e vedam uso comercial. "MayRenderItems" fica
  -- false, e a restrição "Instruments_Render_ck" impede ligá-lo por engano,
  -- porque 'proprietario' não está na lista permitida.
  --
  -- E NÃO EXISTEM NORMAS NEM PONTOS DE CORTE. Padesky afirma isso: "We do not
  -- have established norms". Aqui isso é vantagem, não defeito — o esquema já
  -- se recusa a guardar faixa de gravidade. O valor é a curva do próprio
  -- paciente ao longo do tempo, nunca comparação com população.
  --
  -- Tradução brasileira da Artmed (2ª ed., 2017), editorial: não há estudo
  -- psicométrico brasileiro publicado. Os estudos de validade concorrente são
  -- da versão em inglês (Beal et al. 2004 para o de depressão; Cox para o de
  -- ansiedade).
  ('MOM-D', 'Inventário de Depressão — A Mente Vencendo o Humor', 19, 0, 57,
   'nao_privativo', date '2026-08-23', 'proprietario', false, true,
   'O CFP classificou os inventários de A Mente Vencendo o Humor como instrumentos não privativos (SATEPSI). Isso não é aprovação — significa que estão fora da certificação, como fonte complementar (Res. CFP 31/2022, art. 4º), nunca base única de conclusão. O Anamnys registra o escore que você obtiver, mas não exibe os itens: a Guilford e o site oficial vedam reprodução em plataformas e uso comercial. Aplique pelo livro (Artmed, 2ª ed.). Atenção clínica: os autores declaram que não existem normas nem pontos de corte estabelecidos, então leia a evolução do próprio paciente ao longo do tempo, e não o número como classificação.',
   'SATEPSI Instrumentos Não Privativos; Guilford Press FAQ e mindovermood.com/worksheets (vedação de uso em plataforma e uso comercial)'),

  ('MOM-A', 'Inventário de Ansiedade — A Mente Vencendo o Humor', 24, 0, 72,
   'nao_privativo', date '2026-08-23', 'proprietario', false, true,
   'O CFP classificou os inventários de A Mente Vencendo o Humor como instrumentos não privativos (SATEPSI). Isso não é aprovação — significa que estão fora da certificação, como fonte complementar (Res. CFP 31/2022, art. 4º), nunca base única de conclusão. O Anamnys registra o escore que você obtiver, mas não exibe os itens: a Guilford e o site oficial vedam reprodução em plataformas e uso comercial. Aplique pelo livro (Artmed, 2ª ed.). Atenção clínica: os autores declaram que não existem normas nem pontos de corte estabelecidos, então leia a evolução do próprio paciente ao longo do tempo, e não o número como classificação.',
   'SATEPSI Instrumentos Não Privativos; Guilford Press FAQ e mindovermood.com/worksheets (vedação de uso em plataforma e uso comercial)')

on conflict ("Code") do nothing;

insert into "Instruments"
  ("Code","Name","ItemCount","MinScore","MaxScore","SatepsiStatus","SatepsiCheckedOn",
   "LicenseMode","MayRenderItems","Enabled","StatusExplanation","SourceRef") values

  -- (a) falta ética — art. 12
  ('DASS-21', 'Escala de Depressão, Ansiedade e Estresse', 21, 0, 63,
   'nao_avaliado', date '2026-08-23', 'autorizacao_necessaria', false, false,
   'Este instrumento consta na lista de Testes Não Avaliados do SATEPSI. A Res. CFP 31/2022, art. 12, trata o uso de instrumento dessa lista como falta ética, e a apuração recai sobre você, não sobre o Anamnys — por isso o sistema não o oferece nem aceita registros dele. Para mudar isso, o caminho é o art. 13: peça ao seu CRP que submeta o instrumento à CCAP do CFP para avaliação.',
   'https://satepsi.cfp.org.br/testesNaoAvaliados.cfm'),

  ('HAD', 'Escala Hospitalar de Ansiedade e Depressão', 14, 0, 42,
   'nao_avaliado', date '2026-08-23', 'proprietario', false, false,
   'Este instrumento consta na lista de Testes Não Avaliados do SATEPSI. A Res. CFP 31/2022, art. 12, trata o uso de instrumento dessa lista como falta ética, e a apuração recai sobre você, não sobre o Anamnys — por isso o sistema não o oferece nem aceita registros dele. Para mudar isso, o caminho é o art. 13: peça ao seu CRP que submeta o instrumento à CCAP do CFP para avaliação.',
   'https://satepsi.cfp.org.br/testesNaoAvaliados.cfm'),

  ('ROSENBERG', 'Escala de Autoestima de Rosenberg', 10, 0, 30,
   'nao_avaliado', date '2026-08-23', 'autorizacao_necessaria', false, false,
   'Este instrumento consta na lista de Testes Não Avaliados do SATEPSI. A Res. CFP 31/2022, art. 12, trata o uso de instrumento dessa lista como falta ética, e a apuração recai sobre você, não sobre o Anamnys — por isso o sistema não o oferece nem aceita registros dele. Para mudar isso, o caminho é o art. 13: peça ao seu CRP que submeta o instrumento à CCAP do CFP para avaliação.',
   'https://satepsi.cfp.org.br/testesNaoAvaliados.cfm'),

  ('EPDS', 'Escala de Depressão Pós-Natal de Edimburgo', 10, 0, 30,
   'nao_avaliado', date '2026-08-23', 'autorizacao_necessaria', false, false,
   'Este instrumento consta na lista de Testes Não Avaliados do SATEPSI. A Res. CFP 31/2022, art. 12, trata o uso de instrumento dessa lista como falta ética, e a apuração recai sobre você, não sobre o Anamnys — por isso o sistema não o oferece nem aceita registros dele. Para mudar isso, o caminho é o art. 13: peça ao seu CRP que submeta o instrumento à CCAP do CFP para avaliação.',
   'https://satepsi.cfp.org.br/testesNaoAvaliados.cfm'),

  ('MBI', 'Maslach Burnout Inventory', 22, 0, 132,
   'nao_avaliado', date '2026-08-23', 'proprietario', false, false,
   'Este instrumento consta na lista de Testes Não Avaliados do SATEPSI. A Res. CFP 31/2022, art. 12, trata o uso de instrumento dessa lista como falta ética, e a apuração recai sobre você, não sobre o Anamnys — por isso o sistema não o oferece nem aceita registros dele. Para mudar isso, o caminho é o art. 13: peça ao seu CRP que submeta o instrumento à CCAP do CFP para avaliação. Além disso, é obra proprietária: exibir os itens exigiria licença do detentor.',
   'https://satepsi.cfp.org.br/testesNaoAvaliados.cfm'),

  ('BSQ', 'Body Shape Questionnaire', 34, 34, 204,
   'nao_avaliado', date '2026-08-23', 'autorizacao_necessaria', false, false,
   'Este instrumento consta na lista de Testes Não Avaliados do SATEPSI. A Res. CFP 31/2022, art. 12, trata o uso de instrumento dessa lista como falta ética, e a apuração recai sobre você, não sobre o Anamnys — por isso o sistema não o oferece nem aceita registros dele. Para mudar isso, o caminho é o art. 13: peça ao seu CRP que submeta o instrumento à CCAP do CFP para avaliação.',
   'https://satepsi.cfp.org.br/testesNaoAvaliados.cfm'),

  -- (b) sem classificação. Eu havia habilitado estes dois presumindo que a CCAP
  -- os classificaria como não privativos, do mesmo jeito que fez com o PHQ-9.
  -- A semelhança é grande, e a presunção continua sendo presunção — que é
  -- exatamente o que não se pode fazer aqui. Desligados até o art. 13 correr.
  ('GAD-7', 'Generalized Anxiety Disorder-7', 7, 0, 21,
   'sem_classificacao', null, 'livre', false, false,
   'O CFP ainda não se pronunciou sobre o GAD-7: ele não consta em nenhuma lista do SATEPSI — nem como não privativo, nem como vedado. Isso é diferente de estar proibido. O art. 12 tipifica falta ética por lista, e o GAD-7 não está em nenhuma; o art. 5º lhe dá a prerrogativa de escolher instrumentos fundamentados na literatura científica, e ele tem validação brasileira publicada (Moreno et al., 2016). Por isso o Anamnys não o oferece no catálogo padrão, mas registra seus escores se você aderir explicitamente, ciente de que a classificação está pendente e pode mudar. O que o app nunca fará é exibir os itens: se a CCAP vier a considerá-lo teste psicológico, a aplicação informatizada dependeria de manual aprovado e estudo de equivalência. Para resolver a pendência, o caminho é o art. 13 — pedir ao seu CRP que o submeta à CCAP.',
   'https://satepsi.cfp.org.br/faq.cfm'),

  ('PCL-5', 'PTSD Checklist for DSM-5', 20, 0, 80,
   'sem_classificacao', null, 'dominio_publico', false, false,
   'O CFP ainda não se pronunciou sobre o PCL-5: ele não consta em nenhuma lista do SATEPSI, o que é diferente de estar proibido. O instrumento é de domínio público (National Center for PTSD) e tem adaptação transcultural brasileira publicada (Osório et al., 2017), mas domínio público não substitui classificação do CFP. Fora do catálogo padrão; seus escores podem ser registrados mediante adesão explícita sua, ciente da pendência. Os itens não são exibidos pelo app. Para resolver a pendência, peça ao seu CRP que o submeta à CCAP (Res. CFP 31/2022, art. 13).',
   'https://satepsi.cfp.org.br/faq.cfm'),

  -- (c) direito autoral. Estes dois são testes psicológicos com parecer
  -- FAVORÁVEL — o CFP permitiria. Ficam desligados por causa da editora.
  -- "MayRenderItems" nunca pode virar true aqui: "Instruments_Render_ck"
  -- recusa em 'proprietario'.
  ('BDI-2', 'Inventário de Depressão de Beck — 2ª edição', 21, 0, 63,
   'favoravel', date '2026-08-23', 'proprietario', false, false,
   'O CFP não impede o uso: o BDI-2 é teste psicológico com parecer favorável no SATEPSI. O impedimento é de direito autoral — a obra é da Hogrefe, com venda restrita a psicólogos mediante CRP e plataforma de aplicação própria. O Anamnys não pode exibir os itens sem contrato. Aplique pelo material oficial que você adquiriu; assim que a habilitação comercial existir, você poderá lançar aqui o escore obtido.',
   'Hogrefe Brasil — Escalas Beck'),

  ('BAI', 'Inventário de Ansiedade de Beck', 21, 0, 63,
   'favoravel', date '2026-08-23', 'proprietario', false, false,
   'O CFP não impede o uso: o BAI é teste psicológico com parecer favorável no SATEPSI. O impedimento é de direito autoral, igual ao do BDI-2 — obra da Hogrefe, venda restrita a psicólogos mediante CRP. Aplique pelo material oficial; o Anamnys não exibe os itens sem contrato com a editora.',
   'Hogrefe Brasil — Escalas Beck'),

  -- (b) + (c): sem classificação no SATEPSI E com uso digital vedado pela
  -- licença. Dois impedimentos independentes, ambos suficientes sozinhos.
  ('ORS', 'Outcome Rating Scale', 4, 0, 40,
   'sem_classificacao', null, 'vedado_digital', false, false,
   'Dois impedimentos independentes. O CFP ainda não se pronunciou sobre a ORS — ela não consta em nenhuma lista do SATEPSI, o que por si só a mantém fora do catálogo padrão. Mas o segundo impedimento é mais duro e não se resolve com adesão sua: a licença gratuita do autor cobre apenas papel e caneta, e veda expressamente o uso digital das escalas. Registrar escores aqui exigiria acordo direto com o detentor, além da classificação pela CCAP (art. 13).',
   'scottdmiller.com/downloadmeasures'),

  ('SRS', 'Session Rating Scale', 4, 0, 40,
   'sem_classificacao', null, 'vedado_digital', false, false,
   'Mesma situação da ORS: sem classificação no SATEPSI, e com uso digital das escalas expressamente vedado pela licença do autor. O segundo impedimento não se resolve com adesão sua — depende de acordo com o detentor.',
   'scottdmiller.com/downloadmeasures')

on conflict ("Code") do nothing;

-- Conformity rulesets, Res. CFP 006/2019 (seed)
insert into "ConformityRulesets"
  ("DocumentKind","Version","ArticleRef","Elements","Prohibitions","EffectiveFrom") values

  -- DECLARAÇÃO — registra prestação de serviço, e nada além disso.
  -- Note que a norma NÃO pede identificação do solicitante aqui: a declaração
  -- é sobre quem foi atendido.
  ('declaracao', 'cfp-006-2019.1', 'Art. 9º, §§1º e 2º; Art. 5º §8º; Art. 17',
   '["titulo_declaracao",
     "nome_pessoa_atendida",
     "finalidade",
     "local_dias_horarios_e_duracao_do_acompanhamento",
     "local_emissao",
     "data_emissao",
     "carimbo",
     "nome_psicologo",
     "inscricao_crp",
     "assinatura",
     "laudas_numeradas_rubricadas",
     "prazo_validade"]',
   -- Art. 9º §1º. A vedação é o coração da declaração: é o que a separa do
   -- atestado. Documento que descreve estado psicológico não é declaração.
   '["sintomas_situacoes_ou_estados_psicologicos"]',
   '2019-06-01'),

  -- ATESTADO PSICOLÓGICO — certifica situação, estado ou funcionamento
  -- psicológico com base em avaliação psicológica.
  ('atestado', 'cfp-006-2019.1', 'Art. 10, §§5º e 6º; Art. 5º §8º; Art. 17',
   '["titulo_atestado_psicologico",
     "nome_pessoa_ou_instituicao_atendida",
     "nome_solicitante",
     "finalidade",
     "descricao_condicoes_psicologicas",
     "local_emissao",
     "data_emissao",
     "carimbo",
     "nome_psicologo",
     "inscricao_crp",
     "laudas_numeradas_rubricadas",
     "assinatura",
     "prazo_validade"]',
   -- Art. 10 §5º: texto corrido, separado só por pontuação, sem parágrafos,
   -- para evitar adulteração; havendo parágrafo, preencher com traços. E o
   -- documento restringe-se à informação solicitada.
   '["quebra_de_paragrafo_sem_preenchimento",
     "informacao_alem_do_solicitado"]',
   '2019-06-01'),

  -- RELATÓRIO PSICOLÓGICO — cinco itens. Sem referências obrigatórias.
  ('relatorio', 'cfp-006-2019.1', 'Art. 11, §§1º a 6º; Art. 5º §8º; Art. 17',
   '["identificacao",
     "titulo_relatorio_psicologico",
     "nome_pessoa_ou_instituicao_atendida",
     "nome_solicitante",
     "finalidade",
     "nome_autor_e_inscricao_crp",
     "descricao_demanda",
     "procedimento",
     "referencial_teorico",
     "pessoas_ouvidas_numero_de_encontros_e_duracao",
     "analise",
     "conclusao",
     "local_emissao",
     "data_emissao",
     "carimbo",
     "nome_psicologo",
     "inscricao_crp",
     "laudas_numeradas_rubricadas",
     "assinatura",
     "prazo_validade"]',
   -- Art. 11 §5º III e Art. 6º §5º / Art. 11 III.
   '["afirmacao_sem_fonte_ou_sustentacao",
     "descricao_literal_das_sessoes"]',
   '2019-06-01'),

  -- RELATÓRIO MULTIPROFISSIONAL — modalidade própria do Art. 12, não é uma
  -- variação do relatório psicológico: a autoria é coletiva, os procedimentos
  -- privativos da Psicologia vêm separados e cada profissional assina a sua
  -- análise. Faltava inteiramente no rascunho anterior.
  ('relatorio_multiprofissional', 'cfp-006-2019.1', 'Art. 12, §§1º a 9º; Art. 5º §8º; Art. 17',
   '["identificacao",
     "titulo_relatorio_multiprofissional",
     "nome_pessoa_ou_instituicao_atendida",
     "nome_solicitante",
     "finalidade",
     "nomes_autores_categorias_e_registros_profissionais",
     "descricao_demanda",
     "procedimento",
     "procedimentos_privativos_da_psicologia_em_secao_separada",
     "analise",
     "analise_identificada_por_profissional_e_categoria",
     "conclusao",
     "local_emissao",
     "data_emissao",
     "carimbo",
     "nomes_profissionais",
     "inscricoes_profissionais",
     "laudas_numeradas_rubricadas",
     "assinatura_do_psicologo",
     "prazo_validade"]',
   -- Art. 12 §7º remete ao Art. 11 §5º, então as vedações do relatório valem.
   '["afirmacao_sem_fonte_ou_sustentacao",
     "descricao_literal_das_sessoes"]',
   '2019-06-01'),

  -- LAUDO PSICOLÓGICO — seis itens, obrigatoriamente em forma de itens, e
  -- referências obrigatórias. Não existe item "metodologia": o referencial
  -- teórico-metodológico é conteúdo do Procedimento (Art. 13 §4º).
  ('laudo', 'cfp-006-2019.1', 'Art. 13, §§1º a 7º; Art. 5º §8º; Art. 17',
   '["secoes_em_forma_de_itens",
     "identificacao",
     "titulo_laudo_psicologico",
     "nome_pessoa_ou_instituicao_atendida",
     "nome_solicitante",
     "finalidade",
     "nome_autor_e_inscricao_crp",
     "descricao_demanda",
     "procedimento",
     "referencial_teorico_metodologico",
     "pessoas_ouvidas_numero_de_encontros_e_duracao",
     "analise",
     "conclusao",
     "local_emissao",
     "data_emissao",
     "carimbo",
     "nome_psicologo",
     "inscricao_crp",
     "laudas_numeradas_rubricadas",
     "assinatura",
     "referencias",
     "prazo_validade"]',
   -- Art. 13 §5º I e III.
   '["descricao_literal_das_sessoes",
     "afirmacao_sem_fonte_ou_sustentacao"]',
   '2019-06-01'),

  -- PARECER PSICOLÓGICO — cinco itens, SEM procedimento, com referências
  -- obrigatórias e com exigência extra na identificação: a titulação que
  -- comprove conhecimento específico no assunto (Art. 14 §2º V).
  ('parecer', 'cfp-006-2019.1', 'Art. 14, §§1º a 6º; Art. 5º §8º; Art. 17',
   '["secoes_em_forma_de_itens",
     "identificacao",
     "titulo_parecer_psicologico",
     "nome_pessoa_ou_instituicao_objeto_do_questionamento",
     "nome_solicitante",
     "finalidade",
     "nome_autor_inscricao_crp_e_titulacao",
     "descricao_demanda",
     "analise",
     "conclusao",
     "local_emissao",
     "data_emissao",
     "carimbo",
     "nome_psicologo",
     "inscricao_crp",
     "laudas_numeradas_rubricadas",
     "assinatura",
     "referencias",
     "prazo_validade"]',
   -- Art. 14, inciso IV: o parecer NÃO é documento resultante de processo de
   -- avaliação psicológica ou de intervenção psicológica. Parecer que conclui
   -- a partir de avaliação é laudo com o título errado.
   '["resultado_de_avaliacao_ou_intervencao_psicologica"]',
   '2019-06-01')

on conflict ("DocumentKind","Version") do nothing;

-- ── theme vocabulary (F-02) ──────────────────────────────────────────────────
-- Mental health only. The per-specialty structure stays in the schema, but no
-- other specialty is seeded while the product is positioned for psychology.
--
-- O QUE A D-01 PERMITE E O QUE NÃO PERMITE, porque a diferença decide o que
-- pode ser semeado hoje:
--
--   ACRESCENTAR termo é seguro. Nenhuma série existente muda de significado —
--   'trabalho' continua querendo dizer trabalho depois que 'assedio_no_trabalho'
--   passa a existir. O único efeito é que a série do termo novo começa na data
--   em que ele entrou, e é exatamente para isso que existe "IntroducedOn".
--
--   RENOMEAR, DIVIDIR ou FUNDIR termo não é seguro, e continua bloqueado pela
--   D-01. É o caso de dividir 'ansiedade' em 'generalizada' e 'social': dois
--   anos de marcação anterior deixariam de ter sentido. Quando essa regra for
--   escrita, o caminho já está no esquema — "SupersededByTermId" liga o termo
--   antigo ao novo, e a série se remonta pela ligação.
--
-- Por isso os termos abaixo entram por acréscimo, e os recortes de trabalho e
-- imigração entram como FILHOS ("ParentTermId") em vez de substituir os termos
-- amplos. Uma consulta de rollup soma filho no pai, e a série de 'trabalho'
-- segue contínua de ponta a ponta.
-- Superado em 2026-10-21: a D-01 permite renomear, dividir e fundir sem mover marcações (documentation/23-theme-vocabulary.md).
insert into "ThemeVocabularies" ("Version","PublishedAt","Active")
  values ('mh-1', now(), true)
on conflict ("Version") do nothing;

-- Termos de primeiro nível.
insert into "ThemeTerms" ("VocabularyId","Code","Label")
select v."Id", t.code, t.label
  from "ThemeVocabularies" v
  cross join (values
    -- conjunto original
    ('sono',            'Sono'),
    ('humor',           'Humor'),
    ('ansiedade',       'Ansiedade'),
    ('trabalho',        'Trabalho'),
    ('familia',         'Família'),
    ('relacionamentos', 'Relacionamentos'),
    ('autocuidado',     'Autocuidado'),
    ('luto',            'Luto'),
    ('imagem_corporal', 'Imagem corporal'),
    ('alimentacao',     'Alimentação'),
    ('uso_substancias', 'Uso de substâncias'),
    ('estudos',         'Estudos'),
    ('financas',        'Finanças'),
    ('sexualidade',     'Sexualidade'),
    ('medicacao',       'Medicação'),

    -- Estados que apareciam diluídos em 'humor' e não se deixavam acompanhar.
    ('raiva_irritabilidade',    'Raiva e irritabilidade'),
    ('culpa_vergonha',          'Culpa e vergonha'),
    ('solidao',                 'Solidão'),
    ('motivacao_procrastinacao','Motivação e procrastinação'),

    -- RISCO — NÃO SEMEAR. 'ideacao_suicida' e 'autolesao' foram propostos e
    -- descartados. Registro do porquê, para que ninguém os acrescente de novo
    -- achando que é esquecimento:
    --
    --   1. Quem aplica a etiqueta é a IA. O F-02 restringe o prompt de
    --      estruturação ao vocabulário ativo, e "ThemeTags"."CreatedBy" tem
    --      default 'ai'. Máquina escolhendo 'ideacao_suicida' é máquina
    --      emitindo inferência de risco — a linha do Manual Orientativo do
    --      CFP (2025).
    --   2. A nota já diz, e diz melhor. Na prosa está o entendimento do
    --      profissional, com a nuance que fez daquilo um julgamento, escrito e
    --      assinado por ele. A etiqueta achata isso numa palavra e reatribui a
    --      autoria ao sistema.
    --   3. A série longitudinal não serve. Para 'sono' a tendência é o dado;
    --      para risco, decide-se na primeira menção, não pela curva. E a
    --      detecção de ausência (F-12) geraria "registrado em 4 das 9
    --      primeiras sessões; sem registro nas 11 seguintes" — afirmação de
    --      que o risco cessou, produzida por software.
    --   4. Parece rede de proteção e não é. O sistema vê só o que foi escrito
    --      em nota estruturada. Paciente em risco pode nunca dizer as palavras.
    --      Sinal silenciosamente incompleto com cara de vigilância é pior do
    --      que sinal nenhum.
    --   5. O esquema não consegue garantir "só humano aplica este termo".
    --      Seria convenção, não restrição, e para isto convenção não serve.
    --
    -- Se um dia o risco precisar de estrutura, entra como plano de segurança
    -- criado e assinado deliberadamente pelo profissional — nunca como termo
    -- extraível deste vocabulário.

    -- 'violencia_domestica' — NÃO SEMEAR. Descartado por motivo diferente do
    -- que derrubou os termos de risco acima. Não é conclusão clínica: é fato
    -- relatado, como 'luto'. Mas:
    --
    --   1. A detecção de ausência (F-12) geraria "registrada em 4 das 9
    --      primeiras sessões; sem registro nas 11 seguintes". Em violência
    --      doméstica o relato parar é característica conhecida do ciclo, e a
    --      frase renderiza o oposto disso. Pior aqui do que na ideação
    --      suicida: lá o silêncio é ambíguo, aqui o sistema inverte o sinal.
    --   2. Existe DEVER LEGAL DE NOTIFICAR. Lei 10.778/2003, art. 1º —
    --      notificação compulsória dos casos com indícios ou confirmação de
    --      violência contra a mulher atendida em serviços de saúde públicos E
    --      PRIVADOS; a Lei 13.931/2019 acrescentou comunicação à autoridade
    --      policial em 24 h. Para criança e adolescente, ECA art. 13,
    --      comunicação ao Conselho Tutelar. O alcance disso sobre o psicólogo
    --      autônomo é matéria em disputa, e o produto não decide por ele.
    --   3. Etiqueta estruturada e consultável não é a frase na prosa. É prova
    --      legível por máquina de que o caso foi identificado pelo sistema, em
    --      prontuário requisitável, sem registro de que algo foi feito. Isso
    --      não protege o profissional: expõe.
    --
    -- Violência no prontuário não é tema, é gatilho de um dever. O que precisa
    -- ser modelado é o dever e o ATO — quem notificou, quando, a quem —, não o
    -- assunto. Mesmo caminho do plano de segurança.
    --
    -- 'discriminacao' FICA. Testado contra os mesmos critérios e não compartilha
    -- nenhum: a IA não infere estado psicológico ao marcá-lo, a recorrência ao
    -- longo do acompanhamento tem uso clínico real, e não há dever legal
    -- pendurado. Mesma natureza de 'luto' e 'desemprego'.
    ('discriminacao',           'Discriminação'),

    ('dor_saude_fisica',        'Dor e saúde física'),
    ('sentido_espiritualidade', 'Sentido e espiritualidade'),
    ('parentalidade',           'Parentalidade'),
    ('identidade_genero',       'Identidade de gênero'),
    ('uso_de_telas',            'Uso de telas'),
    ('transicoes_de_vida',      'Transições de vida'),
    ('envelhecimento',          'Envelhecimento'),

    -- Raiz nova. Os recortes vêm abaixo, como filhos.
    ('imigracao',               'Imigração')
  ) as t(code,label)
 where v."Version" = 'mh-1'
on conflict ("VocabularyId","Code") do nothing;

-- Termos de segundo nível. O pai é resolvido pelo código, então esta parte pode
-- rodar quantas vezes for preciso e continua idempotente.
insert into "ThemeTerms" ("VocabularyId","Code","Label","ParentTermId")
select v."Id", t.code, t.label, p."Id"
  from "ThemeVocabularies" v
  join "ThemeTerms" p on p."VocabularyId" = v."Id"
  join (values
    -- sob 'trabalho'
    ('trabalho', 'assedio_no_trabalho',        'Assédio no trabalho'),
    ('trabalho', 'conflito_no_trabalho',       'Conflito no trabalho'),
    ('trabalho', 'sobrecarga_jornada',         'Sobrecarga e jornada'),
    ('trabalho', 'inseguranca_no_emprego',     'Insegurança no emprego'),
    ('trabalho', 'retorno_ao_trabalho',        'Retorno ao trabalho'),
    ('trabalho', 'limites_trabalho_vida',      'Limites entre trabalho e vida'),

    -- sob 'imigracao'
    ('imigracao','adaptacao_cultural',         'Adaptação cultural'),
    ('imigracao','saudade_desenraizamento',    'Saudade e desenraizamento'),
    ('imigracao','barreira_linguistica',       'Barreira linguística'),
    ('imigracao','familia_a_distancia',        'Família à distância'),
    ('imigracao','status_migratorio',          'Incerteza de status migratório'),
    ('imigracao','revalidacao_recomeco',       'Revalidação e recomeço profissional')
  ) as t(parent_code, code, label) on t.parent_code = p."Code"
 where v."Version" = 'mh-1'
on conflict ("VocabularyId","Code") do nothing;


-- A discarded record takes no new rows (design/specs/2026-10-28-retention-panel-design.md section 3). FOR KEY SHARE
-- waits for an open discard (it holds the patient row FOR UPDATE) and then reads the committed row, so an insert that
-- races the discard fails once the discard commits. SQLSTATE ANDIS is mapped by the server (Retention/DiscardedPatient).
CREATE OR REPLACE FUNCTION "Patients_not_discarded"() RETURNS trigger LANGUAGE plpgsql AS $fn$
DECLARE
  discarded timestamp with time zone;
BEGIN
  IF NEW."PatientId" IS NULL THEN
    RETURN NEW;
  END IF;
  SELECT p."DiscardedAt" INTO discarded FROM "Patients" p WHERE p."Id" = NEW."PatientId" FOR KEY SHARE;
  IF discarded IS NOT NULL THEN
    RAISE EXCEPTION 'patient record % was discarded', NEW."PatientId" USING ERRCODE = 'ANDIS';
  END IF;
  RETURN NEW;
END
$fn$;
DO $$
DECLARE
  t text;
BEGIN
  FOREACH t IN ARRAY ARRAY['Appointments', 'AppointmentSeries', 'BookingHolds', 'ClinicalDocuments', 'DisclosureAuthorizations',
                           'Dossiers', 'ExternalDocuments', 'FollowUpItems', 'InsurerAuthorizations', 'IntakeResponses',
                           'MedicationEntries', 'Notes', 'PatientDiagnoses', 'PatientInvitations', 'RecordingConsents',
                           'ScaleApplications', 'Sessions', 'TreatmentPlans'] LOOP
    EXECUTE format('DROP TRIGGER IF EXISTS %I ON %I', t || '_patient_not_discarded', t);
    EXECUTE format('CREATE TRIGGER %I BEFORE INSERT ON %I FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"()',
                   t || '_patient_not_discarded', t);
  END LOOP;
END $$;

-- F-45: the integrity chain is append-only (design/specs/2026-11-03-integrity-chain-design.md section 2). A seal accepts
-- only DiscardedAt going from null to a value; anchors accept nothing.
CREATE OR REPLACE FUNCTION "IntegritySeals_append_only"() RETURNS trigger LANGUAGE plpgsql AS $fn$
BEGIN
  IF TG_OP = 'DELETE' THEN
    RAISE EXCEPTION 'integrity seals are append-only';
  END IF;
  IF OLD."DiscardedAt" IS NULL AND NEW."DiscardedAt" IS NOT NULL
     AND (NEW."Id", NEW."ProviderId", NEW."Sequence", NEW."SubjectType", NEW."SubjectId", NEW."ContentHash",
          NEW."PreviousHash", NEW."Hash", NEW."SealedAt", NEW."Retroactive")
         IS NOT DISTINCT FROM
         (OLD."Id", OLD."ProviderId", OLD."Sequence", OLD."SubjectType", OLD."SubjectId", OLD."ContentHash",
          OLD."PreviousHash", OLD."Hash", OLD."SealedAt", OLD."Retroactive") THEN
    RETURN NEW;
  END IF;
  RAISE EXCEPTION 'integrity seals are append-only';
END
$fn$;
DROP TRIGGER IF EXISTS "IntegritySeals_append_only" ON "IntegritySeals";
CREATE TRIGGER "IntegritySeals_append_only" BEFORE UPDATE OR DELETE ON "IntegritySeals"
  FOR EACH ROW EXECUTE FUNCTION "IntegritySeals_append_only"();

CREATE OR REPLACE FUNCTION "IntegrityAnchors_append_only"() RETURNS trigger LANGUAGE plpgsql AS $fn$
BEGIN
  RAISE EXCEPTION 'integrity anchors are append-only';
END
$fn$;
DROP TRIGGER IF EXISTS "IntegrityAnchors_append_only" ON "IntegrityAnchors";
CREATE TRIGGER "IntegrityAnchors_append_only" BEFORE UPDATE OR DELETE ON "IntegrityAnchors"
  FOR EACH ROW EXECUTE FUNCTION "IntegrityAnchors_append_only"();
CREATE OR REPLACE FUNCTION "Integrity_no_truncate"() RETURNS trigger LANGUAGE plpgsql AS $fn$
BEGIN
  RAISE EXCEPTION 'integrity tables are append-only';
END
$fn$;
DROP TRIGGER IF EXISTS "IntegritySeals_no_truncate" ON "IntegritySeals";
CREATE TRIGGER "IntegritySeals_no_truncate" BEFORE TRUNCATE ON "IntegritySeals"
  FOR EACH STATEMENT EXECUTE FUNCTION "Integrity_no_truncate"();
DROP TRIGGER IF EXISTS "IntegrityAnchors_no_truncate" ON "IntegrityAnchors";
CREATE TRIGGER "IntegrityAnchors_no_truncate" BEFORE TRUNCATE ON "IntegrityAnchors"
  FOR EACH STATEMENT EXECUTE FUNCTION "Integrity_no_truncate"();
CREATE TABLE IF NOT EXISTS "BackupRuns" (
    "Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    "Kind" text NOT NULL,
    "StartedAt" timestamp with time zone NOT NULL,
    "FinishedAt" timestamp with time zone NOT NULL,
    "Outcome" text NOT NULL,
    "Bytes" bigint,
    "ErrorCode" text,
    "BackupName" text,
    CONSTRAINT "BackupRuns_Kind_ck" CHECK ("Kind" IN ('full', 'files', 'retention')),
    CONSTRAINT "BackupRuns_Outcome_ck" CHECK ("Outcome" IN ('ok', 'failed'))
);
CREATE INDEX IF NOT EXISTS "BackupRuns_Kind_FinishedAt_idx" ON "BackupRuns" ("Kind", "FinishedAt" DESC);

CREATE TABLE IF NOT EXISTS "BackupAlerts" (
    "Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    "Check" text NOT NULL,
    "OpenedAt" timestamp with time zone NOT NULL,
    "ClosedAt" timestamp with time zone,
    "NotifiedAt" timestamp with time zone
);
CREATE UNIQUE INDEX IF NOT EXISTS "BackupAlerts_OpenCheck_key" ON "BackupAlerts" ("Check") WHERE "ClosedAt" IS NULL;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'anamnys_backup_agent') THEN
    CREATE ROLE anamnys_backup_agent NOLOGIN;
  END IF;
EXCEPTION WHEN duplicate_object THEN NULL;
END
$$;

GRANT INSERT ON "BackupRuns" TO anamnys_backup_agent;
GRANT SELECT ON "Providers", "Patients", "Notes", "NoteSections", "ClinicalDocuments", "ExternalDocuments",
                "IntegritySeals", "IntegrityAnchors", "AuditEntries", "Dossiers", "ShareLinks"
    TO anamnys_backup_agent;
CREATE TABLE IF NOT EXISTS "ProviderHolidaySettings" (
    "ProviderId" uuid PRIMARY KEY,
    "WorksOnHolidays" boolean DEFAULT false NOT NULL,
    "DisabledHolidays" text[] DEFAULT '{}' NOT NULL
);
ALTER TABLE "ProviderHolidaySettings" DROP CONSTRAINT IF EXISTS "ProviderHolidaySettings_ProviderId_fkey";
ALTER TABLE "ProviderHolidaySettings" ADD CONSTRAINT "ProviderHolidaySettings_ProviderId_fkey"
    FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'AvailabilityRules_ProviderId_fkey') THEN
    ALTER TABLE "AvailabilityRules" ADD CONSTRAINT "AvailabilityRules_ProviderId_fkey"
      FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'AvailabilityExceptions_ProviderId_fkey') THEN
    ALTER TABLE "AvailabilityExceptions" ADD CONSTRAINT "AvailabilityExceptions_ProviderId_fkey"
      FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
END $$;

CREATE INDEX IF NOT EXISTS "AvailabilityRules_Provider_EffectiveFrom_idx" ON "AvailabilityRules" ("ProviderId", "EffectiveFrom");

-- One header per version of the weekly hours: a version where every day is "Não atendo" is a header with no rules,
-- so it can be shown and cancelled. Rules belong to a version and keep its EffectiveFrom/EffectiveTo.
CREATE TABLE IF NOT EXISTS "AvailabilityVersions" (
    "Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    "ProviderId" uuid NOT NULL,
    "EffectiveFrom" date NOT NULL,
    "EffectiveTo" date,
    "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL
);
ALTER TABLE "AvailabilityVersions" DROP CONSTRAINT IF EXISTS "AvailabilityVersions_ProviderId_fkey";
ALTER TABLE "AvailabilityVersions" ADD CONSTRAINT "AvailabilityVersions_ProviderId_fkey"
    FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "AvailabilityVersions" DROP CONSTRAINT IF EXISTS "AvailabilityVersions_Range_ck";
ALTER TABLE "AvailabilityVersions" ADD CONSTRAINT "AvailabilityVersions_Range_ck"
    CHECK ((("EffectiveTo" IS NULL) OR ("EffectiveTo" >= "EffectiveFrom")));
ALTER TABLE "AvailabilityVersions" DROP CONSTRAINT IF EXISTS "AvailabilityVersions_Provider_EffectiveFrom_key";
ALTER TABLE "AvailabilityVersions" ADD CONSTRAINT "AvailabilityVersions_Provider_EffectiveFrom_key" UNIQUE ("ProviderId", "EffectiveFrom");

-- Rules written before this file (none are expected) get a header per provider and start date.
ALTER TABLE "AvailabilityRules" ADD COLUMN IF NOT EXISTS "VersionId" uuid;
INSERT INTO "AvailabilityVersions" ("ProviderId", "EffectiveFrom", "EffectiveTo")
SELECT DISTINCT ON ("ProviderId", "EffectiveFrom") "ProviderId", "EffectiveFrom", "EffectiveTo"
  FROM "AvailabilityRules"
 WHERE "VersionId" IS NULL
 ORDER BY "ProviderId", "EffectiveFrom", "EffectiveTo" NULLS FIRST
ON CONFLICT ("ProviderId", "EffectiveFrom") DO NOTHING;
UPDATE "AvailabilityRules" r
   SET "VersionId" = v."Id", "EffectiveTo" = v."EffectiveTo"
  FROM "AvailabilityVersions" v
 WHERE r."VersionId" IS NULL AND v."ProviderId" = r."ProviderId" AND v."EffectiveFrom" = r."EffectiveFrom";
ALTER TABLE "AvailabilityRules" ALTER COLUMN "VersionId" SET NOT NULL;
ALTER TABLE "AvailabilityRules" DROP CONSTRAINT IF EXISTS "AvailabilityRules_VersionId_fkey";
ALTER TABLE "AvailabilityRules" ADD CONSTRAINT "AvailabilityRules_VersionId_fkey"
    FOREIGN KEY ("VersionId") REFERENCES "AvailabilityVersions"("Id") ON DELETE CASCADE;
CREATE INDEX IF NOT EXISTS "AvailabilityRules_VersionId_idx" ON "AvailabilityRules" ("VersionId");

-- A reason longer than the limit (none is written before this delivery) is cut, so the check can be added.
UPDATE "AvailabilityExceptions" SET "Reason" = left("Reason", 200) WHERE char_length("Reason") > 200;
ALTER TABLE "AvailabilityExceptions" DROP CONSTRAINT IF EXISTS "AvailabilityExceptions_Reason_ck";
ALTER TABLE "AvailabilityExceptions" ADD CONSTRAINT "AvailabilityExceptions_Reason_ck"
    CHECK ((("Reason" IS NULL) OR (char_length("Reason") <= 200)));

-- This file owns the full, current action list: a re-run keeps it as it is.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%appointment_outside_availability%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text]))));
  END IF;
END $$;

ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "Interval" integer DEFAULT 1 NOT NULL;
ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "Weekday" integer;
ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "StartTime" time without time zone;
ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "Timezone" text DEFAULT 'America/Sao_Paulo' NOT NULL;
ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "OccurrenceCount" integer;
ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "GeneratedUntil" date;
ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "PreviousSeriesId" uuid;
ALTER TABLE "AppointmentSeries" ADD COLUMN IF NOT EXISTS "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL;
UPDATE "AppointmentSeries" SET "Weekday" = extract(dow FROM "StartsOn")::integer WHERE "Weekday" IS NULL;
UPDATE "AppointmentSeries" SET "StartTime" = time '00:00' WHERE "StartTime" IS NULL;
UPDATE "AppointmentSeries" SET "EndsOn" = "StartsOn" WHERE "EndsOn" < "StartsOn";
ALTER TABLE "AppointmentSeries" ALTER COLUMN "Weekday" SET NOT NULL;
ALTER TABLE "AppointmentSeries" ALTER COLUMN "StartTime" SET NOT NULL;

ALTER TABLE "AppointmentSeries" DROP CONSTRAINT IF EXISTS "AppointmentSeries_Interval_ck";
ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_Interval_ck" CHECK ((("Interval" >= 1) AND ("Interval" <= 2)));
ALTER TABLE "AppointmentSeries" DROP CONSTRAINT IF EXISTS "AppointmentSeries_Weekday_ck";
ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_Weekday_ck" CHECK ((("Weekday" >= 0) AND ("Weekday" <= 6)));
ALTER TABLE "AppointmentSeries" DROP CONSTRAINT IF EXISTS "AppointmentSeries_OccurrenceCount_ck";
ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_OccurrenceCount_ck"
    CHECK ((("OccurrenceCount" IS NULL) OR (("OccurrenceCount" >= 1) AND ("OccurrenceCount" <= 520))));
ALTER TABLE "AppointmentSeries" DROP CONSTRAINT IF EXISTS "AppointmentSeries_End_ck";
ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_End_ck" CHECK ((("EndsOn" IS NULL) OR ("OccurrenceCount" IS NULL)));
ALTER TABLE "AppointmentSeries" DROP CONSTRAINT IF EXISTS "AppointmentSeries_Range_ck";
ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_Range_ck" CHECK ((("EndsOn" IS NULL) OR ("EndsOn" >= "StartsOn")));

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'AppointmentSeries_ProviderId_fkey') THEN
    ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_ProviderId_fkey"
      FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
END $$;
ALTER TABLE "AppointmentSeries" DROP CONSTRAINT IF EXISTS "AppointmentSeries_PreviousSeriesId_fkey";
ALTER TABLE "AppointmentSeries" ADD CONSTRAINT "AppointmentSeries_PreviousSeriesId_fkey"
    FOREIGN KEY ("PreviousSeriesId") REFERENCES "AppointmentSeries"("Id") ON DELETE SET NULL;
CREATE INDEX IF NOT EXISTS "AppointmentSeries_PatientId_idx" ON "AppointmentSeries" ("PatientId");

ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "SeriesIndex" integer;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "Detached" boolean DEFAULT false NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS "Appointments_Series_Index_key" ON "Appointments" ("SeriesId", "SeriesIndex") WHERE ("SeriesId" IS NOT NULL);
CREATE INDEX IF NOT EXISTS "Appointments_Series_StartsAt_idx" ON "Appointments" ("SeriesId", "StartsAt");

-- This file owns the full, current action list: a re-run keeps it as it is.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%series_ended%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text]))));
  END IF;
END $$;

-- Templates.
ALTER TABLE "IntakeTemplates" ALTER COLUMN "ProviderId" DROP NOT NULL;
ALTER TABLE "IntakeTemplates" ADD COLUMN IF NOT EXISTS "IsDefault" boolean DEFAULT false NOT NULL;
ALTER TABLE "IntakeTemplates" ADD COLUMN IF NOT EXISTS "BasedOnTemplateId" uuid;
ALTER TABLE "IntakeTemplates" ADD COLUMN IF NOT EXISTS "ArchivedAt" timestamp with time zone;
ALTER TABLE "IntakeTemplates" DROP CONSTRAINT IF EXISTS "IntakeTemplates_BasedOnTemplateId_fkey";
ALTER TABLE "IntakeTemplates" ADD CONSTRAINT "IntakeTemplates_BasedOnTemplateId_fkey"
    FOREIGN KEY ("BasedOnTemplateId") REFERENCES "IntakeTemplates"("Id") ON DELETE SET NULL;
ALTER TABLE "IntakeTemplates" DROP CONSTRAINT IF EXISTS "IntakeTemplates_Owner_ck";
ALTER TABLE "IntakeTemplates" ADD CONSTRAINT "IntakeTemplates_Owner_ck" CHECK (("IsDefault" = ("ProviderId" IS NULL)));
CREATE UNIQUE INDEX IF NOT EXISTS "IntakeTemplates_OneDefault_key" ON "IntakeTemplates" ("IsDefault") WHERE "IsDefault";

-- Questions.
ALTER TABLE "IntakeQuestions" ADD COLUMN IF NOT EXISTS "SectionKey" text;
ALTER TABLE "IntakeQuestions" ADD COLUMN IF NOT EXISTS "SectionTitle" text;
ALTER TABLE "IntakeQuestions" ADD COLUMN IF NOT EXISTS "HelpText" text;
ALTER TABLE "IntakeQuestions" ADD COLUMN IF NOT EXISTS "Choices" text[];
ALTER TABLE "IntakeQuestions" ADD COLUMN IF NOT EXISTS "Disabled" boolean DEFAULT false NOT NULL;
UPDATE "IntakeQuestions" SET "SectionKey" = 'geral' WHERE "SectionKey" IS NULL;
UPDATE "IntakeQuestions" SET "SectionTitle" = 'Geral' WHERE "SectionTitle" IS NULL;
UPDATE "IntakeQuestions" SET "TargetField" = NULL
 WHERE "TargetField" IS NOT NULL
   AND "TargetField" <> ALL (ARRAY['patient.dateOfBirth', 'patient.phone', 'patient.contactEmail', 'medication', 'diagnosis', 'plan.objective']);
UPDATE "IntakeQuestions" SET "AnswerType" = 'text'
 WHERE "AnswerType" = 'choice' AND coalesce(cardinality("Choices"), 0) = 0;
ALTER TABLE "IntakeQuestions" ALTER COLUMN "SectionKey" SET NOT NULL;
ALTER TABLE "IntakeQuestions" ALTER COLUMN "SectionTitle" SET NOT NULL;
ALTER TABLE "IntakeQuestions" DROP CONSTRAINT IF EXISTS "IntakeQuestions_TargetField_ck";
ALTER TABLE "IntakeQuestions" ADD CONSTRAINT "IntakeQuestions_TargetField_ck" CHECK ((("TargetField" IS NULL) OR ("TargetField" = ANY (ARRAY['patient.dateOfBirth'::text, 'patient.phone'::text, 'patient.contactEmail'::text, 'medication'::text, 'diagnosis'::text, 'plan.objective'::text]))));
ALTER TABLE "IntakeQuestions" DROP CONSTRAINT IF EXISTS "IntakeQuestions_Choices_ck";
ALTER TABLE "IntakeQuestions" ADD CONSTRAINT "IntakeQuestions_Choices_ck" CHECK ((("AnswerType" <> 'choice'::text) OR (coalesce(cardinality("Choices"), 0) > 0)));
CREATE INDEX IF NOT EXISTS "IntakeQuestions_Template_Position_idx" ON "IntakeQuestions" ("TemplateId", "Position");

-- The provider's preferred template; no row means the system default.
CREATE TABLE IF NOT EXISTS "ProviderIntakeSettings" (
	"ProviderId" uuid PRIMARY KEY,
	"DefaultTemplateId" uuid NOT NULL
);
ALTER TABLE "ProviderIntakeSettings" DROP CONSTRAINT IF EXISTS "ProviderIntakeSettings_ProviderId_fkey";
ALTER TABLE "ProviderIntakeSettings" ADD CONSTRAINT "ProviderIntakeSettings_ProviderId_fkey"
    FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "ProviderIntakeSettings" DROP CONSTRAINT IF EXISTS "ProviderIntakeSettings_DefaultTemplateId_fkey";
ALTER TABLE "ProviderIntakeSettings" ADD CONSTRAINT "ProviderIntakeSettings_DefaultTemplateId_fkey"
    FOREIGN KEY ("DefaultTemplateId") REFERENCES "IntakeTemplates"("Id") ON DELETE CASCADE;

-- One intake (first session or re-assessment) of a patient; at most one draft per patient.
CREATE TABLE IF NOT EXISTS "Intakes" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"TemplateId" uuid NOT NULL,
	"NoteId" uuid,
	"Status" text DEFAULT 'draft' NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"SignedAt" timestamp with time zone
);
ALTER TABLE "Intakes" DROP CONSTRAINT IF EXISTS "Intakes_Status_ck";
ALTER TABLE "Intakes" ADD CONSTRAINT "Intakes_Status_ck" CHECK (("Status" = ANY (ARRAY['draft'::text, 'signed'::text])));
ALTER TABLE "Intakes" DROP CONSTRAINT IF EXISTS "Intakes_Signed_ck";
ALTER TABLE "Intakes" ADD CONSTRAINT "Intakes_Signed_ck" CHECK ((("Status" = 'signed'::text) = ("SignedAt" IS NOT NULL)));
ALTER TABLE "Intakes" DROP CONSTRAINT IF EXISTS "Intakes_Patient_fk";
ALTER TABLE "Intakes" ADD CONSTRAINT "Intakes_Patient_fk"
    FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
ALTER TABLE "Intakes" DROP CONSTRAINT IF EXISTS "Intakes_ProviderId_fkey";
ALTER TABLE "Intakes" ADD CONSTRAINT "Intakes_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "Intakes" DROP CONSTRAINT IF EXISTS "Intakes_TemplateId_fkey";
ALTER TABLE "Intakes" ADD CONSTRAINT "Intakes_TemplateId_fkey" FOREIGN KEY ("TemplateId") REFERENCES "IntakeTemplates"("Id");
ALTER TABLE "Intakes" DROP CONSTRAINT IF EXISTS "Intakes_NoteId_fkey";
ALTER TABLE "Intakes" ADD CONSTRAINT "Intakes_NoteId_fkey" FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE SET NULL;
CREATE UNIQUE INDEX IF NOT EXISTS "Intakes_OneDraft_key" ON "Intakes" ("PatientId") WHERE ("Status" = 'draft'::text);
CREATE INDEX IF NOT EXISTS "Intakes_Patient_Created_idx" ON "Intakes" ("PatientId", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "Intakes_TemplateId_idx" ON "Intakes" ("TemplateId");

-- Responses belong to an intake.
ALTER TABLE "IntakeResponses" ADD COLUMN IF NOT EXISTS "IntakeId" uuid;
ALTER TABLE "IntakeResponses" ADD COLUMN IF NOT EXISTS "UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL;
DELETE FROM "IntakeResponses" WHERE "IntakeId" IS NULL;
ALTER TABLE "IntakeResponses" ALTER COLUMN "IntakeId" SET NOT NULL;
ALTER TABLE "IntakeResponses" DROP CONSTRAINT IF EXISTS "IntakeResponses_IntakeId_fkey";
ALTER TABLE "IntakeResponses" ADD CONSTRAINT "IntakeResponses_IntakeId_fkey"
    FOREIGN KEY ("IntakeId") REFERENCES "Intakes"("Id") ON DELETE CASCADE;
ALTER TABLE "IntakeResponses" DROP CONSTRAINT IF EXISTS "IntakeResponses_Intake_Question_key";
ALTER TABLE "IntakeResponses" ADD CONSTRAINT "IntakeResponses_Intake_Question_key" UNIQUE ("IntakeId", "QuestionId");

-- Answers with a record destination, waiting for the provider's decision after signing.
CREATE TABLE IF NOT EXISTS "IntakeTransfers" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"IntakeId" uuid NOT NULL,
	"QuestionId" uuid NOT NULL,
	"TargetField" text NOT NULL,
	"Value" text NOT NULL,
	"Status" text DEFAULT 'pending' NOT NULL,
	"DecidedAt" timestamp with time zone,
	"ResultId" uuid,
	"ExcerptRefId" uuid,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL
);
ALTER TABLE "IntakeTransfers" DROP CONSTRAINT IF EXISTS "IntakeTransfers_Status_ck";
ALTER TABLE "IntakeTransfers" ADD CONSTRAINT "IntakeTransfers_Status_ck" CHECK (("Status" = ANY (ARRAY['pending'::text, 'confirmed'::text, 'ignored'::text])));
ALTER TABLE "IntakeTransfers" DROP CONSTRAINT IF EXISTS "IntakeTransfers_Decided_ck";
ALTER TABLE "IntakeTransfers" ADD CONSTRAINT "IntakeTransfers_Decided_ck" CHECK ((("Status" = 'pending'::text) = ("DecidedAt" IS NULL)));
ALTER TABLE "IntakeTransfers" DROP CONSTRAINT IF EXISTS "IntakeTransfers_TargetField_ck";
ALTER TABLE "IntakeTransfers" ADD CONSTRAINT "IntakeTransfers_TargetField_ck" CHECK (("TargetField" = ANY (ARRAY['patient.dateOfBirth'::text, 'patient.phone'::text, 'patient.contactEmail'::text, 'medication'::text, 'diagnosis'::text, 'plan.objective'::text])));
ALTER TABLE "IntakeTransfers" DROP CONSTRAINT IF EXISTS "IntakeTransfers_IntakeId_fkey";
ALTER TABLE "IntakeTransfers" ADD CONSTRAINT "IntakeTransfers_IntakeId_fkey" FOREIGN KEY ("IntakeId") REFERENCES "Intakes"("Id") ON DELETE CASCADE;
ALTER TABLE "IntakeTransfers" DROP CONSTRAINT IF EXISTS "IntakeTransfers_QuestionId_fkey";
ALTER TABLE "IntakeTransfers" ADD CONSTRAINT "IntakeTransfers_QuestionId_fkey" FOREIGN KEY ("QuestionId") REFERENCES "IntakeQuestions"("Id");
ALTER TABLE "IntakeTransfers" DROP CONSTRAINT IF EXISTS "IntakeTransfers_ExcerptRefId_fkey";
ALTER TABLE "IntakeTransfers" ADD CONSTRAINT "IntakeTransfers_ExcerptRefId_fkey" FOREIGN KEY ("ExcerptRefId") REFERENCES "ExcerptRefs"("Id") ON DELETE SET NULL;
ALTER TABLE "IntakeTransfers" DROP CONSTRAINT IF EXISTS "IntakeTransfers_Intake_Question_key";
ALTER TABLE "IntakeTransfers" ADD CONSTRAINT "IntakeTransfers_Intake_Question_key" UNIQUE ("IntakeId", "QuestionId");

-- The Anamnese note format and the note's intake.
ALTER TABLE "Notes" DROP CONSTRAINT IF EXISTS "Notes_Format_ck";
ALTER TABLE "Notes" ADD CONSTRAINT "Notes_Format_ck" CHECK (("Format" = ANY (ARRAY['DAP'::text, 'SOAP'::text, 'Biopsychosocial'::text, 'PtFunctional'::text, 'Anamnese'::text])));
ALTER TABLE "Notes" ADD COLUMN IF NOT EXISTS "IntakeId" uuid;
ALTER TABLE "Notes" DROP CONSTRAINT IF EXISTS "Notes_IntakeId_fkey";
ALTER TABLE "Notes" ADD CONSTRAINT "Notes_IntakeId_fkey" FOREIGN KEY ("IntakeId") REFERENCES "Intakes"("Id") ON DELETE SET NULL;
CREATE UNIQUE INDEX IF NOT EXISTS "Notes_IntakeId_key" ON "Notes" ("IntakeId") WHERE ("IntakeId" IS NOT NULL);

-- A medication taken from an intake answer points at the intake's note (shown as "da anamnese" on the timeline).
ALTER TABLE "MedicationEntries" ADD COLUMN IF NOT EXISTS "SourceNoteId" uuid;
ALTER TABLE "MedicationEntries" DROP CONSTRAINT IF EXISTS "MedicationEntries_SourceNoteId_fkey";
ALTER TABLE "MedicationEntries" ADD CONSTRAINT "MedicationEntries_SourceNoteId_fkey" FOREIGN KEY ("SourceNoteId") REFERENCES "Notes"("Id") ON DELETE SET NULL;
CREATE INDEX IF NOT EXISTS "MedicationEntries_SourceNoteId_idx" ON "MedicationEntries" ("SourceNoteId") WHERE ("SourceNoteId" IS NOT NULL);

-- A discarded record takes no new intake (the function comes from 2026-10-28-retention-panel.sql).
DROP TRIGGER IF EXISTS "Intakes_patient_not_discarded" ON "Intakes";
CREATE TRIGGER "Intakes_patient_not_discarded" BEFORE INSERT ON "Intakes" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();

-- This file owns the full, current action list: a re-run keeps it as it is.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%intake_answers_unlocked%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text]))));
  END IF;
END $$;

-- The default template. Its id is fixed so a re-run finds it; questions are matched by key.
INSERT INTO "IntakeTemplates" ("Id", "ProviderId", "Name", "Version", "Active", "IsDefault", "CreatedAt")
VALUES ('0f310000-0000-4000-8000-000000000001', NULL, 'Anamnese padrão', '1', true, true, now())
ON CONFLICT DO NOTHING;

INSERT INTO "IntakeQuestions" ("TemplateId", "SectionKey", "SectionTitle", "Key", "Label", "HelpText", "AnswerType", "Choices", "Position", "TargetField", "Required")
SELECT '0f310000-0000-4000-8000-000000000001', q.section_key, q.section_title, q.key, q.label, q.help, q.answer_type, q.choices, q.position, q.target, q.required
  FROM (VALUES
    ('identificacao', 'Identificação', 'data_nascimento', 'Data de nascimento', NULL, 'date', NULL::text[], 0, 'patient.dateOfBirth', false),
    ('identificacao', 'Identificação', 'telefone', 'Telefone', 'Com DDD.', 'text', NULL, 1, 'patient.phone', false),
    ('identificacao', 'Identificação', 'email', 'E-mail', NULL, 'text', NULL, 2, 'patient.contactEmail', false),
    ('identificacao', 'Identificação', 'estado_civil', 'Estado civil', NULL, 'choice',
        ARRAY['Solteiro(a)', 'Casado(a) ou em união estável', 'Separado(a) ou divorciado(a)', 'Viúvo(a)', 'Outro'], 3, NULL, false),
    ('identificacao', 'Identificação', 'escolaridade', 'Escolaridade', NULL, 'choice',
        ARRAY['Fundamental incompleto', 'Fundamental completo', 'Médio completo', 'Superior incompleto', 'Superior completo', 'Pós-graduação'], 4, NULL, false),
    ('identificacao', 'Identificação', 'ocupacao', 'Ocupação ou profissão', NULL, 'text', NULL, 5, NULL, false),
    ('identificacao', 'Identificação', 'encaminhamento', 'Como chegou ao atendimento', NULL, 'choice',
        ARRAY['Indicação de conhecido', 'Encaminhamento médico', 'Encaminhamento de outro profissional', 'Busca própria', 'Convênio', 'Outro'], 6, NULL, false),
    ('queixa', 'Queixa principal', 'queixa_principal', 'Queixa principal', 'Nas palavras do paciente.', 'text', NULL, 7, NULL, true),
    ('queixa', 'Queixa principal', 'inicio', 'Quando começou', 'Início dos sintomas ou da dificuldade.', 'text', NULL, 8, NULL, false),
    ('queixa', 'Queixa principal', 'desencadeantes', 'Fatores desencadeantes ou situações associadas', NULL, 'text', NULL, 9, NULL, false),
    ('queixa', 'Queixa principal', 'intensidade', 'Intensidade do sofrimento atual (0 a 10)', NULL, 'number', NULL, 10, NULL, false),
    ('queixa', 'Queixa principal', 'impacto', 'Impacto no dia a dia', 'Trabalho, estudos, relações, autocuidado.', 'text', NULL, 11, NULL, false),
    ('queixa', 'Queixa principal', 'tentativas', 'O que já tentou para lidar com isso', NULL, 'text', NULL, 12, NULL, false),
    ('historia', 'História pessoal e familiar', 'desenvolvimento', 'Infância e desenvolvimento', NULL, 'text', NULL, 13, NULL, false),
    ('historia', 'História pessoal e familiar', 'composicao_familiar', 'Composição familiar e com quem mora', NULL, 'text', NULL, 14, NULL, false),
    ('historia', 'História pessoal e familiar', 'relacoes_familiares', 'Relações familiares', NULL, 'text', NULL, 15, NULL, false),
    ('historia', 'História pessoal e familiar', 'historico_familiar', 'Histórico de saúde mental na família', NULL, 'text', NULL, 16, NULL, false),
    ('historia', 'História pessoal e familiar', 'eventos_marcantes', 'Eventos marcantes ou traumáticos', NULL, 'text', NULL, 17, NULL, false),
    ('historia', 'História pessoal e familiar', 'tratamento_anterior', 'Já fez psicoterapia ou tratamento psiquiátrico', NULL, 'boolean', NULL, 18, NULL, false),
    ('historia', 'História pessoal e familiar', 'tratamento_anterior_detalhes', 'Tratamentos anteriores', 'Quando, por quanto tempo, como terminou.', 'text', NULL, 19, NULL, false),
    ('saude', 'Saúde', 'diagnosticos_previos', 'Diagnósticos prévios', 'Psiquiátricos ou clínicos.', 'text', NULL, 20, 'diagnosis', false),
    ('saude', 'Saúde', 'medicacoes', 'Medicações em uso', 'Nome, dose e posologia, se souber.', 'text', NULL, 21, 'medication', false),
    ('saude', 'Saúde', 'condicoes_clinicas', 'Condições clínicas relevantes', NULL, 'text', NULL, 22, NULL, false),
    ('saude', 'Saúde', 'sono', 'Sono', NULL, 'choice',
        ARRAY['Dorme bem', 'Dificuldade para pegar no sono', 'Acorda durante a noite', 'Acorda cedo demais', 'Dorme demais'], 23, NULL, false),
    ('saude', 'Saúde', 'alimentacao', 'Alimentação e apetite', NULL, 'text', NULL, 24, NULL, false),
    ('saude', 'Saúde', 'substancias', 'Uso de álcool, tabaco ou outras substâncias', NULL, 'text', NULL, 25, NULL, false),
    ('saude', 'Saúde', 'atividade_fisica', 'Atividade física', NULL, 'text', NULL, 26, NULL, false),
    ('saude', 'Saúde', 'risco', 'Ideação suicida ou autolesão', 'Atual ou passada.', 'choice',
        ARRAY['Nunca', 'No passado', 'Atualmente'], 27, NULL, true),
    ('contexto', 'Contexto atual', 'trabalho_estudos', 'Trabalho ou estudos', NULL, 'text', NULL, 28, NULL, false),
    ('contexto', 'Contexto atual', 'rede_apoio', 'Rede de apoio', 'Com quem pode contar.', 'text', NULL, 29, NULL, false),
    ('contexto', 'Contexto atual', 'relacionamentos', 'Relacionamentos afetivos', NULL, 'text', NULL, 30, NULL, false),
    ('contexto', 'Contexto atual', 'lazer', 'Lazer e interesses', NULL, 'text', NULL, 31, NULL, false),
    ('contexto', 'Contexto atual', 'rotina', 'Rotina diária', NULL, 'text', NULL, 32, NULL, false),
    ('objetivos', 'Objetivos', 'objetivos_terapia', 'O que espera alcançar com a terapia', NULL, 'text', NULL, 33, 'plan.objective', false),
    ('objetivos', 'Objetivos', 'expectativas', 'Expectativas sobre o processo', NULL, 'text', NULL, 34, NULL, false),
    ('objetivos', 'Objetivos', 'disponibilidade', 'Disponibilidade e preferências de horário', NULL, 'text', NULL, 35, NULL, false)
  ) AS q(section_key, section_title, key, label, help, answer_type, choices, position, target, required)
ON CONFLICT ("TemplateId", "Key") DO NOTHING;

-- F-23 + F-24: recording consent (design/migrations/2026-11-15-recording-consent.sql).
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "ProviderId" uuid;
UPDATE "RecordingConsents" c SET "ProviderId" = p."ProviderId"
  FROM "Patients" p
 WHERE p."Id" = c."PatientId" AND c."ProviderId" IS NULL;
ALTER TABLE "RecordingConsents" ALTER COLUMN "ProviderId" SET NOT NULL;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "ProviderNote" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "TermText" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "TermSha256" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "SignerRole" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "SignerName" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "GuardianRelationship" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "AssentNote" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "SignTokenHash" bytea;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "SignTokenExpiresAt" timestamp with time zone;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "FailedBirthDateCount" integer DEFAULT 0 NOT NULL;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "RevokeTokenHash" bytea;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "RevokedBy" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "RevokeReason" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "ExpiredReason" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "DocumentObjectKey" text;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL;
ALTER TABLE "RecordingConsents" ADD COLUMN IF NOT EXISTS "UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL;

ALTER TABLE "RecordingConsents" DROP CONSTRAINT IF EXISTS "RecordingConsents_ProviderId_fkey";
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_ProviderId_fkey"
    FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "RecordingConsents" DROP CONSTRAINT IF EXISTS "RecordingConsents_Patient_fk";
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_Patient_fk"
    FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
ALTER TABLE "RecordingConsents" DROP CONSTRAINT IF EXISTS "RecordingConsents_SignerRole_ck";
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_SignerRole_ck" CHECK ((("SignerRole" IS NULL) OR ("SignerRole" = ANY (ARRAY['patient'::text, 'guardian'::text]))));
ALTER TABLE "RecordingConsents" DROP CONSTRAINT IF EXISTS "RecordingConsents_RevokedBy_ck";
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_RevokedBy_ck" CHECK ((("RevokedBy" IS NULL) OR ("RevokedBy" = ANY (ARRAY['patient'::text, 'provider'::text]))));
ALTER TABLE "RecordingConsents" DROP CONSTRAINT IF EXISTS "RecordingConsents_ExpiredReason_ck";
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_ExpiredReason_ck" CHECK ((("ExpiredReason" IS NULL) OR ("ExpiredReason" = ANY (ARRAY['link'::text, 'discharge'::text, 'adulthood'::text, 'new_version'::text]))));
ALTER TABLE "RecordingConsents" DROP CONSTRAINT IF EXISTS "RecordingConsents_FailedBirthDateCount_ck";
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_FailedBirthDateCount_ck" CHECK ((("FailedBirthDateCount" >= 0) AND ("FailedBirthDateCount" <= 5)));
ALTER TABLE "RecordingConsents" DROP CONSTRAINT IF EXISTS "RecordingConsents_Lengths_ck";
ALTER TABLE "RecordingConsents" ADD CONSTRAINT "RecordingConsents_Lengths_ck" CHECK (((char_length("ProviderNote") <= 1000) AND (char_length("SignerName") <= 200) AND (char_length("GuardianRelationship") <= 100) AND (char_length("AssentNote") <= 500) AND (char_length("RevokeReason") <= 500)));
CREATE UNIQUE INDEX IF NOT EXISTS "RecordingConsents_Patient_active_key" ON "RecordingConsents" ("PatientId") WHERE ("State" = ANY (ARRAY['SENT'::text, 'SIGNED'::text]));
CREATE UNIQUE INDEX IF NOT EXISTS "RecordingConsents_SignTokenHash_key" ON "RecordingConsents" ("SignTokenHash") WHERE ("SignTokenHash" IS NOT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS "RecordingConsents_RevokeTokenHash_key" ON "RecordingConsents" ("RevokeTokenHash") WHERE ("RevokeTokenHash" IS NOT NULL);
CREATE INDEX IF NOT EXISTS "RecordingConsents_Provider_Patient_Created_idx" ON "RecordingConsents" ("ProviderId", "PatientId", "CreatedAt" DESC);

-- Who moved the consent: the provider, the signer through a link, or the system (expiry). Reason holds codes only.
ALTER TABLE "ConsentEvents" ADD COLUMN IF NOT EXISTS "ActorKind" text DEFAULT 'system' NOT NULL;
ALTER TABLE "ConsentEvents" DROP CONSTRAINT IF EXISTS "ConsentEvents_ActorKind_ck";
ALTER TABLE "ConsentEvents" ADD CONSTRAINT "ConsentEvents_ActorKind_ck" CHECK (("ActorKind" = ANY (ARRAY['provider'::text, 'signer'::text, 'system'::text])));
ALTER TABLE "ConsentEvents" DROP CONSTRAINT IF EXISTS "ConsentEvents_Reason_ck";
ALTER TABLE "ConsentEvents" ADD CONSTRAINT "ConsentEvents_Reason_ck" CHECK ((("Reason" IS NULL) OR ("Reason" ~ '^[a-z_]{1,40}$'::text)));

-- This file owns the full, current action list: a re-run keeps it as it is.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%consent_document_downloaded%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text]))));
  END IF;
END $$;

-- F-26: transient audio, destruction recorded (design/migrations/2026-11-16-transient-audio.sql).
ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_SessionId_fkey";
ALTER TABLE "AudioDestructionLogs" ADD COLUMN IF NOT EXISTS "ProviderId" uuid;
ALTER TABLE "AudioDestructionLogs" ADD COLUMN IF NOT EXISTS "PatientId" uuid;
ALTER TABLE "AudioDestructionLogs" ADD COLUMN IF NOT EXISTS "NoteId" uuid;
ALTER TABLE "AudioDestructionLogs" ADD COLUMN IF NOT EXISTS "RecordingMode" text;
ALTER TABLE "AudioDestructionLogs" ADD COLUMN IF NOT EXISTS "Sources" text[];
UPDATE "AudioDestructionLogs" l
   SET "ProviderId" = s."ProviderId", "PatientId" = s."PatientId",
       "RecordingMode" = coalesce(l."RecordingMode", 'session'), "Sources" = coalesce(l."Sources", ARRAY['in_person'])
  FROM "Sessions" s
 WHERE s."Id" = l."SessionId" AND l."ProviderId" IS NULL;
DELETE FROM "AudioDestructionLogs" WHERE "ProviderId" IS NULL OR "PatientId" IS NULL;
ALTER TABLE "AudioDestructionLogs" ALTER COLUMN "ProviderId" SET NOT NULL;
ALTER TABLE "AudioDestructionLogs" ALTER COLUMN "PatientId" SET NOT NULL;
ALTER TABLE "AudioDestructionLogs" ALTER COLUMN "RecordingMode" SET NOT NULL;
ALTER TABLE "AudioDestructionLogs" ALTER COLUMN "Sources" SET NOT NULL;

ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_ProviderId_fkey";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_ProviderId_fkey"
    FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_Patient_fk";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_Patient_fk"
    FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_NoteId_fkey";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_NoteId_fkey"
    FOREIGN KEY ("NoteId") REFERENCES "Notes"("Id") ON DELETE SET NULL;
ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_Outcome_ck";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_Outcome_ck" CHECK (("Outcome" = ANY (ARRAY['transcribed'::text, 'failed'::text, 'abandoned'::text])));
ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_RecordingMode_ck";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_RecordingMode_ck" CHECK (("RecordingMode" = ANY (ARRAY['session'::text, 'dictation'::text])));
ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_Sources_ck";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_Sources_ck" CHECK (((cardinality("Sources") >= 1) AND ("Sources" <@ ARRAY['in_person'::text, 'online_capture'::text, 'online_speaker'::text]) AND (("RecordingMode" = 'session'::text) OR ("Sources" = ARRAY['in_person'::text]))));
CREATE INDEX IF NOT EXISTS "AudioDestructionLogs_NoteId_idx" ON "AudioDestructionLogs" ("NoteId", "DestroyedAt" DESC) WHERE ("NoteId" IS NOT NULL);
CREATE INDEX IF NOT EXISTS "AudioDestructionLogs_Provider_Patient_idx" ON "AudioDestructionLogs" ("ProviderId", "PatientId");

-- A discarded record takes no new row (the function comes from 2026-10-28-retention-panel.sql).
DROP TRIGGER IF EXISTS "AudioDestructionLogs_patient_not_discarded" ON "AudioDestructionLogs";
CREATE TRIGGER "AudioDestructionLogs_patient_not_discarded" BEFORE INSERT ON "AudioDestructionLogs" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();

-- This file owns the full, current action list: a re-run keeps it as it is. The guard looks for the last action.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%recording_source_switched%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text]))));
  END IF;
END $$;

-- F-27: third-party pseudonymisation (design/migrations/2026-11-17-pseudonymization.sql).
CREATE TABLE IF NOT EXISTS "PatientPseudonymSecrets" (
	"PatientId" uuid PRIMARY KEY,
	"Protected" bytea NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "PatientPseudonymSecrets_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "PseudonymTokens" (
	"PatientId" uuid NOT NULL,
	"Kind" text NOT NULL,
	"Fingerprint" bytea NOT NULL,
	"Number" integer NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "PseudonymTokens_pkey" PRIMARY KEY ("PatientId", "Kind", "Fingerprint"),
	CONSTRAINT "PseudonymTokens_Number_key" UNIQUE ("PatientId", "Kind", "Number"),
	CONSTRAINT "PseudonymTokens_PatientId_fkey" FOREIGN KEY ("PatientId") REFERENCES "Patients"("Id") ON DELETE CASCADE,
	CONSTRAINT "PseudonymTokens_Kind_ck" CHECK (("Kind" = ANY (ARRAY['person'::text, 'organization'::text, 'school'::text]))),
	CONSTRAINT "PseudonymTokens_Number_ck" CHECK (("Number" >= 1)),
	CONSTRAINT "PseudonymTokens_Fingerprint_ck" CHECK ((octet_length("Fingerprint") = 32))
);

-- The Data Protection key ring of the pseudonymisation secrets only (the auth ring stays in Redis). One XML element per
-- key or revocation, as ASP.NET Core Data Protection writes it; outside Development each key is encrypted with the
-- DataProtection:CertificateThumbprint certificate. Lives with the data it protects, so a database backup carries both.
CREATE TABLE IF NOT EXISTS "PseudonymizationKeys" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"FriendlyName" text NOT NULL,
	"Xml" text NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "PseudonymizationKeys_FriendlyName_key" UNIQUE ("FriendlyName")
);

CREATE TABLE IF NOT EXISTS "PseudonymizationBackfills" (
	"ProviderId" uuid PRIMARY KEY,
	"StartedAt" timestamp with time zone NOT NULL,
	"FinishedAt" timestamp with time zone,
	"Total" integer DEFAULT 0 NOT NULL,
	"Done" integer DEFAULT 0 NOT NULL,
	"Failed" integer DEFAULT 0 NOT NULL,
	CONSTRAINT "PseudonymizationBackfills_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "PseudonymizationBackfills_Counts_ck" CHECK ((("Total" >= 0) AND ("Done" >= 0) AND ("Failed" >= 0)))
);

ALTER TABLE "Notes" ADD COLUMN IF NOT EXISTS "TranscriptPseudonymized" boolean DEFAULT false NOT NULL;
ALTER TABLE "Notes" ADD COLUMN IF NOT EXISTS "PseudonymizationFailedAt" timestamp with time zone;
ALTER TABLE "Notes" DROP CONSTRAINT IF EXISTS "Notes_FailureReason_ck";
ALTER TABLE "Notes" ADD CONSTRAINT "Notes_FailureReason_ck" CHECK ((("Status" = 'Failed'::text) = ("FailureReason" IS NOT NULL)) AND (("FailureReason" IS NULL) OR ("FailureReason" = ANY (ARRAY['no_speech'::text, 'transcription_error'::text, 'server_restart'::text, 'pseudonymization_failed'::text]))));

-- A discarded record takes no new rows (the function comes from 2026-10-28-retention-panel.sql).
DROP TRIGGER IF EXISTS "PatientPseudonymSecrets_patient_not_discarded" ON "PatientPseudonymSecrets";
CREATE TRIGGER "PatientPseudonymSecrets_patient_not_discarded" BEFORE INSERT ON "PatientPseudonymSecrets" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();
DROP TRIGGER IF EXISTS "PseudonymTokens_patient_not_discarded" ON "PseudonymTokens";
CREATE TRIGGER "PseudonymTokens_patient_not_discarded" BEFORE INSERT ON "PseudonymTokens" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();

-- This file owns the full, current action list: a re-run keeps it as it is. The guard looks for the last action.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%pseudonymization_backfill_started%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text]))));
  END IF;
END $$;

-- F-28: transcript as source (design/migrations/2026-11-19-transcript-source.sql). The Transcripts table is no longer
-- created above; the guarded drop below is a no-op here.
ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "TranscriptRetentionDays" integer DEFAULT 90;
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Providers_TranscriptRetentionDays_ck') THEN
    ALTER TABLE "Providers" ADD CONSTRAINT "Providers_TranscriptRetentionDays_ck"
      CHECK ((("TranscriptRetentionDays" IS NULL) OR ("TranscriptRetentionDays" = ANY (ARRAY[0, 30, 90, 365]))));
  END IF;
END $$;

ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "TranscriptPurgeStartsAt" timestamp with time zone;
UPDATE "Providers" SET "TranscriptPurgeStartsAt" = now() + interval '30 days' WHERE "TranscriptPurgeStartsAt" IS NULL;
ALTER TABLE "Providers" ALTER COLUMN "TranscriptPurgeStartsAt" SET DEFAULT now();
ALTER TABLE "Providers" ALTER COLUMN "TranscriptPurgeStartsAt" SET NOT NULL;

ALTER TABLE "Notes" ADD COLUMN IF NOT EXISTS "TranscriptPurgedAt" timestamp with time zone;
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Notes_TranscriptPurged_ck') THEN
    ALTER TABLE "Notes" ADD CONSTRAINT "Notes_TranscriptPurged_ck"
      CHECK ((("TranscriptPurgedAt" IS NULL) OR (("RawTranscript" IS NULL) AND ("SignedAt" IS NOT NULL))));
  END IF;
END $$;
CREATE INDEX IF NOT EXISTS "Notes_Provider_SignedAt_transcript_idx" ON "Notes" ("ProviderId", "SignedAt")
  WHERE "RawTranscript" IS NOT NULL AND "SignedAt" IS NOT NULL;

DO $$
DECLARE
  rows_left boolean;
BEGIN
  IF to_regclass('public."Transcripts"') IS NOT NULL THEN
    EXECUTE 'SELECT EXISTS (SELECT 1 FROM "Transcripts")' INTO rows_left;
    IF rows_left THEN
      RAISE EXCEPTION 'The "Transcripts" table holds rows; it is not dropped. Move or remove them by hand, then re-run this migration.';
    END IF;
    DROP TABLE "Transcripts";
  END IF;
END $$;

-- This file owns the full, current action list: a re-run keeps it as it is. The guard looks for the last action.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%transcript_retention_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text]))));
  END IF;
END $$;

-- H2-1: own room, basic call (design/migrations/2026-11-21-own-room.sql). RoomSessions is no longer created above in
-- its legacy shape; the guarded drop below is a no-op here.
ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "OfferOwnRoom" boolean DEFAULT false NOT NULL;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Appointments_Id_ProviderId_key') THEN
    ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

DO $$
DECLARE
  rows_left boolean;
BEGIN
  IF to_regclass('public."RoomSessions"') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM information_schema.columns
                      WHERE table_schema = 'public' AND table_name = 'RoomSessions' AND column_name = 'ProviderId') THEN
    EXECUTE 'SELECT EXISTS (SELECT 1 FROM "RoomSessions")' INTO rows_left;
    IF rows_left THEN
      RAISE EXCEPTION 'The "RoomSessions" table holds rows; it is not recreated. Move or remove them by hand, then re-run this migration.';
    END IF;
    DROP TABLE "RoomSessions";
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS "RoomSessions" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"AppointmentId" uuid NOT NULL CONSTRAINT "RoomSessions_AppointmentId_key" UNIQUE,
	"ProviderId" uuid NOT NULL,
	"EntryTokenHash" bytea CONSTRAINT "RoomSessions_EntryTokenHash_key" UNIQUE,
	"EntryTokenProtected" bytea,
	"TokenIssuedAt" timestamp with time zone,
	"FailedBirthDateCount" integer DEFAULT 0 NOT NULL,
	"PatientJoinedAt" timestamp with time zone,
	"AdmittedAt" timestamp with time zone,
	"StartedAt" timestamp with time zone,
	"EndedAt" timestamp with time zone,
	"RejoinCount" integer DEFAULT 0 NOT NULL,
	"RelayUsed" boolean DEFAULT false NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "RoomSessions_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "RoomSessions_Appointment_fk" FOREIGN KEY ("AppointmentId", "ProviderId") REFERENCES "Appointments"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "RoomSessions_FailedBirthDateCount_ck" CHECK ((("FailedBirthDateCount" >= 0) AND ("FailedBirthDateCount" <= 5))),
	CONSTRAINT "RoomSessions_RejoinCount_ck" CHECK (("RejoinCount" >= 0)),
	CONSTRAINT "RoomSessions_Token_ck" CHECK ((("EntryTokenHash" IS NULL) = ("TokenIssuedAt" IS NULL)) AND (("EntryTokenProtected" IS NULL) OR ("EntryTokenHash" IS NOT NULL)))
);
CREATE INDEX IF NOT EXISTS "RoomSessions_ProviderId_idx" ON "RoomSessions" ("ProviderId");

ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_Sources_ck";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_Sources_ck" CHECK (((cardinality("Sources") >= 1) AND ("Sources" <@ ARRAY['in_person'::text, 'online_capture'::text, 'online_speaker'::text, 'room'::text]) AND (("RecordingMode" = 'session'::text) OR ("Sources" = ARRAY['in_person'::text]))));

-- This file owns the full, current action list: a re-run keeps it as it is. The guard looks for the last action.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%room_settings_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text]))));
  END IF;
END $$;

-- H2-3: marked moments (design/migrations/2026-11-27-session-marks.sql).
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Notes_Id_ProviderId_key') THEN
    ALTER TABLE "Notes" ADD CONSTRAINT "Notes_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS "SessionMarks" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"NoteId" uuid NOT NULL,
	"RecordingId" uuid NOT NULL,
	"AtMs" integer NOT NULL,
	"Label" text,
	"ExcerptRefId" uuid,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "SessionMarks_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "SessionMarks_Note_fk" FOREIGN KEY ("NoteId", "ProviderId") REFERENCES "Notes"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "SessionMarks_ExcerptRefId_fkey" FOREIGN KEY ("ExcerptRefId") REFERENCES "ExcerptRefs"("Id") ON DELETE SET NULL,
	CONSTRAINT "SessionMarks_AtMs_ck" CHECK (("AtMs" >= 0)),
	CONSTRAINT "SessionMarks_Label_ck" CHECK (("Label" IS NULL) OR (char_length("Label") <= 80))
);
CREATE INDEX IF NOT EXISTS "SessionMarks_ProviderId_NoteId_idx" ON "SessionMarks" ("ProviderId", "NoteId");

-- The guard looks for the new last action; the list is the full current one (room actions included).
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%session_mark_relabelled%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text]))));
  END IF;
END $$;

-- F-19 (F-1), section 1: the provider's professional council (design/migrations/2026-11-28-tiss-guides.sql, which cites
-- the CBO source). CrpNumber/CrpRegion above become CouncilNumber/CouncilState; CouncilType and CboCode are added.
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM information_schema.columns
              WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CrpNumber') THEN
    ALTER TABLE "Providers" RENAME COLUMN "CrpNumber" TO "CouncilNumber";
  END IF;
  IF EXISTS (SELECT 1 FROM information_schema.columns
              WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CrpRegion') THEN
    ALTER TABLE "Providers" RENAME COLUMN "CrpRegion" TO "CouncilState";
  END IF;
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CouncilType') THEN
    ALTER TABLE "Providers" ADD COLUMN "CouncilType" text;
    UPDATE "Providers" SET "CouncilType" = 'CRP' WHERE "CouncilNumber" IS NOT NULL;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CboCode') THEN
    ALTER TABLE "Providers" ADD COLUMN "CboCode" text;
    UPDATE "Providers" SET "CboCode" = CASE "Specialty" WHEN 'MentalHealth' THEN '251510' WHEN 'PhysicalTherapy' THEN '223605' END;
  END IF;
END $$;

ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_Crp_ck";
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_Council_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_Council_ck"
  CHECK (((("CouncilType" IS NULL) = ("CouncilNumber" IS NULL)) AND (("CouncilType" IS NULL) = ("CouncilState" IS NULL))));
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_CouncilType_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_CouncilType_ck"
  CHECK ((("CouncilType" IS NULL) OR ("CouncilType" = ANY (ARRAY['CRP'::text, 'CREFITO'::text]))));
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_CboCode_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_CboCode_ck"
  CHECK ((("CboCode" IS NULL) OR ("CboCode" ~ '^[0-9]{6}$'::text)));


-- =====================================================================================================================
-- Section 2: billing schema (spec section 2). Insurers and TissGuides (existing, schema only and empty in practice)
-- gain columns; InsurerPrices, TussProcedures, PatientPlans and TissBatches are new. BillingCodes, Denials, DenialFlags
-- and InsurerAuthorizations stay as they are. Composite (Id, ProviderId) keys let every row point only at its own
-- provider's rows. Audit values: ids and codes only.
-- TissGuides gets NOT NULL columns (ProviderId, PatientId, PatientPlanId, ServiceDate): if guide rows exist the
-- migration stops with an error (they cannot be backfilled), like 2026-11-21-own-room.sql does.
-- =====================================================================================================================
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'TissGuides' AND column_name = 'ProviderId')
     AND EXISTS (SELECT 1 FROM "TissGuides") THEN
    RAISE EXCEPTION 'TissGuides has rows that cannot be given a provider, patient, plan and service date; clear them or backfill by hand first';
  END IF;
END $$;

-- Insurers: ANS registry (6 digits), the provider's code at the insurer, archiving.
ALTER TABLE "Insurers" ADD COLUMN IF NOT EXISTS "ProviderCode" text;
ALTER TABLE "Insurers" ADD COLUMN IF NOT EXISTS "ArchivedAt" timestamp with time zone;
ALTER TABLE "Insurers" DROP CONSTRAINT IF EXISTS "Insurers_AnsRegistry_ck";
ALTER TABLE "Insurers" ADD CONSTRAINT "Insurers_AnsRegistry_ck" CHECK ((("AnsRegistry" IS NULL) OR ("AnsRegistry" ~ '^[0-9]{6}$'::text)));
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Insurers_Id_ProviderId_key') THEN
    ALTER TABLE "Insurers" ADD CONSTRAINT "Insurers_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

-- TussProcedures: the catalog (not provider-scoped).
CREATE TABLE IF NOT EXISTS "TussProcedures" (
	"Code" text PRIMARY KEY,
	"Description" text NOT NULL,
	"Profession" text NOT NULL,
	"TussTable" text NOT NULL,
	"MinDurationMinutes" integer,
	"CheckedAgainst" text NOT NULL,
	"Active" boolean DEFAULT true NOT NULL,
	CONSTRAINT "TussProcedures_Code_ck" CHECK (("Code" ~ '^[0-9]{8}$'::text)),
	CONSTRAINT "TussProcedures_Profession_ck" CHECK (("Profession" = ANY (ARRAY['psychology'::text, 'physiotherapy'::text]))),
	CONSTRAINT "TussProcedures_MinDuration_ck" CHECK ((("MinDurationMinutes" IS NULL) OR ("MinDurationMinutes" > 0)))
);

-- Seed: exactly the 32 codes confirmed against the ANS Tabela 22 (release 202609) and validated by the user on 2026-11-29
-- (design/tuss/2026-11-28-tuss-check.md, "Lista confirmada para semear"). Re-runs keep any later edit of a row.
INSERT INTO "TussProcedures" ("Code", "Description", "Profession", "TussTable", "MinDurationMinutes", "CheckedAgainst", "Active") VALUES
    ('50000144', 'Consulta ambulatorial em fisioterapia', 'physiotherapy', '22', NULL, '202609', true),
    ('50000160', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético', 'physiotherapy', '22', NULL, '202609', true),
    ('50000195', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de queimaduras', 'physiotherapy', '22', NULL, '202609', true),
    ('50000209', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000217', 'Atendimento fisioterapêutico ambulatorial no pré e pós cirúrgico e em recuperação de tecidos', 'physiotherapy', '22', NULL, '202609', true),
    ('50000233', 'Atendimento fisioterapêutico ambulatorial para alterações inflamatórias e ou degenerativas do aparelho genito-urinário e reprodutor, e/ou proctológico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000241', 'Consulta domiciliar em fisioterapia', 'physiotherapy', '22', NULL, '202609', true),
    ('50000250', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000268', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético', 'physiotherapy', '22', NULL, '202609', true),
    ('50000276', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000284', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000292', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de queimaduras', 'physiotherapy', '22', NULL, '202609', true),
    ('50000306', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000314', 'Atendimento fisioterapêutico domiciliar no pré e pós cirúrgico e em recuperação de tecidos', 'physiotherapy', '22', NULL, '202609', true),
    ('50000322', 'Atendimento fisioterapêutico domiciliar por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50000330', 'Atendimento fisioterapêutico domiciliar para alterações inflamatórias e ou degenerativas do aparelho genito-urinário, reprodutor e/ou proctológico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000470', 'Sessão de psicoterapia individual por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000489', 'Sessão de psicoterapia em grupo por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000497', 'Sessão de psicoterapia em casal por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000500', 'Sessão de psicoterapia familiar por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000713', 'Atendimento fisioterapêutico ambulatorial ao paciente independente ou com dependência parcial, com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000730', 'Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000748', 'Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000756', 'Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000764', 'Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000772', 'Atendimento fisioterapêutico ambulatorial individual por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50000780', 'Atendimento fisioterapêutico ambulatorial em grupo por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50001078', 'Atendimento fisioterapêutico ambulatorial ao paciente com dependência total com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50001183', 'Sessão em psicologia individual', 'psychology', '22', NULL, '202609', true),
    ('50001191', 'Sessão em psicologia em grupo', 'psychology', '22', NULL, '202609', true),
    ('50001221', 'CONSULTA AMBULATORIAL EM PSICOLOGIA', 'psychology', '22', NULL, '202609', true),
    ('50001248', 'CONSULTA DOMICILIAR EM PSICOLOGIA', 'psychology', '22', NULL, '202609', true)

ON CONFLICT ("Code") DO NOTHING;

-- InsurerPrices: what an insurer pays the provider per procedure, from a date.
CREATE TABLE IF NOT EXISTS "InsurerPrices" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"ProcedureCode" text NOT NULL,
	"UnitValue" numeric(10,2) NOT NULL,
	"ValidFrom" date NOT NULL,
	CONSTRAINT "InsurerPrices_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "InsurerPrices_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "InsurerPrices_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT,
	CONSTRAINT "InsurerPrices_UnitValue_ck" CHECK (("UnitValue" > 0)),
	CONSTRAINT "InsurerPrices_Insurer_Code_From_key" UNIQUE ("InsurerId", "ProcedureCode", "ValidFrom")
);
CREATE INDEX IF NOT EXISTS "InsurerPrices_ProviderId_idx" ON "InsurerPrices" ("ProviderId");

-- PatientPlans: a patient's health plan at an insurer; at most one primary per patient.
CREATE TABLE IF NOT EXISTS "PatientPlans" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"CardNumber" text NOT NULL,
	"PlanName" text,
	"ValidUntil" date,
	"IsPrimary" boolean DEFAULT false NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "PatientPlans_Id_ProviderId_key" UNIQUE ("Id", "ProviderId"),
	CONSTRAINT "PatientPlans_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "PatientPlans_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "PatientPlans_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT,
	CONSTRAINT "PatientPlans_CardNumber_ck" CHECK ((char_length("CardNumber") BETWEEN 1 AND 20))
);
CREATE UNIQUE INDEX IF NOT EXISTS "PatientPlans_PatientId_primary_key" ON "PatientPlans" ("PatientId") WHERE "IsPrimary";
CREATE INDEX IF NOT EXISTS "PatientPlans_ProviderId_PatientId_idx" ON "PatientPlans" ("ProviderId", "PatientId");
CREATE INDEX IF NOT EXISTS "PatientPlans_InsurerId_idx" ON "PatientPlans" ("InsurerId");

-- TissBatches: one generated batch (XML + zip of the guide PDFs in the private bucket). The object keys are null and
-- FilesRemovedAt is set when a patient discard removed the files of a batch that also held other patients.
CREATE TABLE IF NOT EXISTS "TissBatches" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"BatchNumber" integer NOT NULL,
	"PeriodFrom" date NOT NULL,
	"PeriodTo" date NOT NULL,
	"TissVersion" text NOT NULL,
	"XmlObjectKey" text,
	"PdfObjectKey" text,
	"Hash" text NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"SentAt" timestamp with time zone,
	"FilesRemovedAt" timestamp with time zone,
	CONSTRAINT "TissBatches_Id_ProviderId_key" UNIQUE ("Id", "ProviderId"),
	CONSTRAINT "TissBatches_Provider_Number_key" UNIQUE ("ProviderId", "BatchNumber"),
	CONSTRAINT "TissBatches_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "TissBatches_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT,
	CONSTRAINT "TissBatches_Period_ck" CHECK (("PeriodTo" >= "PeriodFrom")),
	CONSTRAINT "TissBatches_BatchNumber_ck" CHECK (("BatchNumber" > 0)),
	CONSTRAINT "TissBatches_Files_ck" CHECK (("FilesRemovedAt" IS NOT NULL) OR (("XmlObjectKey" IS NOT NULL) AND ("PdfObjectKey" IS NOT NULL)))
);
CREATE INDEX IF NOT EXISTS "TissBatches_InsurerId_idx" ON "TissBatches" ("InsurerId");

-- TissGuides: the SP/SADT guide of a signed note. Value, procedure and CID-10 stay null until the provider fills them.
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "PatientId" uuid NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "PatientPlanId" uuid NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ProcedureCode" text;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ServiceDate" date NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "DurationMinutes" integer;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "Cid10" text;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "AuthorizationNumber" text;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "Quantity" integer DEFAULT 1 NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "UnitValue" numeric(10,2);
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "BatchId" uuid;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ReadyAt" timestamp with time zone;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL;
-- The plan's card number frozen when the guide is marked ready (fix round 1 of Task 4): later plan edits never change it.
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "CardNumber" text;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_ProviderId_fkey') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  -- Each guide points only at its own provider's note, patient, plan, insurer and batch.
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Note_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Note_fk" FOREIGN KEY ("NoteId", "ProviderId") REFERENCES "Notes"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Patient_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_PatientPlan_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_PatientPlan_fk" FOREIGN KEY ("PatientPlanId", "ProviderId") REFERENCES "PatientPlans"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Insurer_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  -- Deleting a batch frees its guides: only BatchId is nulled (the provider stays).
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Batch_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Batch_fk" FOREIGN KEY ("BatchId", "ProviderId") REFERENCES "TissBatches"("Id", "ProviderId") ON DELETE SET NULL ("BatchId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_ProcedureCode_fkey') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT;
  END IF;
  -- One guide per note; the guide number is the provider's own sequence.
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_NoteId_key') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_NoteId_key" UNIQUE ("NoteId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Provider_GuideNumber_key') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Provider_GuideNumber_key" UNIQUE ("ProviderId", "GuideNumber");
  END IF;
END $$;
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_Cid10_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Cid10_ck" CHECK ((("Cid10" IS NULL) OR ("Cid10" ~ '^[A-Z][0-9]{2}(\.[0-9]{1,2})?$'::text)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_AuthorizationNumber_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_AuthorizationNumber_ck" CHECK ((("AuthorizationNumber" IS NULL) OR (char_length("AuthorizationNumber") BETWEEN 1 AND 20)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_CardNumber_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_CardNumber_ck" CHECK ((("CardNumber" IS NULL) OR (char_length("CardNumber") BETWEEN 1 AND 20)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_UnitValue_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_UnitValue_ck" CHECK ((("UnitValue" IS NULL) OR ("UnitValue" > 0)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_Quantity_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Quantity_ck" CHECK (("Quantity" > 0));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_Duration_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Duration_ck" CHECK ((("DurationMinutes" IS NULL) OR ("DurationMinutes" > 0)));
CREATE INDEX IF NOT EXISTS "TissGuides_ProviderId_Status_idx" ON "TissGuides" ("ProviderId", "Status");
CREATE INDEX IF NOT EXISTS "TissGuides_PatientId_idx" ON "TissGuides" ("PatientId");
CREATE INDEX IF NOT EXISTS "TissGuides_BatchId_idx" ON "TissGuides" ("BatchId");
CREATE INDEX IF NOT EXISTS "TissGuides_PatientPlanId_idx" ON "TissGuides" ("PatientPlanId");

-- A discarded record takes no new plans or guides (same trigger as the other patient tables, F-06).
DROP TRIGGER IF EXISTS "PatientPlans_patient_not_discarded" ON "PatientPlans";
CREATE TRIGGER "PatientPlans_patient_not_discarded" BEFORE INSERT ON "PatientPlans" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();
DROP TRIGGER IF EXISTS "TissGuides_patient_not_discarded" ON "TissGuides";
CREATE TRIGGER "TissGuides_patient_not_discarded" BEFORE INSERT ON "TissGuides" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();

-- Audit actions: insurer_changed, patient_plan_changed, tiss_guide_changed, tiss_batch_generated, tiss_batch_downloaded,
-- tiss_batch_sent (ids and codes only). The guard looks for the new last action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%tiss_batch_sent%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text]))));
  END IF;
END $$;

-- Fix round 1 of Task 5. TissGuides.AuthorizationDate: the date the insurer granted the authorization (senha); the TISS
-- schema requires it whenever a senha is sent (ct_autorizacaoSADT/dataAutorizacao), so a guide with a senha cannot be
-- marked ready without it. Providers.CouncilUf: the state (UF acronym) of the council registration, which the guide needs
-- (dm_UF); CouncilState keeps the region printed with the registration ("CRP 06/12345"). Not backfilled: a region number
-- does not determine a state.
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "AuthorizationDate" date;
ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "CouncilUf" text;
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_CouncilUf_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_CouncilUf_ck"
  CHECK ((("CouncilUf" IS NULL) OR ("CouncilUf" = ANY (ARRAY['AC'::text, 'AL'::text, 'AP'::text, 'AM'::text, 'BA'::text, 'CE'::text, 'DF'::text, 'ES'::text, 'GO'::text, 'MA'::text, 'MT'::text, 'MS'::text, 'MG'::text, 'PA'::text, 'PB'::text, 'PR'::text, 'PE'::text, 'PI'::text, 'RJ'::text, 'RN'::text, 'RS'::text, 'RO'::text, 'RR'::text, 'SC'::text, 'SP'::text, 'SE'::text, 'TO'::text]))));
-- ===================================================================================================== end section 2

-- =====================================================================================================
-- F-2 (F-21): insurer authorizations (design/migrations/2026-12-02-insurer-authorizations.sql, same statements).
-- =====================================================================================================

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'InsurerAuthorizations' AND column_name = 'PatientPlanId')
     AND EXISTS (SELECT 1 FROM "InsurerAuthorizations") THEN
    RAISE EXCEPTION 'InsurerAuthorizations has rows that cannot be given a provider, plan and procedure code; clear them or backfill by hand first';
  END IF;
END $$;

ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Sessions_ck";
ALTER TABLE "InsurerAuthorizations" DROP COLUMN IF EXISTS "SessionsPerformed";
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "PatientPlanId" uuid NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "ProcedureCode" text NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "AuthorizationDate" date NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "Note" text;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL;

-- The composite target keys: a guide points at (authorization, provider, plan); an authorization at (plan, provider, patient, insurer).
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'PatientPlans_Id_Provider_Patient_Insurer_key') THEN
    ALTER TABLE "PatientPlans" ADD CONSTRAINT "PatientPlans_Id_Provider_Patient_Insurer_key" UNIQUE ("Id", "ProviderId", "PatientId", "InsurerId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Id_ProviderId_PatientPlanId_key') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Id_ProviderId_PatientPlanId_key" UNIQUE ("Id", "ProviderId", "PatientPlanId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_ProviderId_fkey') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Patient_fk') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Insurer_fk') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_PatientPlan_fk') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_PatientPlan_fk"
      FOREIGN KEY ("PatientPlanId", "ProviderId", "PatientId", "InsurerId") REFERENCES "PatientPlans"("Id", "ProviderId", "PatientId", "InsurerId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_ProcedureCode_fkey') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Plan_Number_key') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Plan_Number_key" UNIQUE ("ProviderId", "PatientPlanId", "Number");
  END IF;
  -- A guide links only to an authorization of its own provider and plan; deleting the authorization unlinks it (only AuthorizationId is nulled).
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Authorization_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Authorization_fk"
      FOREIGN KEY ("AuthorizationId", "ProviderId", "PatientPlanId") REFERENCES "InsurerAuthorizations"("Id", "ProviderId", "PatientPlanId") ON DELETE SET NULL ("AuthorizationId");
  END IF;
END $$;
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_AuthorizationId_fkey";

ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Sessions_ck";
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Sessions_ck" CHECK (("SessionsAuthorized" > 0));
ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Number_ck";
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Number_ck" CHECK ((char_length("Number") BETWEEN 1 AND 20));
ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Note_ck";
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Note_ck" CHECK ((("Note" IS NULL) OR (char_length("Note") <= 200)));
CREATE INDEX IF NOT EXISTS "InsurerAuthorizations_ProviderId_PatientId_idx" ON "InsurerAuthorizations" ("ProviderId", "PatientId");
CREATE INDEX IF NOT EXISTS "InsurerAuthorizations_PatientPlanId_idx" ON "InsurerAuthorizations" ("PatientPlanId");
CREATE INDEX IF NOT EXISTS "TissGuides_AuthorizationId_idx" ON "TissGuides" ("AuthorizationId");

-- A discarded record takes no new authorizations (same trigger as the other patient tables, F-06).
DROP TRIGGER IF EXISTS "InsurerAuthorizations_patient_not_discarded" ON "InsurerAuthorizations";
CREATE TRIGGER "InsurerAuthorizations_patient_not_discarded" BEFORE INSERT ON "InsurerAuthorizations" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();

-- Audit action authorization_changed (ids only). The guard looks for the new action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%authorization_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text, 'authorization_changed'::text]))));
  END IF;
END $$;

-- ===================================================================================================== end F-21

-- =====================================================================================================
-- F-3 (F-20): pre-submission checks (design/migrations/2026-12-02-pre-submission-checks.sql, same statements).
-- =====================================================================================================

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'DenialFlags' AND column_name = 'Fingerprint')
     AND EXISTS (SELECT 1 FROM "DenialFlags") THEN
    RAISE EXCEPTION 'DenialFlags has rows that cannot be given a provider and a fingerprint; clear them first';
  END IF;
END $$;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Id_ProviderId_key') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS "InsurerRules" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"ProcedureCode" text NOT NULL,
	"MinDurationMinutes" integer,
	"MaxSessionsPerMonth" integer,
	"MaxSessionsPerYear" integer,
	"RequiresAuthorization" boolean DEFAULT false NOT NULL,
	"RequiresCid" boolean DEFAULT false NOT NULL,
	"CidPrefixes" text[],
	"RequiredDocument" text,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "InsurerRules_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "InsurerRules_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "InsurerRules_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT,
	CONSTRAINT "InsurerRules_Insurer_Code_key" UNIQUE ("InsurerId", "ProcedureCode"),
	CONSTRAINT "InsurerRules_MinDuration_ck" CHECK ((("MinDurationMinutes" IS NULL) OR ("MinDurationMinutes" BETWEEN 1 AND 600))),
	CONSTRAINT "InsurerRules_MaxMonth_ck" CHECK ((("MaxSessionsPerMonth" IS NULL) OR ("MaxSessionsPerMonth" >= 1))),
	CONSTRAINT "InsurerRules_MaxYear_ck" CHECK ((("MaxSessionsPerYear" IS NULL) OR ("MaxSessionsPerYear" >= 1))),
	CONSTRAINT "InsurerRules_CidPrefixes_ck" CHECK ((("CidPrefixes" IS NULL) OR ((cardinality("CidPrefixes") BETWEEN 1 AND 20)
		AND (array_to_string("CidPrefixes", ',') ~ '^[A-Z][0-9]{0,2}(,[A-Z][0-9]{0,2})*$'::text)))),
	CONSTRAINT "InsurerRules_RequiredDocument_ck" CHECK ((("RequiredDocument" IS NULL) OR (char_length("RequiredDocument") BETWEEN 1 AND 80)))
);
CREATE INDEX IF NOT EXISTS "InsurerRules_ProviderId_idx" ON "InsurerRules" ("ProviderId");

ALTER TABLE "DenialFlags" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "DenialFlags" ADD COLUMN IF NOT EXISTS "Fingerprint" text NOT NULL;
ALTER TABLE "DenialFlags" ALTER COLUMN "Message" DROP NOT NULL;
ALTER TABLE "DenialFlags" DROP CONSTRAINT IF EXISTS "DenialFlags_GuideId_fkey";
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'DenialFlags_ProviderId_fkey') THEN
    ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'DenialFlags_Guide_fk') THEN
    ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_Guide_fk" FOREIGN KEY ("GuideId", "ProviderId") REFERENCES "TissGuides"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'DenialFlags_Guide_Rule_Fingerprint_key') THEN
    ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_Guide_Rule_Fingerprint_key" UNIQUE ("GuideId", "RuleKey", "Fingerprint");
  END IF;
END $$;
ALTER TABLE "DenialFlags" DROP CONSTRAINT IF EXISTS "DenialFlags_RuleKey_ck";
ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_RuleKey_ck" CHECK (("RuleKey" = ANY (ARRAY['min_duration'::text, 'max_month'::text, 'max_year'::text, 'authorization_required'::text, 'cid_required'::text, 'cid_prefix'::text, 'document_required'::text])));
ALTER TABLE "DenialFlags" DROP CONSTRAINT IF EXISTS "DenialFlags_Fingerprint_ck";
ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_Fingerprint_ck" CHECK (("Fingerprint" ~ '^[0-9a-f]{64}$'::text));

-- Audit actions insurer_rules_changed and guide_warning_dismissed (ids and rule keys only). The guard looks for the new action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%guide_warning_dismissed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text, 'authorization_changed'::text, 'insurer_rules_changed'::text, 'guide_warning_dismissed'::text]))));
  END IF;
END $$;


-- ===================================================================================================== end F-20

-- =====================================================================================================
-- F-4 (F-22): denial history (design/migrations/2026-12-03-denial-history.sql, same statements).
-- =====================================================================================================

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'Denials' AND column_name = 'Amount')
     AND EXISTS (SELECT 1 FROM "Denials") THEN
    RAISE EXCEPTION 'Denials has rows that cannot be given a provider and an amount; clear them first';
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS "DenialReasons" (
	"Code" text PRIMARY KEY,
	"Description" text NOT NULL,
	"CheckedAgainst" text NOT NULL,
	"Active" boolean DEFAULT true NOT NULL
);

INSERT INTO "DenialReasons" ("Code", "Description", "CheckedAgainst", "Active") VALUES
    ('1001', 'NÚMERO DA CARTEIRA INVÁLIDO', '202609', true),
    ('1002', 'NÚMERO DO CARTÃO NACIONAL DE SAÚDE INVÁLIDO', '202609', true),
    ('1006', 'ATENDIMENTO APÓS O DESLIGAMENTO DO BENEFICIÁRIO', '202609', true),
    ('1009', 'BENEFICIÁRIO COM PAGAMENTO EM ABERTO', '202609', true),
    ('1016', 'BENEFICIÁRIO COM ATENDIMENTO SUSPENSO', '202609', true),
    ('1024', 'PLANO NÃO EXISTENTE', '202609', true),
    ('1025', 'BENEFICIÁRIO NÃO POSSUI COBERTURA PARA ASSISTÊNCIA ODONTOLÓGICA', '202609', true),
    ('1103', 'PROTOCOLO NÃO É DE REAPRESENTAÇÃO', '202609', true),
    ('1104', 'VALOR TOTAL DO PROTOCOLO DIFERENTE DO VALOR TOTAL DAS GUIAS', '202609', true),
    ('1202', 'NÚMERO DO CNES INVÁLIDO', '202609', true),
    ('1206', 'CPF / CNPJ INVÁLIDO', '202609', true),
    ('1213', 'CBO (ESPECIALIDADE) INVÁLIDO', '202609', true),
    ('1217', 'ESPECIALIDADE NÃO CADASTRADA PARA O PRESTADOR', '202609', true),
    ('1304', 'COBRANÇA EM GUIA INDEVIDA', '202609', true),
    ('1305', 'ITEM PAGO EM OUTRA GUIA', '202609', true),
    ('1307', 'NÚMERO DA GUIA INVÁLIDO', '202609', true),
    ('1308', 'GUIA JÁ APRESENTADA', '202609', true),
    ('1311', 'PRESTADOR EXECUTANTE NÃO INFORMADO', '202609', true),
    ('1312', 'PRESTADOR CONTRATADO NÃO INFORMADO', '202609', true),
    ('1313', 'GUIA COM RASURA', '202609', true),
    ('1321', 'VALIDADE DA GUIA EXPIRADA', '202609', true),
    ('1322', 'COMPROVANTE PRESENCIAL OU GTO NÃO ENVIADO', '202609', true),
    ('1323', 'DATA PREENCHIDA INCORRETAMENTE', '202609', true),
    ('1411', 'SOLICITANTE NÃO INFORMADO', '202609', true),
    ('1414', 'DATA DE VALIDADE DA SENHA EXPIRADA', '202609', true),
    ('1417', 'SOLICITANTE NÃO HABILITADO', '202609', true),
    ('1422', 'ESPECIALIDADE NÃO CADASTRADA PARA O SOLICITANTE', '202609', true),
    ('1425', 'NECESSITA PRÉ-AUTORIZAÇÃO DA EMPRESA', '202609', true),
    ('1426', 'NÃO AUTORIZADO PELA AUDITORIA', '202609', true),
    ('1427', 'NECESSIDADE DE AUDITORIA MÉDICA', '202609', true),
    ('1431', 'PROCEDIMENTO NÃO AUTORIZADO NA FACE SOLICITADA', '202609', true),
    ('1432', 'PROCEDIMENTO NÃO AUTORIZADO PARA DENTE/REGIÃO SOLICITADA', '202609', true),
    ('1434', 'COBRANÇA DE CONTA DE CTI NEONATAL NA SENHA DO PARTO', '202609', true),
    ('1437', 'SENHA DE AUTORIZAÇÃO CANCELADA', '202609', true),
    ('1503', 'INDICADOR DE ACIDENTE INVÁLIDO', '202609', true),
    ('1506', 'TIPO DE INTERNAÇÃO INVÁLIDO', '202609', true),
    ('1509', 'CÓDIGO CID INVÁLIDO', '202609', true),
    ('1601', 'REINCIDÊNCIA NO ATENDIMENTO', '202609', true),
    ('1602', 'TIPO DE ATENDIMENTO INVÁLIDO OU NÃO INFORMADO', '202609', true),
    ('1603', 'TIPO DE CONSULTA INVÁLIDO', '202609', true),
    ('1604', 'TIPO DE SAÍDA INVÁLIDO', '202609', true),
    ('1607', 'ALTA HOSPITALAR ANTERIOR AO FINAL DA INTERVENÇÃO', '202609', true),
    ('1608', 'ALTA ANTERIOR À DATA DE INTERNAÇÃO', '202609', true),
    ('1705', 'VALOR APRESENTADO A MAIOR', '202609', true),
    ('1706', 'VALOR APRESENTADO A MENOR', '202609', true),
    ('1710', 'FALTA VISTO DA ENFERMAGEM', '202609', true),
    ('1711', 'PROCEDIMENTO PERTENCE A UM PACOTE ACORDADO E JÁ COBRADO', '202609', true),
    ('1713', 'FATURAMENTO INVÁLIDO', '202609', true),
    ('1716', 'PERCENTUAL DE REDUÇÃO/ACRÉSCIMO FORA DOS VALORES DEFINIDOS EM TABELA', '202609', true),
    ('1717', 'PAGO  CONFORME RELATÓRIO DE AUDITORIA EXTERNA - CONTA INICIAL', '202609', true),
    ('1719', 'REANÁLISE NEGADA, ANÁLISE CONFORME TABELA ACORDADA', '202609', true),
    ('1721', 'CÓDIGO COBRADO SUBSTITUÍDO PELO CÓDIGO PAGO', '202609', true),
    ('1722', 'PAGO CONFORME NEGOCIAÇÃO', '202609', true),
    ('1724', 'VISITA MÉDICA COBRADA PELA EQUIPE CIRÚRGICA INCLUÍDA NO PERÍODO DE 10 DIAS APÓS REALIZAÇÃO DO PROCEDIMENTO CIRÚRGICO', '202609', true),
    ('1733', 'RECUPERAÇÃO DE VALORES POR PAGAMENTO INDEVIDO', '202609', true),
    ('1736', 'CONTA AGUARDANDO NEGOCIAÇÃO PARA PAGAMENTO', '202609', true),
    ('1737', 'DIFERENÇA DEVE SER COBRADA DO BENEFICIÁRIO PELO PRESTADOR COMO FRANQUIA', '202609', true),
    ('1738', 'DOCUMENTO FISCAL NÃO ENVIADO', '202609', true),
    ('1740', 'ESTORNO DO VALOR DE PROCEDIMENTO PAGO', '202609', true),
    ('1741', 'HONORÁRIO OU PROCEDIMENTO JÁ PAGO A OUTRO PRESTADOR', '202609', true),
    ('1742', 'HONORÁRIO OU PROCEDIMENTO JÁ PAGO POR REEMBOLSO AO BENEFICIÁRIO', '202609', true),
    ('1743', 'NÃO HÁ NEGOCIAÇÃO PARA COBRANÇA DO KIT, DISCRIMINAR POR ITENS', '202609', true),
    ('1744', 'NEGOCIAÇÃO DIFERENCIADA DEVIDO A LIMINAR', '202609', true),
    ('1746', 'PERCENTUAL DE ACRÉSCIMO DIFERENTE DO NEGOCIADO', '202609', true),
    ('1747', 'PLANO DO BENEFICIÁRIO E O TIPO DE ACOMODAÇÃO NÃO PERMITEM ACRÉSCIMO DE HONORÁRIOS', '202609', true),
    ('1801', 'PROCEDIMENTO INVÁLIDO', '202609', true),
    ('1802', 'PROCEDIMENTO INCOMPATÍVEL COM O SEXO DO BENEFICIÁRIO', '202609', true),
    ('1803', 'IDADE DO BENEFICIÁRIO INCOMPATÍVEL COM O PROCEDIMENTO', '202609', true),
    ('1805', 'VALOR TOTAL DO PROCEDIMENTO DIFERENTE DO VALOR PROCESSADO', '202609', true),
    ('1806', 'QUANTIDADE DE PROCEDIMENTO DEVE SER MAIOR QUE ZERO', '202609', true),
    ('1809', 'COBRANÇA DE PROCEDIMENTO NÃO EXECUTADO', '202609', true),
    ('1811', 'PROCEDIMENTO SEM REGISTRO DE EXECUÇÃO', '202609', true),
    ('1818', 'COBRANÇA DE PROCEDIMENTO QUE EXIGE AUTORIZAÇÃO PRÉVIA', '202609', true),
    ('1819', 'COBRANÇA DE PROCEDIMENTO COM HISTÓRIA CLÍNICA/HIPÓTESE DIAGNÓSTICA NÃO COMPATÍVEL', '202609', true),
    ('1832', 'PROCEDIMENTO NÃO PERMITE COBRANÇA DE AUXILIAR DE ANESTESISTA', '202609', true),
    ('1834', 'PORTE ANESTÉSICO COBRADO INCOMPATÍVEL COM O PORTE DO PROCEDIMENTO REALIZADO', '202609', true),
    ('1836', '"ANALGESIA POR DIA SUBSEQUENTE" INCOMPATÍVEL COM A VIA DE ADMINISTRAÇÃO DO MEDICAMENTO - VO OU IV PERIFÉRICA - SENDO LIBERADA VISITA HOSPITALAR', '202609', true),
    ('1837', 'NÃO CABE PAGAMENTO DO HONORÁRIO INTEGRAL POR SER VIA DE ACESSO CIRÚRGICO DIFERENTE', '202609', true),
    ('1903', 'PERMANÊNCIA HOSPITALAR INCOMPATÍVEL COM A EVOLUÇÃO CLÍNICA', '202609', true),
    ('1904', 'PERMANÊNCIA HOSPITALAR INCOMPATÍVEL COM O PROCEDIMENTO AUTORIZADO', '202609', true),
    ('1918', 'PLANO DO BENEFICIÁRIO NÃO CONTEMPLA DIÁRIA DE ACOMPANHANTE', '202609', true),
    ('2502', 'COBRANÇA DE DUAS AVALIAÇÕES FISIOTERÁPICAS', '202609', true),
    ('2503', 'COBRANÇA DE PSICOTERAPIA INDIVIDUAL, QUANDO O APLICADO É A COBRANÇA DE PSICOTERAPIA EM GRUPO', '202609', true),
    ('2505', 'O CÓDIGO COBRADO É DIFERENTE DO CÓDIGO AUTORIZADO', '202609', true),
    ('2506', 'A QUANTIDADE DE SESSÕES COBRADAS É DIFERENTE DA QUANTIDADE AUTORIZADA', '202609', true),
    ('2507', 'O CÓDIGO AUTORIZADO ESTÁ INCOMPATÍVEL COM A PRESCRIÇÃO MÉDICA SOLICITADA', '202609', true),
    ('2509', 'COBRANÇA DO PROCEDIMENTO SERIADO INCOMPATÍVEL COM O QUADRO CLÍNICO', '202609', true),
    ('2512', 'COBRANÇA DE SESSÕES DE FISIOTERAPIA EM DESACORDO COM AS EVOLUÇÕES DO PRONTUÁRIO MÉDICO', '202609', true),
    ('2513', 'COBRANÇA DE TRATAMENTO SERIADO SEM JUSTIFICATIVA CLÍNICA/TÉCNICA', '202609', true),
    ('2516', 'QUANTIDADE COBRADA DIFERENTE DA REALIZADA', '202609', true),
    ('2603', 'COBRANÇA DE HONORÁRIO SEM REGISTRO DA EFETIVA PARTICIPAÇÃO DO PROFISSIONAL', '202609', true),
    ('2604', 'PROCEDIMENTO PRINCIPAL NÃO REQUER EQUIPE MÉDICA', '202609', true),
    ('2611', 'COBRANÇA DE ESPECIALISTA NÃO JUSTIFICADA NO EVENTO', '202609', true),
    ('2814', 'ITENS DE COMPOSIÇÃO DO PACOTE NÃO REALIZADOS', '202609', true),
    ('2902', 'GLOSA MANTIDA', '202609', true),
    ('2903', 'PEDIDO DE REVISÃO SEM JUSTIFICATIVA', '202609', true),
    ('2904', 'MAIS DE UM RECURSO DE GLOSA PARA A MESMA GUIA/PROTOCOLO', '202609', true),
    ('2905', 'A GUIA NÃO É DE REVISÃO', '202609', true),
    ('2908', 'SOLICITAÇÃO DE REANÁLISE EFETUADA DE FORMA INCORRETA', '202609', true),
    ('2909', 'PRAZO PARA SOLICITAÇÃO DE RECURSO DE GLOSA PRESCRITO', '202609', true),
    ('3019', 'EVENTO SOB ANÁLISE TÉCNICA, AGUARDANDO LIBERAÇÃO DE CONFIRMAÇÃO PARA POSTERIOR PAGAMENTO', '202609', true),
    ('3020', 'CONFORME DOCUMENTAÇÃO RADIOGRÁFICA ENVIADA, EVENTO REALIZADO INADEQUADAMENTE', '202609', true),
    ('3021', 'FALHA EM INFORMAÇÃO DE DADOS DE ARCADAS/HEMI-ARCOS', '202609', true),
    ('3022', 'FALHA EM INFORMAÇÃO DE DADOS DE DENTE INICIAL E/OU FINAL', '202609', true),
    ('3023', 'FALHA EM INFORMAÇÃO DE DADOS DE FACES DOS DENTES', '202609', true),
    ('3024', 'EVENTO SÓ POSSÍVEL EM DENTES DECÍDUOS', '202609', true),
    ('3025', 'EVENTO SÓ POSSÍVEL EM DENTES PERMANENTES', '202609', true),
    ('3026', 'ERRO NAS INFORMAÇÕES DE ORDEM DOS DENTES INICIAL E FINAL', '202609', true),
    ('3027', 'DESACORDO ENTRE O TIPO DE DENTE E O NÚMERO DE CANAIS SOLICITADOS', '202609', true),
    ('3029', 'EVENTO NÃO INDICADO PELA AUDITORIA INICIAL', '202609', true),
    ('3030', 'AUDITORIA FINAL CONSTA QUE A RESTAURAÇÃO FOI REALIZADA EM OUTRO MATERIAL', '202609', true),
    ('3031', 'RADIOGRAFIA FORA DOS PADRÕES TÉCNICOS', '202609', true),
    ('3032', 'INTERVALO DA ÚLTIMA MPP INFERIOR A TRÊS MESES', '202609', true),
    ('3033', 'INTERVALO DA ÚLTIMA MPP INFERIOR A QUATRO MESES', '202609', true),
    ('3038', 'RADIOGRAFIA INICIAL INCONGRUENTE COM A RADIOGRAFIA FINAL', '202609', true),
    ('3039', 'RADIOGRAFIA NÃO CORRESPONDE AO PROCEDIMENTO COBRADO', '202609', true),
    ('3040', 'GLOSA TÉCNICA (ESPECIFICAR DETALHADAMENTE)', '202609', true),
    ('3041', 'AGUARDANDO DOCUMENTAÇÃO DE ORTODONTIA', '202609', true),
    ('3045', 'APÓS ANÁLISE DA RADIOGRAFIA INICIAL, VERIFICOU-SE EXODONTIA DE FRAGMENTO RADICULAR', '202609', true),
    ('3046', 'AUDITORIA FINAL CONSTA QUE O PROCEDIMENTO FOI REALIZADO COM OUTRO MATERIAL', '202609', true),
    ('3047', 'AUSÊNCIA DE IMAGEM/FOTO/RADIOGRAFIA/ DIAGNÓSTICO PÓS PROCEDIMENTO ODONTOLÓGICO', '202609', true),
    ('3051', 'DOCUMENTAÇÃO EM ANÁLISE', '202609', true),
    ('3055', 'IDENTIFICADO TRATAMENTO ENDODÔNTICO E NÃO RETRATAMENTO', '202609', true),
    ('3056', 'NA AUDITORIA FOI CONSTATADA DIVERGÊNCIA NA QUANTIDADE DE FACES RESTAURADAS', '202609', true),
    ('3057', 'NÃO APRESENTA A QUANTIDADE MÍNIMA DE ELEMENTOS DENTÁRIOS POR SEGMENTO', '202609', true),
    ('3061', 'NECESSÁRIA AVALIAÇÃO DO ESPECIALISTA', '202609', true),
    ('3063', 'O PLANO DE TRATAMENTO AUTORIZADO SERÁ CANCELADO DEVIDO À TROCA DE PROFISSIONAL', '202609', true),
    ('3064', 'PROCEDIMENTO AUTORIZADO APENAS PARA DENTES TRATADOS ENDODONTICAMENTE', '202609', true),
    ('3065', 'PROCEDIMENTO AUTORIZADO SOMENTE PARA DENTES ANTERIORES', '202609', true),
    ('3066', 'PROCEDIMENTO EM DESACORDO COM O ANEXO GUIA TRATAMENTO ODONTOLÓGICO SITUAÇÃO INICIAL', '202609', true),
    ('3067', 'RADIOGRAFIA FINAL NÃO ENVIADA', '202609', true),
    ('3068', 'RADIOGRAFIA FINAL SEM DISSOCIAÇÃO DOS CONDUTOS', '202609', true),
    ('3072', 'RADIOGRAFIA INDICA CANAL(AIS) NÃO OBTURADO(S)', '202609', true),
    ('3074', 'RADIOGRAFIA INDICA EXCESSO DE MATERIAL', '202609', true),
    ('3075', 'RADIOGRAFIA INDICA FALHA NA OBTURAÇÃO DO(S) CONDUTO(S)', '202609', true),
    ('3076', 'RADIOGRAFIA INDICA FALTA DE ADAPTAÇÃO DA COROA/NÚCLEO', '202609', true),
    ('3077', 'RADIOGRAFIA INDICA FALTA DE ADAPTAÇÃO DA COROA/PEÇA PROTÉTICA', '202609', true),
    ('3078', 'RADIOGRAFIA INDICA NÚCLEO INADEQUADO', '202609', true),
    ('3080', 'RADIOGRAFIA INICIAL E FINAL NÃO ENVIADAS', '202609', true),
    ('3081', 'RADIOGRAFIA INICIAL NÃO ENVIADA', '202609', true),
    ('3082', 'RADIOGRAFIA/IMAGEM INDICA FALHA NA RESTAURAÇÃO', '202609', true),
    ('3085', 'RADIOGRAFIA NÃO CORRESPONDE AO PROCEDIMENTO SOLICITADO', '202609', true),
    ('3088', 'VALOR ACATADO, CONFORME REAJUSTE RETROATIVO', '202609', true),
    ('3090', 'NECESSÁRIO ENVIAR AS ETIQUETAS E SELOS HEMOTERÁPICOS DO MATERIAL UTILIZADO', '202609', true),
    ('3093', 'VALOR ACATADO POR AUTORIZAÇÃO ESPECIAL', '202609', true),
    ('3094', 'VALOR DA TAXA ADMINISTRATIVA ALTERADO EM RAZÃO DE GLOSAS', '202609', true),
    ('3095', 'RECURSO DE GLOSA ACATADO', '202609', true),
    ('3096', 'ATENDIMENTO NÃO CONFIRMADO PELO BENEFICIÁRIO', '202609', true),
    ('3097', 'TIPO DE ATENDIMENTO INCOMPATÍVEL COM A SEGMENTAÇÃO ASSISTENCIAL CONTRATADA', '202609', true),
    ('3098', 'O PRESTADOR POSSUI PACOTE CONTRATADO PARA ESTE PROCEDIMENTO. VERIFIQUE O CÓDIGO CORRESPONDENTE', '202609', true),
    ('3100', 'PARA LIBERAR ESTE ACESSO, ENTRE EM CONTATO COM A OPERADORA E SOLICITE O CADASTRAMENTO DO SEU CÓDIGO DE ORIGEM', '202609', true),
    ('3101', 'O PROCEDIMENTO SOLICITADO É DE EXECUÇÃO ÚNICA E JÁ FOI REALIZADO PELO BENEFICIÁRIO', '202609', true),
    ('3102', 'É NECESSÁRIO TER UM PROCEDIMENTO RELACIONADO À SOLICITAÇÃO', '202609', true),
    ('3103', 'SOLICITAÇÃO DE AUTORIZAÇÃO FORA DO PRAZO ACORDADO', '202609', true),
    ('3104', 'RECUSADO, CONFORME JUNTA MÉDICA/ODONTOLÓGICA', '202609', true),
    ('3105', 'ITEM COM UTILIZAÇÃO SUSPENSA PELO ÓRGÃO COMPETENTE', '202609', true),
    ('3106', 'REGISTRO ANVISA INVÁLIDO OU NÃO INFORMADO', '202609', true),
    ('3107', 'ITEM CATEGORIZADO COMO NÃO DESCARTÁVEL', '202609', true),
    ('3108', 'ITEM INCLUSO NO PACOTE NEGOCIADO', '202609', true),
    ('3109', 'PROCEDIMENTO SOLICITADO NÃO AUTORIZADO POR NÃO CONSTAR DO ROL DE PROCEDIMENTOS E EVENTOS EM SAÚDE DA ANS', '202609', true),
    ('3110', 'BLOQUEIO JUDICIAL', '202609', true),
    ('3111', 'CAMPO CONDICIONADO NÃO PREENCHIDO OU INCORRETO', '202609', true),
    ('3112', 'DESCONTO DE COPARTICIPAÇÃO/FRANQUIA CONFORME CONTRATO', '202609', true),
    ('3113', 'NECESSÁRIO ENVIO DE  RADIOGRAFIA  PERIAPICAL DA REGIÃO', '202609', true),
    ('3114', 'NECESSÁRIO ENVIO DE RADIOGRAFIA INTERPROXIMAL DA REGIÃO', '202609', true),
    ('3115', 'NECESSÁRIO ENVIO DE RADIOGRAFIA OCLUSAL DA REGIÃO', '202609', true),
    ('3117', 'PROCEDIMENTO ODONTOLÓGICO COM INDICAÇÃO TÉCNICA EM PROGNÓSTICO DESFAVORÁVEL', '202609', true),
    ('3118', 'NECESSÁRIO ENVIAR TERMO DE CONSENTIMENTO INFORMADO', '202609', true),
    ('3119', 'NECESSÁRIO ENVIAR TERMO DE RESPONSABILIDADE PROFISSIONAL', '202609', true),
    ('3120', 'NECESSÁRIO O ENVIO DO PEDIDO DO PROFISSIONAL SOLICITANTE', '202609', true),
    ('3122', 'SOLICITAÇÃO DE REEMBOLSO EM PLANO SEM DIREITO À LIVRE ESCOLHA', '202609', true),
    ('3123', 'ITEM PARA A MESMA FINALIDADE JÁ AUTORIZADO', '202609', true),
    ('3124', 'RADIOGRAFIA SUGERE INDICAÇÃO DE EXODONTIA', '202609', true),
    ('3126', 'COBRANÇA DE ITEM ANTERIOR À DATA DE REALIZAÇÃO', '202609', true),
    ('3127', 'IMAGEM SUGERE ALTERAÇÃO PATOLÓGICA', '202609', true),
    ('3128', 'IMAGEM SUGERE PRESENÇA DE ARTEFATO DE IMAGEM', '202609', true),
    ('3129', 'IMAGEM SUGERE PRESENÇA DE CORPO ESTRANHO', '202609', true),
    ('3130', 'IMAGEM SUGERE IMPLANTE EM PROCESSO DE OSSEOINTEGRAÇÃO', '202609', true),
    ('3131', 'ENVIAR PLANO DE TRATAMENTO ORTODÔNTICO INICIAL', '202609', true),
    ('3132', 'ENVIAR PLANO DE TRATAMENTO ORTODÔNTICO INTERMEDIÁRIO', '202609', true),
    ('3133', 'TRATAMENTO ORTODÔNTICO CONCLUÍDO', '202609', true),
    ('3134', 'TRATAMENTO ORTODÔNTICO EM  FASE DE CONTENÇÃO', '202609', true),
    ('3136', 'PROCEDIMENTO OU ITEM ASSISTENCIAL AUTORIZADO', '202609', true),
    ('3138', 'CONDIÇÃO CLÍNICA INCOMPATÍVEL COM A SOLICITAÇÃO', '202609', true),
    ('3140', 'ABANDONO DE TRATAMENTO PELO BENEFICIÁRIO', '202609', true),
    ('3142', 'ITEM NÃO CONTRATADO', '202609', true),
    ('3143', 'VALOR ACATADO POR DECISÃO JUDICIAL /LIMINAR', '202609', true),
    ('3144', 'NÃO É NECESSÁRIA AUTORIZAÇÃO PRÉVIA', '202609', true),
    ('3145', 'NÃO AUTORIZADO POR MOTIVO TÉCNICO', '202609', true),
    ('3146', 'PRODUTO CONTRATADO NÃO ADAPTADO À LEI 9.656/98, SEM COBERTURA CONTRATUAL PARA O ITEM SOLICITADO', '202609', true),
    ('3147', 'MATERIAL PASSÍVEL DE REPROCESSAMENTO', '202609', true),
    ('3148', 'TIPO DE TRANSAÇÃO INVÁLIDO', '202609', true),
    ('3149', 'INDICADOR DE ENVIO EM PAPEL INVÁLIDO', '202609', true),
    ('3150', 'CÓDIGO DA TABELA INVÁLIDO', '202609', true),
    ('3155', 'PARTOGRAMA OU RELATÓRIO MÉDICO NÃO DISPONÍVEL PARA CONSULTA DA OPERADORA', '202609', true),
    ('5001', 'MENSAGEM ELETRÔNICA FORA DO PADRÃO TISS', '202609', true),
    ('5002', 'NÃO FOI POSSÍVEL VALIDAR O ARQUIVO XML', '202609', true),
    ('5003', 'ENDEREÇO DO REMETENTE INVÁLIDO', '202609', true),
    ('5004', 'ENDEREÇO DO DESTINATÁRIO INVÁLIDO', '202609', true),
    ('5005', 'REMETENTE NÃO IDENTIFICADO', '202609', true),
    ('5006', 'DESTINATÁRIO NÃO IDENTIFICADO', '202609', true),
    ('5007', 'MENSAGEM INCONSISTENTE OU INCOMPLETA', '202609', true),
    ('5010', 'ENVIO DE MENSAGEM NÃO FOI TERMINADO', '202609', true),
    ('5011', 'ENVIO DE MENSAGEM FINALIZADA', '202609', true),
    ('5012', 'RECEBIMENTO DE MENSAGEM NÃO FINALIZADO', '202609', true),
    ('5013', 'RECEBIMENTO DE MENSAGEM FINALIZADA', '202609', true),
    ('5017', 'ARQUIVO PROCESSADO PELA ANS', '202609', true),
    ('5018', 'CERTIFICADO DIGITAL INVÁLIDO', '202609', true),
    ('5019', 'CERTIFICADO DIGITAL VENCIDO', '202609', true),
    ('5020', 'CERTIFICADO DIGITAL REVOGADO', '202609', true),
    ('5021', 'CADEIA DE CERTIFICAÇÃO INVÁLIDA', '202609', true),
    ('5022', 'ASSINATURA DIGITAL NÃO CONFERE', '202609', true),
    ('5023', 'COMPETÊNCIA NÃO ESTÁ LIBERADA PARA ENVIO DE DADOS', '202609', true),
    ('5024', 'OPERADORA INATIVA NA COMPETÊNCIA DOS DADOS', '202609', true),
    ('5025', 'DATA DE REGISTRO DA TRANSAÇÃO INVÁLIDA', '202609', true),
    ('5026', 'HORA DE REGISTRO DA TRANSAÇÃO INVÁLIDA', '202609', true),
    ('5027', 'REGISTRO ANS DA OPERADORA INVÁLIDO', '202609', true),
    ('5028', 'VERSÃO DO PADRÃO INVÁLIDA', '202609', true),
    ('5029', 'INDICADOR INVÁLIDO', '202609', true),
    ('5030', 'CÓDIGO DO MUNÍCIPIO INVÁLIDO', '202609', true),
    ('5032', 'INDICADOR DE RECÉM-NATO INVÁLIDO', '202609', true),
    ('5033', 'MOTIVO DE ENCERRAMENTO INVÁLIDO', '202609', true),
    ('5034', 'VALOR NÃO INFORMADO', '202609', true),
    ('5035', 'CÓDIGO DA TABELA DE REFERÊNCIA NÃO INFORMADO', '202609', true),
    ('5036', 'CÓDIGO DO GRUPO DO PROCEDIMENTO INVÁLIDO', '202609', true),
    ('5037', 'CÓDIGO DO DENTE INVÁLIDO', '202609', true),
    ('5038', 'CÓDIGO DA REGIÃO DA BOCA INVÁLIDO', '202609', true),
    ('5039', 'CÓDIGO DA FACE DO DENTE INVÁLIDO', '202609', true),
    ('5040', 'VALOR DEVE SER MAIOR QUE ZERO', '202609', true),
    ('5042', 'VALOR INFORMADO DA GUIA DIFERENTE DO SOMATÓRIO DO VALOR INFORMADO DOS ITENS', '202609', true),
    ('5043', 'MOTIVO INVÁLIDO', '202609', true),
    ('5044', 'JÁ EXISTEM INFORMAÇÕES NA ANS PARA A COMPETÊNCIA INFORMADA', '202609', true),
    ('5045', 'COMPETÊNCIA ANTERIOR NÃO ENVIADA', '202609', true),
    ('5046', 'COMPETÊNCIA INVÁLIDA', '202609', true),
    ('5047', 'NÚMERO DO LOTE NÃO INFORMADO', '202609', true),
    ('5048', 'DATA DE NASCIMENTO DO BENEFICIÁRIO INVÁLIDA', '202609', true),
    ('5049', 'VALOR TOTAL MENOR QUE ZERO NA GUIA', '202609', true),
    ('5050', 'VALOR INFORMADO INVÁLIDO', '202609', true),
    ('5052', 'IDENTIFICADOR INEXISTENTE', '202609', true),
    ('5053', 'IDENTIFICADOR JÁ INFORMADO', '202609', true),
    ('5054', 'IDENTIFICADOR NÃO ENCONTRADO', '202609', true),
    ('5055', 'IDENTIFICADOR JÁ INFORMADO NA COMPETÊNCIA', '202609', true),
    ('5056', 'IDENTIFICADOR NÃO INFORMADO NA COMPETÊNCIA', '202609', true),
    ('5057', 'GUIA DE CONSULTA COM MAIS DE UM PROCEDIMENTO', '202609', true),
    ('5058', 'PROCEDIMENTO INCOMPATÍVEL COM O TIPO DE GUIA', '202609', true),
    ('5059', 'EXCLUSÃO INVÁLIDA - EXISTEM LANÇAMENTOS VINCULADOS A ESTA FORMA DE CONTRATAÇÃO', '202609', true),
    ('5060', 'VALOR TOTAL PAGO DIFERENTE DA SOMA DAS PARCELAS PAGAS NO LANÇAMENTO', '202609', true),
    ('5061', 'TIPO DE ATENDIMENTO OPERADORA INTERMEDIÁRIA NÃO INFORMADO', '202609', true),
    ('5062', 'REGISTRO ANS DA OPERADORA INTERMEDIÁRIA NÃO INFORMADO', '202609', true),
    ('3156', 'TOKEN INVÁLIDO', '202609', true),
    ('3157', 'QR CODE INVÁLIDO', '202609', true),
    ('3158', 'BIOMETRIA – FALHA NA TRANSMISSÃO', '202609', true),
    ('3159', 'BIOMETRIA – NÃO COMPATÍVEL', '202609', true),
    ('3160', 'TIME OUT - TENTE NOVAMENTE', '202609', true),
    ('3161', 'PRAZO DE ENVIO FORA DO PERÍODO CONTRATUAL ACORDADO ENTRE AS PARTES', '202609', true),
    ('3163', 'NÃO NECESSITA DE IMAGEM', '202609', true),
    ('3164', 'ARQUIVO ENVIADO NÃO É DE IMAGEM', '202609', true),
    ('3165', 'ARQUIVO DE IMAGEM CORROMPIDO', '202609', true),
    ('3166', 'ARQUIVO ENVIADO EXCEDE O TAMANHO MÁXIMO PERMITIDO', '202609', true),
    ('3167', 'SEQUENCIAL INVÁLIDO', '202609', true),
    ('3168', 'ASSINATURA DIGITAL INVÁLIDA OU NÃO ENVIADA', '202609', true),
    ('5063', 'PAR CNPJ x CNES NAO ENCONTRADO NA BASE DO CNES', '202609', true),
    ('5064', 'TIPO DE ESTABELECIMENTO NO CNES NÃO É APTO PARA INTERNAÇÃO', '202609', true),
    ('5067', 'DIAGNÓSTICO EM DUPLICIDADE', '202609', true),
    ('5068', 'DECLARAÇÃO DIFERENTE DO LANÇAMENTO ANTERIOR DA GUIA', '202609', true),
    ('5069', 'CÓDIGO DO DENTE DIFERENTE DO LANÇAMENTO ANTERIOR DA GUIA', '202609', true),
    ('5070', 'CÓDIGO DA REGIÃO DA BOCA DIFERENTE DO LANÇAMENTO ANTERIOR DA GUIA', '202609', true),
    ('5071', 'CÓDIGO DA FACE DO DENTE DIFERENTE DO LANÇAMENTO ANTERIOR DA GUIA', '202609', true),
    ('5072', 'VALOR INFORMADO DIFERENTE DO LANÇAMENTO ANTERIOR DA GUIA', '202609', true),
    ('5073', 'O PRIMEIRO LANCAMENTO DA GUIA SÓ PODE SER EXCLUIDO SE ELE FOR O ÚNICO', '202609', true),
    ('5074', 'REGIME DE ATENDIMENTO INVÁLIDO', '202609', true),
    ('5075', 'CID DIFERENTE DO LANÇAMENTO ANTERIOR DA GUIA', '202609', true),
    ('5076', 'CPF NÃO ENCONTRADO NA RECEITA FEDERAL', '202609', true),
    ('5077', 'SEXO NA RECEITA FEDERAL DIFERENTE DO INFORMADO PARA O CPF', '202609', true),
    ('5078', 'DATA DE NASCIMENTO NA RECEITA FEDERAL DIFERENTE DA INFORMADA PARA O CPF', '202609', true),
    ('5080', 'MODELO DE REMUNERAÇÃO NÃO INFORMADO', '202609', true),
    ('5081', 'MODELO DE REMUNERAÇÃO NÃO DEVE SER INFORMADO PARA REEMBOLSO/PRESTADOR EVENTUAL', '202609', true),
    ('5083', 'SOMA DOS VALORES DOS MODELOS DE REMUNERAÇÃO DIFERENTE DO VALOR INFORMADO DA GUIA', '202609', true),
    ('5084', 'UNIDADE DE MEDIDA NÃO DEVE SER PREENCHIDA PARA A TABELA TUSS INFORMADA', '202609', true),
    ('5085', 'UNIDADE DE MEDIDA É OBRIGATÓRIA PARA A TABELA TUSS INFORMADA', '202609', true),
    ('5086', 'DADO DIVERGENTE COM A RECEITA FEDERAL PARA ESTE CNS (CPF/SEXO/DATA NASCIMENTO)', '202609', true),
    ('1017', 'DATA DE VALIDADE DA CARTEIRA VENCIDA', '202609', true),
    ('1102', 'PROTOCOLO É DE REAPRESENTAÇÃO', '202609', true),
    ('1301', 'TIPO DE GUIA INVÁLIDO', '202609', true),
    ('1505', 'REGIME DE INTERNAÇÃO INVÁLIDO', '202609', true),
    ('1605', 'INTERVENÇÃO ANTERIOR À ADMISSÃO', '202609', true),
    ('1609', 'MOTIVO DE SAÍDA INVÁLIDO', '202609', true),
    ('1718', 'REANÁLISE NEGADA, PAGO CONFORME RELATÓRIO DE AUDITORIA', '202609', true),
    ('1732', 'QUIMIOTERAPIA (QT) COM DATA DE EVENTO DIVERGENTE DA LIBERADA', '202609', true),
    ('1734', 'COBRADA CONTA ABERTA, PAGO O PACOTE CONFORME NEGOCIAÇÃO', '202609', true),
    ('1814', 'COBRANÇA DE PROCEDIMENTO COM DATA DE AUTORIZAÇÃO POSTERIOR À DO ATENDIMENTO', '202609', true),
    ('1822', 'COBRANÇA DE PROCEDIMENTO COM AUSÊNCIA DE RESULTADO OU LAUDO TÉCNICO', '202609', true),
    ('1823', 'PROCEDIMENTO REALIZADO PELO MESMO PROFISSIONAL, NA MESMA ESPECIALIDADE, EM PRAZO INFERIOR AO ESTIPULADO SEM JUSTIFICATIVA ADEQUADA', '202609', true),
    ('1827', 'COBRANÇA DE OUTRO PROCEDIMENTO EM OUTRA GUIA, NA MESMA DATA, PELO MESMO PROFISSIONAL COM MESMO GRAU DE PARTICIPAÇÃO - LIBERADO VALOR REFERENTE À VIA DE ACESSO DO PROCEDIMENTO SECUNDÁRIO', '202609', true),
    ('1829', 'ADICIONAL DE VÍDEO NÃO PREVISTO PARA O PROCEDIMENTO', '202609', true),
    ('1839', 'NECESSÁRIO ENVIO DO RESULTADO DO EXAME ANATOMOPATOLÓGICO', '202609', true),
    ('1910', 'COBRANÇA DE DIÁRIAS EM LOCAIS DE ACOMODAÇÕES DIFERENTES, NO MESMO DIA', '202609', true),
    ('1911', 'PERMANÊNCIA HOSPITALAR PARA INVESTIGAÇÃO INJUSTIFICADA', '202609', true),
    ('1917', 'FALTA PRORROGAÇÃO PARA QUANTIDADE DE DIÁRIAS COBRADAS', '202609', true),
    ('2504', 'QUANTIDADE DE SESSÕES COBRADAS NÃO CONDIZ COM AS ASSINATURAS NO CONTROLE DE TRATAMENTO SERIADO', '202609', true),
    ('2511', 'AUSÊNCIA DE EVOLUÇÃO NO PRONTUÁRIO MÉDICO DO TRATAMENTO SERIADO REALIZADO', '202609', true),
    ('2601', 'CODIFICAÇÃO INCORRETA/INADEQUADA DO PROCEDIMENTO', '202609', true),
    ('2605', 'NÃO CABE PAGAMENTO DO HONORÁRIO INTEGRAL POR SER A MESMA VIA DE ACESSO CIRÚRGICO', '202609', true),
    ('2607', 'COBRANÇA DE HONORÁRIOS EM DUPLICIDADE', '202609', true),
    ('3028', 'EVENTO RESTRITO A ESPECIALISTAS', '202609', true),
    ('3042', 'APÓS ANÁLISE DA RADIOGRAFIA INICIAL, VERIFICOU-SE EXODONTIA DE INCLUSO', '202609', true),
    ('3043', 'APÓS ANÁLISE DA RADIOGRAFIA INICIAL, VERIFICOU-SE EXODONTIA DE SEMI-INCLUSO', '202609', true),
    ('3044', 'APÓS ANÁLISE DA RADIOGRAFIA INICIAL, VERIFICOU-SE EXODONTIA SIMPLES', '202609', true),
    ('3050', 'COBRANÇA DE URGÊNCIA/EMERGÊNCIA NA VIGÊNCIA DO TRATAMENTO ODONTOLÓGICO', '202609', true),
    ('3053', 'ELEMENTOS PODEM SER VISUALIZADOS EM UMA MESMA PELÍCULA', '202609', true),
    ('3054', 'IDENTIFICADO(S) CONDUTO(S) NÃO OBTURADO(S)', '202609', true),
    ('3069', 'RADIOGRAFIA INDICA A NECESSIDADE DE TRATAMENTO ENDODÔNTICO', '202609', true),
    ('3070', 'RADIOGRAFIA INDICA A PRESENÇA DE RAIZ RESIDUAL NO ALVEÓLO', '202609', true),
    ('3071', 'RADIOGRAFIA INDICA AUSÊNCIA DE NÚCLEO', '202609', true),
    ('3073', 'RADIOGRAFIA INDICA DESVIO DA TRAJETÓRIA DO CANAL', '202609', true),
    ('3125', 'RADIOGRAFIA SUGERE INDICAÇÃO DE RETRATAMENTO ENDODÔNTICO', '202609', true),
    ('3135', 'PROFISSIONAL INFORMADO PARA REEMBOLSO PERTENCE À REDE DA OPERADORA', '202609', true),
    ('5014', 'CÓDIGO HASH INVÁLIDO. MENSAGEM PODE ESTAR CORROMPIDA', '202609', true),
    ('5015', 'NÚMERO DE GUIAS/DEMONSTRATIVOS DENTRO DA MENSAGEM SUPERIOR AO TAMANHO MÁXIMO PERMITIDO', '202609', true),
    ('5016', 'SEM NENHUMA OCORRÊNCIA DE MOVIMENTO NA COMPETÊNCIA PARA ENVIO À ANS', '202609', true),
    ('5051', 'COMPETÊNCIA DO ARQUIVO DIFERENTE DA COMPETÊNCIA DA DATA DE PROCESSAMENTO DO LANÇAMENTO', '202609', true),
    ('5066', 'NÚMERO DA DECLARAÇÃO EM DUPLICIDADE', '202609', true),
    ('5079', 'MODELO DE REMUNERAÇÃO EM DUPLICIDADE', '202609', true),
    ('3139', 'TRATAMENTO ORTODÔNTICO SUSPENSO A PEDIDO DO DENTISTA', '202609', true),
    ('5082', 'MODELO DE REMUNERAÇÃO NÃO DEVE SER INFORMADO PARA REDE PRÓPRIA COM MESMO CNPJ', '202609', true),
    ('5065', 'TIPO DE ATIVIDADE ECONÔMICA DO CNPJ NÃO É APTO PARA INTERNAÇÃO', '202609', true),
    ('3169', 'ASSINATURA DO BENEFICIÁRIO TITULAR/RESPONSÁVEL INEXISTENTE/DIVERGENTE', '202609', true),
    ('3170', 'ASSINATURA/CARIMBO DO PROFISSIONAL SOLICITANTE INEXISTENTE', '202609', true),
    ('3171', 'ATENDIMENTO DENTRO DA CARÊNCIA DO BENEFICIÁRIO', '202609', true),
    ('3172', 'AUSÊNCIA DE RADIOGRAFIA PERIAPICAL DO TRATAMENTO ENDODÔNTICO CONCLUÍDO', '202609', true),
    ('3173', 'BENEFICIÁRIO EM CUMPRIMENTO DE COBERTURA PARCIAL TEMPORÁRIA (DLP PREEXISTENTE) PARA O PROCEDIMENTO/ITEM ASSISTENCIAL SOLICITADO', '202609', true),
    ('3174', 'BENEFICIÁRIO EM TRATAMENTO COM O MESMO PROFISSIONAL', '202609', true),
    ('3175', 'BENEFICIÁRIO EM TRATAMENTO COM OUTRO PROFISSIONAL', '202609', true),
    ('3176', 'BENEFICIÁRIO NÃO SE ENCONTRA NO LOCAL DO ATENDIMENTO', '202609', true),
    ('3177', 'BENEFICIÁRIO TITULAR SEM DADOS BANCÁRIOS CADASTRADOS', '202609', true),
    ('3178', 'CANCELAMENTO DO PROCEDIMENTO POR SOLICITAÇÃO DO BENEFICIÁRIO', '202609', true),
    ('3179', 'CANCELAMENTO DO PROCEDIMENTO POR SOLICITAÇÃO DO PRESTADOR', '202609', true),
    ('3180', 'CARÁTER DE ATENDIMENTO INVÁLIDO', '202609', true),
    ('3181', 'COBRANÇA DE ITEM ASSISTENCIAL PARA ATENDIMENTO QUE GEROU UMA INTERNAÇÃO', '202609', true),
    ('3182', 'COBRANÇA DE HONORÁRIO EM LOCAL DE ATENDIMENTO INVÁLIDO', '202609', true),
    ('3183', 'COBRANÇA DE ITEM ASSISTENCIAL COM PERMANÊNCIA MENOR QUE O PERÍODO ESTIPULADO', '202609', true),
    ('3184', 'COBRANÇA DE ITEM ASSISTENCIAL COM VALOR ACIMA DO PERMITIDO PARA O PROCEDIMENTO REALIZADO', '202609', true),
    ('3185', 'COBRANÇA DE ITEM ASSISTENCIAL DE USO OBRIGATÓRIO NO LOCAL DE ATENDIMENTO', '202609', true),
    ('3186', 'COBRANCA DE ITEM ASSISTENCIAL EM AMBIENTE INCOMPATÍVEL COM O USO DE EQUIPAMENTOS', '202609', true),
    ('3187', 'COBRANÇA DE ITEM ASSISTENCIAL EM BENEFICIÁRIO INTERNADO NA UTI/CTI', '202609', true),
    ('3188', 'COBRANÇA DE ITEM ASSISTENCIAL EM PERMANÊNCIA HOSPITALAR NÃO AUTORIZADA', '202609', true),
    ('3189', 'COBRANÇA DE ITEM ASSISTENCIAL EM QUANTIDADE INCOMPATÍVEL COM A PERMANÊNCIA HOSPITALAR', '202609', true),
    ('3190', 'COBRANÇA DE ITEM ASSISTENCIAL EM QUANTIDADE INCOMPATÍVEL COM O PROCEDIMENTO', '202609', true),
    ('3191', 'COBRANÇA DE ITEM ASSISTENCIAL EM QUANTIDADE INCORRETA', '202609', true),
    ('3192', 'COBRANÇA DE ITEM ASSISTENCIAL EM TIPO DE DESPESA INVÁLIDA', '202609', true),
    ('3193', 'COBRANÇA DE ITEM ASSISTENCIAL INCLUSO NO PROCEDIMENTO REALIZADO', '202609', true),
    ('3194', 'COBRANÇA DE ITEM ASSISTENCIAL INCOMPATÍVEL COM DIAGNÓSTICO E/OU EVOLUÇÃO CLÍNICA', '202609', true),
    ('3195', 'COBRANÇA DE ITEM ASSISTENCIAL INCOMPATÍVEL COM O PROCEDIMENTO REALIZADO/USO PREVISTO NO PROCEDIMENTO', '202609', true),
    ('3196', 'COBRANÇA DE ITEM ASSISTENCIAL INCOMPATÍVEL COM O UTILIZADO/PRESCRITO', '202609', true),
    ('3197', 'COBRANÇA DE ITEM ASSISTENCIAL NÃO UTILIZADO', '202609', true),
    ('3198', 'COBRANÇA DE ITEM ASSISTENCIAL PARA BENEFICIARIO COM PÓS-OPERATÓRIO IMEDIATO REALIZADO NA UTI/CTI', '202609', true),
    ('3199', 'COBRANÇA DE ITEM ASSISTENCIAL SEM A PRESENÇA DO ANESTESISTA', '202609', true),
    ('3200', 'COBRANÇA DE ITEM ASSISTENCIAL SEM O REGISTRO DE PERMANÊNCIA COMPATÍVEL', '202609', true),
    ('3201', 'COBRANÇA DE ITEM ASSISTENCIAL SEM REGISTRO NO BOLETIM ANESTÉSICO E DURAÇÃO DE USO', '202609', true),
    ('3202', 'COBRANÇA DE ITEM INCLUSO NO PROCEDIMENTO PRINCIPAL', '202609', true),
    ('3203', 'COBRANÇA DE MAIS DE UM ITEM ASSISTENCIAL, POR CONTA DO NÚMERO DE PROCEDIMENTOS REALIZADOS NO MESMO TEMPO CIRÚRGICO', '202609', true),
    ('3204', 'COBRANÇA DE PROCEDIMENTO EM QUANTIDADE INCOMPATÍVEL COM O PROCEDIMENTO/EVOLUÇÃO CLÍNICA', '202609', true),
    ('3205', 'COBRANÇA DE PROCEDIMENTO NÃO SOLICITADA PELO PROFISSIONAL SOLICITANTE', '202609', true),
    ('3206', 'COBRANÇA DE PROCEDIMENTO/ ITEM ASSISTENCIAL INCOMPATÍVEL COM RELATÓRIO TÉCNICO', '202609', true),
    ('3207', 'COBRANÇA DE PROCEDIMENTO/ITEM ASSISTENCIAL INCLUSO NAS TAXAS', '202609', true),
    ('3208', 'COBRANÇA DE PROCEDIMENTO/ITEM ASSISTENCIAL COM QUANTITATIVO DE USO EM DIVERGÊNCIA/PAGO VALOR CORRIGIDO', '202609', true),
    ('3209', 'COBRANÇA DE PROCEDIMENTO/ITEM ASSISTENCIAL EM DUPLICIDADE', '202609', true),
    ('3210', 'COBRANÇA DE PROCEDIMENTO/ITEM ASSISTENCIAL EM QUANTIDADE ACIMA DA MÁXIMA PERMITIDA/AUTORIZADA', '202609', true),
    ('3211', 'COBRANÇA DE PROCEDIMENTO/ITEM ASSISTENCIAL INCLUSO NO PACOTE NEGOCIADO', '202609', true),
    ('3212', 'COBRANÇA DE PROCEDIMENTO/ITEM ASSISTENCIAL INCOMPATÍVEL COM RELATÓRIO TÉCNICO', '202609', true),
    ('3213', 'COBRANÇA DE PROCEDIMENTO/ITEM ASSISTENCIAL SEM PRESCRIÇÃO MÉDICA', '202609', true),
    ('3214', 'COBRANÇA FORA DO PRAZO ESTIPULADO NO CONTRATO COM O PRESTADOR', '202609', true),
    ('3215', 'COBRANÇA INDEVIDA DE ITEM ASSISTENCIAL', '202609', true),
    ('3216', 'COBRANÇA INDEVIDA DE ITEM ASSISTENCIAL PARA ADMINISTRAÇÃO DE MEDICAMENTOS', '202609', true),
    ('3217', 'COBRANÇA/SOLICITAÇÃO DE PROCEDIMENTO/ITEM ASSISTENCIAL SEM JUSTIFICATIVA PARA REALIZAÇÃO OU COM JUSTIFICATIVA INSUFICIENTE', '202609', true),
    ('3218', 'CÓDIGO DO PROCEDIMENTO NO DOCUMENTO ENVIADO NÃO IDENTIFICADO PARA A AUTORIZAÇÃO/FATURAMENTO/GLOSA', '202609', true),
    ('3219', 'CÓDIGO DO PROCEDIMENTO/ITEM ASSISTENCIAL PREENCHIDO INCORRETAMENTE', '202609', true),
    ('3220', 'COMPROVANTE DE DESEMBOLSO AUSENTE', '202609', true),
    ('3221', 'COMPROVANTE DE DESEMBOLSO IRREGULAR', '202609', true),
    ('3222', 'DADOS DO PROFISSIONAL SOLICITANTE DIVERGENTES', '202609', true),
    ('3223', 'DATA DE ATENDIMENTO POSTERIOR À DATA DE ENVIO DO LOTE', '202609', true),
    ('3224', 'DATA DE INÍCIO DA INTERNAÇÃO ANTERIOR À DATA DE EMISSÃO DA GUIA', '202609', true),
    ('3225', 'DATA DE INÍCIO DA INTERNAÇÃO É POSTERIOR À DATA DE REALIZAÇÃO DO PROCEDIMENTO', '202609', true),
    ('3226', 'DATA DO ATENDIMENTO NÃO INFORMADA', '202609', true),
    ('3227', 'DATA PREENCHIDA NA GUIA DIVERGENTE DA DATA DE REALIZAÇÃO DO PROCEDIMENTO', '202609', true),
    ('3228', 'DATA PREENCHIDA NA GUIA DIVERGENTE DA DATA REGISTRADA NO EXAME', '202609', true),
    ('3229', 'DESCRIÇÃO DO PROCEDIMENTO/ITEM ASSISTENCIAL NÃO INFORMADA', '202609', true),
    ('3230', 'DOCUMENTAÇÃO INCOMPLETA, ILEGÍVEL, INCORRETA OU AUSENTE', '202609', true),
    ('3231', 'DOCUMENTAÇÃO RADIOGRÁFICA INCOMPLETA', '202609', true),
    ('3232', 'DUPLICIDADE DE CONTA DEVIDO A PERÍODO JÁ APRESENTADO EM OUTRA PARCIAL', '202609', true),
    ('3233', 'ESPECIALIDADE DO PRESTADOR VERIFICADA PELO CBO NÃO ESTÁ AUTORIZADA A EXECUTAR O PROCEDIMENTO', '202609', true),
    ('3234', 'EVENTO GLOSADO POR AUDITORIA', '202609', true),
    ('3235', 'EXAME COMPLEMENTAR NÃO ENVIADO', '202609', true),
    ('3236', 'EXAMES DEVEM SER SOLICITADOS EM RECEITUÁRIOS PRÓPRIO DO CD', '202609', true),
    ('3237', 'FAVOR VERIFICAR O CÓDIGO CORRETO PARA A DOCUMENTAÇÃO SOLICITADA E AS CONDIÇÕES DE REPASSE', '202609', true),
    ('3238', 'FORMULÁRIO DE REEMBOLSO AUSENTE', '202609', true),
    ('3239', 'FORMULÁRIO DE REEMBOLSO INCOMPLETO', '202609', true),
    ('3240', 'FORMULÁRIO DE REEMBOLSO IRREGULAR', '202609', true),
    ('3241', 'GRAU DE PARTICIPAÇÃO INFORMADO INCOMPATÍVEL COM O PROCEDIMENTO COBRADO', '202609', true),
    ('3242', 'GUIA NÃO PERTENCE AO PRESTADOR QUE ESTÁ REALIZANDO O ENVIO DO RECURSO DE GLOSA', '202609', true),
    ('3243', 'IDENTIFICAÇÃO DO BENEFICIÁRIO INCOMPLETA/INVÁLIDA', '202609', true),
    ('3244', 'IMAGEM NÃO SUGERE INDICAÇÃO PARA RESTAURAÇÃO DAS FACES SOLICITADAS', '202609', true),
    ('3245', 'IMAGEM RADIOGRÁFICA RECORTADA SEM POSSIBILIDADE DE IDENTIFICAÇÃO DO DENTE SOLICITADO', '202609', true),
    ('3246', 'IMAGEM SUGERE SULCO PIGMENTADO E/OU MANCHA BRANCA', '202609', true),
    ('3247', 'INFORMAR AS DATAS PARA O TRATAMENTO SERIADO POR DATA DE REALIZAÇÃO', '202609', true),
    ('3248', 'INTERNAÇÃO JÁ CONCLUÍDA, PRORROGAÇÃO NÃO PERMITIDA', '202609', true),
    ('3249', 'INTERNAÇÃO JÁ CONCLUÍDA, REALIZAÇÃO DO ATENDIMENTO NÃO PERMITIDA', '202609', true),
    ('3250', 'INTERNAÇÃO NÃO ABERTA, NÃO É PERMITIDO CONCLUÍ-LA', '202609', true),
    ('3251', 'ITEM ASSISTENCIAL EM DESACORDO COM OS CRITÉRIOS TÉCNICOS ADOTADOS PELA OPERADORA', '202609', true),
    ('3252', 'ITEM ASSISTENCIAL INCOMPATÍVEL E/OU SEM COBERTURA PARA O TIPO DE ATENDIMENTO', '202609', true),
    ('3253', 'ITEM ASSISTENCIAL INVÁLIDO', '202609', true),
    ('3254', 'ITEM ASSISTENCIAL PAGO A FORNECEDOR TERCEIRIZADO', '202609', true),
    ('3255', 'ITEM ASSISTENCIAL SEM NOTA FISCAL DO FORNECEDOR', '202609', true),
    ('3256', 'ITEM CONTRATADO EM OUTRO MODELO DE REMUNERAÇÃO', '202609', true),
    ('3257', 'ITEM NÃO JUSTIFICADO PARA O CENTRO DE CONSUMO INFORMADO', '202609', true),
    ('3258', 'LOCAL DE ATENDIMENTO INVÁLIDO', '202609', true),
    ('3259', 'LOTE NÃO PERTENCE AO PRESTADOR QUE ESTÁ REALIZANDO O ENVIO DO RECURSO DE GLOSA', '202609', true),
    ('3260', 'NÃO É PERMITIDO ACRÉSCIMO NO ITEM ASSISTENCIAL PARA O ITEM COBRADO', '202609', true),
    ('3261', 'NECESSÁRIO ENVIO DE FOTOGRAFIA SOBRE O TRATAMENTO SOLICITADO', '202609', true),
    ('3262', 'NECESSÁRIO ENVIO DE ETIQUETAS DO ENXERTO REALIZADO', '202609', true),
    ('3263', 'NECESSÁRIO ENVIO DE ETIQUETAS DO IMPLANTE INSTALADO', '202609', true),
    ('3264', 'NECESSÁRIO ENVIO DE NOVA RADIOGRAFIA FINAL', '202609', true),
    ('3265', 'NECESSITA RELATÓRIO DE AUDITORIA', '202609', true),
    ('3266', 'NOME DO BENEFICIÁRIO DIVERGENTE DA SOLICITAÇÃO DO PROCEDIMENTO', '202609', true),
    ('3267', 'NOME E CONSELHO DE REGISTRO DO PRESTADOR SÃO DIVERGENTES ENTRE SI', '202609', true),
    ('3268', 'NÚMERO DE LOTE JÁ INFORMADO ANTERIORMENTE', '202609', true),
    ('3269', 'NÚMERO DO CONSELHO/UF DO PROFISSIONAL INATIVO, NÃO INFORMADO OU INVÁLIDO', '202609', true),
    ('3270', 'NÚMERO DO LOTE INFORMADO NÃO LOCALIZADO', '202609', true),
    ('3271', 'O CÓDIGO AUTORIZADO ESTÁ INCOMPATÍVEL COM A PRESCRIÇÃO', '202609', true),
    ('3272', 'O CRM INFORMADO CONSTA INVÁLIDO OU INATIVO JUNTO AO CONSELHO REGIONAL DE MEDICINA DO SEU ESTADO', '202609', true),
    ('3273', 'O ESTABELECIMENTO DE SAÚDE OU PROFISSIONAL PARA O QUAL FOI SOLICITADA A INFORMAÇÃO SOBRE PARTOS NÃO POSSUÍA VÍNCULO COM A OPERADORA NO PERÍODO A QUE SE REFERE A INFORMAÇÃO', '202609', true),
    ('3274', 'PAGAMENTO DA EQUIPE CONFORME RELATÓRIO DO PROFISSIONAL SOLICITANTE', '202609', true),
    ('3275', 'PRAZO PRESCRITO PARA SOLICITAÇÃO DE REEMBOLSO', '202609', true),
    ('3276', 'PRESTADOR EXECUTANTE NÃO CONFERE COM O PRESTADOR SOLICITANTE DA SENHA AUTORIZADA', '202609', true),
    ('3277', 'PRESTADOR FORA DA ABRANGÊNCIA GEOGRÁFICA DO PLANO DO BENEFICIÁRIO', '202609', true),
    ('3278', 'PRESTADOR NÃO ESTAVA ATIVO NA DATA DE ATENDIMENTO/SOLICITAÇÃO', '202609', true),
    ('3279', 'PRESTADOR NÃO HABILITADO/CONTRATADO PARA REALIZAR O PROCEDIMENTO', '202609', true),
    ('3280', 'PROCEDIMENTO/ITEM ASSISTENCIAL INCOMPATÍVEL COM O LOCAL DE ATENDIMENTO', '202609', true),
    ('3281', 'PROCEDIMENTO COBRADO NÃO CORRESPONDE À PERÍCIA', '202609', true),
    ('3282', 'PROCEDIMENTO COBRADO NÃO CORRESPONDE AO EXECUTADO', '202609', true),
    ('3283', 'PROCEDIMENTO NÃO AUTORIZADO POR NÃO CONSTAR NO ROL DE PROCEDIMENTOS E EVENTOS EM SAÚDE DA ANS', '202609', true),
    ('3284', 'PROCEDIMENTO NÃO AUTORIZADO, POIS O DENTE ESTÁ AUSENTE', '202609', true),
    ('3285', 'PROCEDIMENTO NECESSITA DISCRIMINAÇÃO DE EQUIPE PROFISSIONAL NA GUIA', '202609', true),
    ('3286', 'PROCEDIMENTO SOLICITADO COM INCOERÊNCIA TÉCNICA EM RELAÇÃO A UM SERVIÇO JÁ AUTORIZADO PARA O MESMO PRESTADOR', '202609', true),
    ('3287', 'PROCEDIMENTO/ITEM ASSISTENCIAL NÃO POSSUI COBERTURA PELO PLANO DO BENEFICIÁRIO', '202609', true),
    ('3288', 'PROCEDIMENTO NÃO ATENDE A DIRETRIZ DE UTILIZAÇÃO (DUT) DO ROL DE PROCEDIMENTOS E EVENTOS EM SAÚDE DA ANS', '202609', true),
    ('3289', 'PROCEDIMENTO/ITEM ASSISTENCIAL SOLICITADO JÁ AUTORIZADO', '202609', true),
    ('3290', 'PROCEDIMENTOS DEVEM SER SOLICITADOS EM RECEITUÁRIO/GUIA EMITIDO PELO PRÓPRIO PRESTADOR SOLICITANTE', '202609', true),
    ('3291', 'PROTOCOLO NÃO LOCALIZADO', '202609', true),
    ('3292', 'QUANTIDADE SOLICITADA DE PROCEDIMENTO/ITEM ASSISTENCIAL ACIMA DA AUTORIZADA', '202609', true),
    ('3293', 'QUANTIDADE SOLICITADA DE PROCEDIMENTO/ITEM ASSISTENCIAL ACIMA DA COBERTA', '202609', true),
    ('3294', 'RADIOGRAFIA INDICA FALHA NA INSTALAÇÃO DO IMPLANTE', '202609', true),
    ('3295', 'RADIOGRAFIA INDICA FALHA NA OSSEOINTEGRAÇÃO DO IMPLANTE', '202609', true),
    ('3296', 'RADIOGRAFIA INDICA PRESENÇA DE INSTRUMENTO FRATURADO NO CONDUTO', '202609', true),
    ('3297', 'RADIOGRAFIA INDICA PRÓTESE INSTALADA EM DENTE COM ENDODONTIA INSATISFATÓRIA', '202609', true),
    ('3298', 'RADIOGRAFIA INDICA PRÓTESE INSTALADA EM DENTE COM NÚCLEO/PINO INSATISFATÓRIO', '202609', true),
    ('3299', 'RADIOGRAFIA INDICA PRÓTESE INSTALADA EM IMPLANTE INSATISFATÓRIO', '202609', true),
    ('3300', 'RADIOGRAFIA SUGERE INSTRUMENTO NO INTERIOR DO CONDUTO, COM POSSIBILIDADE DE DESFECHO FAVORÁVEL COM RETRATAMENTO', '202609', true),
    ('3301', 'RADIOGRAFIA SUGERE PERFURAÇÃO, COM POSSIBILIDADE DE DESFECHO FAVORÁVEL COM RETRATAMENTO', '202609', true),
    ('3302', 'RADIOGRAFIA SUGERE REMANESCENTE RADICULAR CURTO', '202609', true),
    ('3303', 'REALIZAÇÃO DE PROCEDIMENTO COM FINALIDADE ESTÉTICA', '202609', true),
    ('3304', 'REAVALIAR O PLANO DE TRATAMENTO OBSERVANDO CRITÉRIOS DE INDICAÇÃO, OPORTUNIDADE E/OU VIABILIDADE', '202609', true),
    ('3305', 'RECIBO FORA DO PADRÃO DETERMINADO PELA RECEITA FEDERAL', '202609', true),
    ('3306', 'SENHA OU GUIA DE AUTORIZAÇÃO INFORMADA INVÁLIDA', '202609', true),
    ('3307', 'SOLICITAÇÃO DE PROCEDIMENTO SEM INFORMAÇÃO DO LOCAL (REGIÃO/DENTE)', '202609', true),
    ('3308', 'SOLICITAÇÃO/ATENDIMENTO ANTERIOR À INCLUSÃO DO BENEFICIÁRIO NO PLANO', '202609', true),
    ('3309', 'URGÊNCIA/EMERGÊNCIA NÃO APLICÁVEL', '202609', true),
    ('3310', 'VALOR DA NOTA FISCAL DIVERGENTE', '202609', true),
    ('3311', 'VALOR DO PROCEDIMENTO/ITEM ASSISTENCIAL INFORMADO INVÁLIDO', '202609', true),
    ('3312', 'VALOR LIBERADO CONFORME FRACIONAMENTO', '202609', true)
ON CONFLICT ("Code") DO NOTHING;

ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ReturnedAt" date;
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_Returned_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Returned_ck" CHECK (("ReturnedAt" IS NULL) OR ("Status" = ANY (ARRAY['paid'::text, 'denied'::text])));

ALTER TABLE "Denials" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "Denials" ADD COLUMN IF NOT EXISTS "Amount" numeric(10,2) NOT NULL;
ALTER TABLE "Denials" ADD COLUMN IF NOT EXISTS "Note" text;
ALTER TABLE "Denials" ADD COLUMN IF NOT EXISTS "AppealStatus" text DEFAULT 'none' NOT NULL;
ALTER TABLE "Denials" ADD COLUMN IF NOT EXISTS "AppealSentAt" date;
ALTER TABLE "Denials" ADD COLUMN IF NOT EXISTS "RecoveredAmount" numeric(10,2);
ALTER TABLE "Denials" ADD COLUMN IF NOT EXISTS "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL;
ALTER TABLE "Denials" DROP CONSTRAINT IF EXISTS "Denials_GuideId_fkey";
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Denials_ProviderId_fkey') THEN
    ALTER TABLE "Denials" ADD CONSTRAINT "Denials_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Denials_Guide_fk') THEN
    ALTER TABLE "Denials" ADD CONSTRAINT "Denials_Guide_fk" FOREIGN KEY ("GuideId", "ProviderId") REFERENCES "TissGuides"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Denials_ReasonCode_fkey') THEN
    ALTER TABLE "Denials" ADD CONSTRAINT "Denials_ReasonCode_fkey" FOREIGN KEY ("ReasonCode") REFERENCES "DenialReasons"("Code") ON DELETE RESTRICT;
  END IF;
END $$;
ALTER TABLE "Denials" DROP CONSTRAINT IF EXISTS "Denials_Amount_ck";
ALTER TABLE "Denials" ADD CONSTRAINT "Denials_Amount_ck" CHECK (("Amount" > 0));
ALTER TABLE "Denials" DROP CONSTRAINT IF EXISTS "Denials_Note_ck";
ALTER TABLE "Denials" ADD CONSTRAINT "Denials_Note_ck" CHECK ((("Note" IS NULL) OR (char_length("Note") BETWEEN 1 AND 200)));
ALTER TABLE "Denials" DROP CONSTRAINT IF EXISTS "Denials_AppealStatus_ck";
ALTER TABLE "Denials" ADD CONSTRAINT "Denials_AppealStatus_ck" CHECK (("AppealStatus" = ANY (ARRAY['none'::text, 'sent'::text, 'recovered'::text, 'kept'::text])));
ALTER TABLE "Denials" DROP CONSTRAINT IF EXISTS "Denials_Appeal_ck";
ALTER TABLE "Denials" ADD CONSTRAINT "Denials_Appeal_ck" CHECK (
	(("AppealStatus" = 'none') AND ("AppealSentAt" IS NULL) AND ("RecoveredAmount" IS NULL) AND ("ResolvedAt" IS NULL))
	OR (("AppealStatus" = 'sent') AND ("AppealSentAt" IS NOT NULL) AND ("RecoveredAmount" IS NULL) AND ("ResolvedAt" IS NULL))
	OR (("AppealStatus" = 'kept') AND ("AppealSentAt" IS NOT NULL) AND ("RecoveredAmount" IS NULL) AND ("ResolvedAt" IS NOT NULL))
	OR (("AppealStatus" = 'recovered') AND ("AppealSentAt" IS NOT NULL) AND ("RecoveredAmount" IS NOT NULL) AND ("RecoveredAmount" > 0) AND ("RecoveredAmount" <= "Amount") AND ("ResolvedAt" IS NOT NULL)));
CREATE INDEX IF NOT EXISTS "Denials_ProviderId_idx" ON "Denials" ("ProviderId");
CREATE INDEX IF NOT EXISTS "Denials_GuideId_idx" ON "Denials" ("GuideId");

-- Audit actions guide_return_registered and denial_appeal_changed (ids and codes only, never notes or amounts). The guard looks for the new action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%denial_appeal_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text, 'authorization_changed'::text, 'insurer_rules_changed'::text, 'guide_warning_dismissed'::text, 'guide_return_registered'::text, 'denial_appeal_changed'::text]))));
  END IF;
END $$;


-- ===================================================================================================== end F-22

-- =====================================================================================================
-- F-47a: speech markers (design/migrations/2026-12-04-speech-markers.sql, same statements).
-- =====================================================================================================


DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM information_schema.columns
              WHERE table_schema = 'public' AND table_name = 'SpeechMarkers' AND column_name = 'SessionId')
     AND EXISTS (SELECT 1 FROM "SpeechMarkers") THEN
    RAISE EXCEPTION 'SpeechMarkers has rows that cannot be given a provider, patient and note; clear them first';
  END IF;
END $$;

ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_SessionId_fkey";
DROP INDEX IF EXISTS "SpeechMarkers_SessionId_idx";
ALTER TABLE "SpeechMarkers" DROP COLUMN IF EXISTS "SessionId";
ALTER TABLE "SpeechMarkers" DROP COLUMN IF EXISTS "PatientBaseline";
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "PatientId" uuid NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "NoteId" uuid NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "RecordingSource" text NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "Place" text NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "Attribution" text NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "PauseThresholdSeconds" integer NOT NULL;
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_ProviderId_fkey') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_Patient_fk') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_Note_fk') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Note_fk" FOREIGN KEY ("NoteId", "ProviderId") REFERENCES "Notes"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_NoteId_Kind_key') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_NoteId_Kind_key" UNIQUE ("NoteId", "Kind");
  END IF;
END $$;
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_RecordingSource_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_RecordingSource_ck" CHECK (("RecordingSource" = ANY (ARRAY['in_person'::text, 'online_capture'::text, 'online_speaker'::text, 'room'::text])));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Place_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Place_ck" CHECK ((("Place" = 'in_person') AND ("RecordingSource" = 'in_person'))
	OR (("Place" = 'online') AND ("RecordingSource" <> 'in_person')));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Attribution_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Attribution_ck" CHECK (("Attribution" = ANY (ARRAY['channels'::text, 'diarization'::text, 'none'::text])));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Kind_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Kind_ck" CHECK (("Kind" = ANY (ARRAY['patient_speech_share'::text, 'long_pause_count'::text, 'long_pause_seconds'::text, 'speech_rate_wpm'::text, 'speech_rate_variation'::text])));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Value_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Value_ck" CHECK (("Value" >= 0) AND (("Kind" <> 'patient_speech_share') OR ("Value" <= 1)));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_PauseThresholdSeconds_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_PauseThresholdSeconds_ck" CHECK (("PauseThresholdSeconds" BETWEEN 3 AND 30));
CREATE INDEX IF NOT EXISTS "SpeechMarkers_Baseline_idx" ON "SpeechMarkers" ("ProviderId", "PatientId", "Place", "Kind", "MeasuredAt");

ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "SpeechPauseSeconds" integer DEFAULT 8 NOT NULL;
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_SpeechPauseSeconds_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_SpeechPauseSeconds_ck" CHECK (("SpeechPauseSeconds" BETWEEN 3 AND 30));

-- Audit action speech_settings_changed (ids and the threshold only). The guard looks for the new action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%speech_settings_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries" ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text, 'authorization_changed'::text, 'insurer_rules_changed'::text, 'guide_warning_dismissed'::text, 'guide_return_registered'::text, 'denial_appeal_changed'::text,
        'speech_settings_changed'::text]))));
  END IF;
END $$;


-- ===================================================================================================== end F-47a

-- =====================================================================================================
-- S-2: PHI read logging and appointment history (design/migrations/2026-12-06-phi-read-logging.sql, same statements).
-- =====================================================================================================

ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "PatientId" uuid;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "Resource" text DEFAULT 'record' NOT NULL;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "ResourceId" uuid;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "WindowStart" timestamp with time zone DEFAULT now() NOT NULL;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "Count" integer DEFAULT 1 NOT NULL;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "LastAt" timestamp with time zone DEFAULT now() NOT NULL;
ALTER TABLE "AccessLogs" DROP CONSTRAINT IF EXISTS "AccessLogs_Count_ck";
ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Count_ck" CHECK (("Count" >= 1));
ALTER TABLE "AccessLogs" DROP CONSTRAINT IF EXISTS "AccessLogs_Resource_ck";
ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Resource_ck" CHECK (("Resource" = ANY (ARRAY['record'::text, 'note'::text, 'transcript'::text, 'marks'::text, 'document'::text, 'external_document'::text, 'facts'::text, 'intake'::text, 'scales'::text, 'analysis'::text, 'quotes'::text, 'speech_markers'::text, 'timeline'::text, 'attendance'::text, 'plans'::text, 'authorizations'::text, 'guide'::text, 'consent'::text, 'dossier'::text, 'excerpt'::text, 'integrity'::text, 'share'::text, 'export'::text])));
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'AccessLogs_Patient_fk') THEN
    ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
END $$;
CREATE UNIQUE INDEX IF NOT EXISTS "AccessLogs_Window_key"
    ON "AccessLogs" ("ProviderId", "ActorType", "Actor", "PatientId", "Resource", "ResourceId", "WindowStart") NULLS NOT DISTINCT;
CREATE INDEX IF NOT EXISTS "AccessLogs_ProviderId_PatientId_LastAt_idx" ON "AccessLogs" ("ProviderId", "PatientId", "LastAt");

CREATE TABLE IF NOT EXISTS "AppointmentHistory" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"AppointmentId" uuid,
	"SeriesId" uuid,
	"ActorType" text NOT NULL,
	"Action" text NOT NULL,
	"FromStartsAt" timestamp with time zone,
	"ToStartsAt" timestamp with time zone,
	"FromStatus" text,
	"ToStatus" text,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "AppointmentHistory_ActorType_ck" CHECK (("ActorType" = ANY (ARRAY['provider'::text, 'patient'::text, 'system'::text]))),
	CONSTRAINT "AppointmentHistory_Action_ck" CHECK (("Action" = ANY (ARRAY['created'::text, 'rescheduled'::text, 'cancelled'::text, 'attended'::text, 'no_show'::text, 'confirmed'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'block_cancelled'::text, 'status_changed'::text]))),
	CONSTRAINT "AppointmentHistory_FromStatus_ck" CHECK ((("FromStatus" IS NULL) OR ("FromStatus" = ANY (ARRAY['scheduled'::text, 'confirmed'::text, 'attended'::text, 'cancelled'::text, 'no_show'::text])))),
	CONSTRAINT "AppointmentHistory_ToStatus_ck" CHECK ((("ToStatus" IS NULL) OR ("ToStatus" = ANY (ARRAY['scheduled'::text, 'confirmed'::text, 'attended'::text, 'cancelled'::text, 'no_show'::text])))),
	CONSTRAINT "AppointmentHistory_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "AppointmentHistory_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS "AppointmentHistory_ProviderId_AppointmentId_At_idx" ON "AppointmentHistory" ("ProviderId", "AppointmentId", "At");
CREATE INDEX IF NOT EXISTS "AppointmentHistory_ProviderId_PatientId_At_idx" ON "AppointmentHistory" ("ProviderId", "PatientId", "At");


-- ===================================================================================================== end S-2


-- ===================================================================================================== MOM licence (2026-12-12)
-- MOM-D and MOM-A become unavailable (user, 2026-12-12): Anamnys uses only instruments whose licence allows free
-- commercial use. Guilford Press and mindovermood.com forbid reproduction on a site or platform and any commercial
-- use of the A Mente Vencendo o Humor inventories (already recorded in SourceRef since 2026-10-18). Enabled false and
-- LicenseMode 'vedado_digital' put both in the unavailable regime (no opt-in path); applications already recorded
-- stay visible and removable. Idempotent. Chapter 21.
UPDATE "Instruments"
SET "Enabled" = false,
    "LicenseMode" = 'vedado_digital',
    "StatusExplanation" = 'Os inventários de A Mente Vencendo o Humor estão na lista de instrumentos não privativos do SATEPSI, mas a Guilford Press e o site oficial vedam o uso em plataformas e o uso comercial. Como o Anamnys é um serviço pago, ele não registra novos escores destes inventários. Os registros que você já fez continuam visíveis no prontuário e podem ser removidos. Você pode seguir aplicando o inventário pelo livro (Artmed, 2ª ed.) e anotar o resultado na nota da sessão.'
WHERE "Code" IN ('MOM-D', 'MOM-A')
  AND ("Enabled" OR "LicenseMode" <> 'vedado_digital');
-- ===================================================================================================== end MOM licence


-- =====================================================================================================
-- F-65: safety plan (design/migrations/2026-12-12-safety-plan.sql, same statements).
-- =====================================================================================================

CREATE TABLE IF NOT EXISTS "SafetyPlans" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"Version" integer NOT NULL,
	"Status" text DEFAULT 'draft' NOT NULL,
	"WarningSigns" text DEFAULT '' NOT NULL,
	"CopingStrategies" text DEFAULT '' NOT NULL,
	"Contacts" jsonb DEFAULT '[]'::jsonb NOT NULL,
	"MeansRestriction" text DEFAULT '' NOT NULL,
	"ReviewOn" date,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"SignedAt" timestamp with time zone,
	"SignedByName" text,
	"SignedByCrp" text,
	"SupersededAt" timestamp with time zone,
	CONSTRAINT "SafetyPlans_Status_ck" CHECK (("Status" = ANY (ARRAY['draft'::text, 'signed'::text, 'superseded'::text]))),
	CONSTRAINT "SafetyPlans_Version_ck" CHECK (("Version" >= 1)),
	CONSTRAINT "SafetyPlans_PatientId_Version_key" UNIQUE ("PatientId", "Version"),
	CONSTRAINT "SafetyPlans_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "SafetyPlans_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE
);
CREATE UNIQUE INDEX IF NOT EXISTS "SafetyPlans_OneDraft_key" ON "SafetyPlans" ("PatientId") WHERE ("Status" = 'draft');
CREATE UNIQUE INDEX IF NOT EXISTS "SafetyPlans_OneSigned_key" ON "SafetyPlans" ("PatientId") WHERE ("Status" = 'signed');

ALTER TABLE "AccessLogs" DROP CONSTRAINT IF EXISTS "AccessLogs_Resource_ck";
ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Resource_ck" CHECK (("Resource" = ANY (ARRAY['record'::text, 'note'::text, 'transcript'::text, 'marks'::text, 'document'::text, 'external_document'::text, 'facts'::text, 'intake'::text, 'scales'::text, 'analysis'::text, 'quotes'::text, 'speech_markers'::text, 'timeline'::text, 'attendance'::text, 'plans'::text, 'authorizations'::text, 'guide'::text, 'consent'::text, 'dossier'::text, 'excerpt'::text, 'integrity'::text, 'share'::text, 'export'::text, 'safety_plan'::text])));


-- ===================================================================================================== end F-65


-- =====================================================================================================
-- F-50: plans and entitlements (design/migrations/2026-12-13-plan-entitlements.sql, same statements).
-- =====================================================================================================

INSERT INTO "Plans" ("Code", "Name", "Version", "Active")
VALUES ('essencial', 'Essencial', 1, true), ('profissional', 'Profissional', 1, true), ('completo', 'Completo', 1, true)
ON CONFLICT ("Code", "Version") DO NOTHING;

ALTER TABLE "PlanFeatures" DROP CONSTRAINT IF EXISTS "PlanFeatures_FeatureKey_ck";
ALTER TABLE "PlanFeatures" ADD CONSTRAINT "PlanFeatures_FeatureKey_ck" CHECK (("FeatureKey" = ANY (ARRAY['external_documents'::text, 'scales'::text, 'longitudinal'::text, 'sharing'::text, 'own_room'::text, 'tiss'::text])));

INSERT INTO "PlanFeatures" ("PlanId", "FeatureKey")
SELECT p."Id", f."FeatureKey"
  FROM "Plans" p
  JOIN (VALUES
	('profissional', 'external_documents'), ('profissional', 'scales'), ('profissional', 'longitudinal'), ('profissional', 'sharing'),
	('completo', 'external_documents'), ('completo', 'scales'), ('completo', 'longitudinal'), ('completo', 'sharing'),
	('completo', 'own_room'), ('completo', 'tiss')
  ) AS f ("Code", "FeatureKey") ON f."Code" = p."Code"
 WHERE p."Version" = 1
ON CONFLICT ("PlanId", "FeatureKey") DO NOTHING;

CREATE TABLE IF NOT EXISTS "TrialClaims" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"CouncilType" text NOT NULL,
	"CouncilNumber" text NOT NULL,
	"CouncilState" text NOT NULL,
	"ProviderId" uuid NOT NULL,
	"ClaimedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "TrialClaims_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT
);
CREATE UNIQUE INDEX IF NOT EXISTS "TrialClaims_Council_key" ON "TrialClaims" ("CouncilType", "CouncilNumber", "CouncilState");


-- ===================================================================================================== end F-50


-- =====================================================================================================
-- F-72: minimal session finance (design/migrations/2026-12-15-session-finance.sql, same statements).
-- =====================================================================================================

ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "DefaultSessionPriceCents" integer;
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_DefaultSessionPrice_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_DefaultSessionPrice_ck" CHECK ((("DefaultSessionPriceCents" IS NULL) OR ("DefaultSessionPriceCents" >= 0)));

ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "SessionPriceCents" integer;
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_SessionPrice_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_SessionPrice_ck" CHECK ((("SessionPriceCents" IS NULL) OR ("SessionPriceCents" >= 0)));

ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "BillingType" text;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "PaymentStatus" text;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "PaidOn" date;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "PaymentMethod" text;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "ChargeNoShow" boolean DEFAULT false NOT NULL;

ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_BillingType_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_BillingType_ck" CHECK ((("BillingType" IS NULL) OR ("BillingType" = ANY (ARRAY['particular'::text, 'convenio'::text]))));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_PaymentStatus_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_PaymentStatus_ck" CHECK ((("PaymentStatus" IS NULL) OR ("PaymentStatus" = ANY (ARRAY['pending'::text, 'paid'::text, 'exempt'::text]))));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_PaymentMethod_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_PaymentMethod_ck" CHECK ((("PaymentMethod" IS NULL) OR ("PaymentMethod" = ANY (ARRAY['pix'::text, 'cash'::text, 'card'::text, 'transfer'::text]))));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_ConvenioPayment_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_ConvenioPayment_ck" CHECK ((("BillingType" IS DISTINCT FROM 'convenio'::text) OR ("PaymentStatus" IS NULL)));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_Paid_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Paid_ck" CHECK ((("PaidOn" IS NOT NULL) = COALESCE(("PaymentStatus" = 'paid'::text), false)) AND (("PaymentMethod" IS NOT NULL) = COALESCE(("PaymentStatus" = 'paid'::text), false)));

ALTER TABLE "AppointmentHistory" DROP CONSTRAINT IF EXISTS "AppointmentHistory_Action_ck";
ALTER TABLE "AppointmentHistory" ADD CONSTRAINT "AppointmentHistory_Action_ck" CHECK (("Action" = ANY (ARRAY['created'::text, 'rescheduled'::text, 'cancelled'::text, 'attended'::text, 'no_show'::text, 'confirmed'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'block_cancelled'::text, 'status_changed'::text, 'price_changed'::text, 'payment_changed'::text, 'billing_type_changed'::text])));
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "FromPriceCents" integer;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "ToPriceCents" integer;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "FromPayment" text;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "ToPayment" text;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "Detail" text;


-- ===================================================================================================== end F-72

-- =====================================================================================================
-- F-69: Receita Saude support and payment comprovante (design/migrations/2026-12-17-session-receipts.sql, same statements).
-- =====================================================================================================

ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "Cpf" text;
ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "PayerName" text;
ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "PayerCpf" text;
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_Cpf_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_Cpf_ck" CHECK ((("Cpf" IS NULL) OR ("Cpf" ~ '^[0-9]{11}$'::text)));
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_PayerCpf_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_PayerCpf_ck" CHECK ((("PayerCpf" IS NULL) OR ("PayerCpf" ~ '^[0-9]{11}$'::text)));
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_PayerName_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_PayerName_ck" CHECK ((("PayerName" IS NULL) OR (char_length("PayerName") <= 200)));
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_Payer_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_Payer_ck" CHECK ((("PayerName" IS NULL) = ("PayerCpf" IS NULL)));

ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "ReceiptIssuedOn" date;
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_Receipt_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Receipt_ck" CHECK ((("ReceiptIssuedOn" IS NULL) OR COALESCE((("PaymentStatus" = 'paid'::text) AND ("BillingType" = 'particular'::text)), false)));

ALTER TABLE "AppointmentHistory" DROP CONSTRAINT IF EXISTS "AppointmentHistory_Action_ck";
ALTER TABLE "AppointmentHistory" ADD CONSTRAINT "AppointmentHistory_Action_ck" CHECK (("Action" = ANY (ARRAY['created'::text, 'rescheduled'::text, 'cancelled'::text, 'attended'::text, 'no_show'::text, 'confirmed'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'block_cancelled'::text, 'status_changed'::text, 'price_changed'::text, 'payment_changed'::text, 'billing_type_changed'::text, 'receipt_issued'::text, 'receipt_cleared'::text, 'comprovante_emailed'::text])));



-- ===================================================================================================== end F-69
