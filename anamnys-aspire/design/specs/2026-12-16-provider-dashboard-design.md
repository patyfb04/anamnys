# F-73 Provider dashboard (Painel) — design

Date: 2026-12-16. Backlog item F-73 ("Painel do profissional (página inicial)"). Approved in chat on 2026-12-16 (option A, one endpoint).

The provider opens the app and sees, on one screen, today's schedule and what is pending, without visiting each module.
Read-only: every block links to the screen that already does the work. Replaces the placeholder `apps/provider/src/routes/_app/dashboard.tsx`.

Out of scope: recent-activity feed, charts and productivity metrics, global search, the mockup's "Upload audio" and
"Upload external document" cards (`specs/UI/Dashboard/screen.png` is a layout reference only).

## 1. API

`GET /api/phi/dashboard` in the `/api/phi` group (provider realm). No query parameters. `Cache-Control: no-store` like the
finance routes. Every query filters by the authenticated provider id and skips discarded patients (`DiscardedAt != null`).

Response:

```json
{
  "counts": { "notesToReview": 4, "notesFailed": 1, "receivableCents": 676000 },
  "today": [
    {
      "appointmentId": "…", "patientId": "…", "patientName": "Ana Souza",
      "startsAt": "2026-12-16T12:00:00Z", "endsAt": "2026-12-16T12:50:00Z",
      "status": "scheduled", "modality": "online", "ownRoom": true
    }
  ],
  "pending": {
    "safetyPlans":    { "total": 2, "items": [ { "patientId": "…", "patientName": "…", "reviewOn": "2026-12-01" } ] },
    "authorizations": { "total": 1, "items": [ { "authorizationId": "…", "patientId": "…", "patientName": "…", "status": "alerta", "balance": 1, "validUntil": "2027-01-10" } ] },
    "denials":        { "total": 3, "items": [ { "guideId": "…", "patientId": "…", "patientName": "…", "serviceDate": "2026-11-20", "amount": 180.00 } ] }
  }
}
```

Rules:

- **notesToReview**: the same predicate as the note list's `pending` filter (`NoteList`: pending statuses and
  `StructureStatus != "failed"`).
- **notesFailed**: the same predicate as the note list's `failed` filter.
- **receivableCents**: the same number as `totals.pendingAllCents` of `GET /api/phi/finance` (every pending billable
  particular session, any month; null-price sessions excluded; pre-F-72 sessions with null BillingType excluded). Reuse the
  finance query code, do not re-derive it.
- **today**: appointments whose start falls on today's date in the practice zone (`AvailabilityTime.Provider`), status not
  `cancelled`, ordered by start. `ownRoom` is true only when the provider's plan has `own_room`, the room setting
  "offer own room" is on and the modality is `online`; otherwise false.
- **pending.safetyPlans**: the patient's current signed safety plan (not superseded) whose `ReviewOn` is before today in the
  practice zone — the same rule as `ReviewOverdue` in the safety-plan contracts. Ordered by `ReviewOn` ascending.
- **pending.authorizations**: authorizations whose status (the `AuthorizationRules.Balance` / `AuthorizationRules.Status`
  computation the daily alert job uses) is "alerta" or "encerrada". Ordered "encerrada" first, then by `ValidUntil`.
  Present only when the plan has `tiss`; without it the field is `null`.
- **pending.denials**: guides with at least one denial whose `AppealStatus` is `none` and `ResolvedAt` is null, one item
  per guide, `amount` the sum of those denials. Ordered by `ServiceDate` descending. `null` without `tiss`.
- Each list returns at most 5 items plus `total`. Archived patients are listed (pending work still belongs to the provider).
- **Read logging**: one read per distinct patient present anywhere in the response, resource `"record"`, through the same
  helper the finance routes use. The route declares its read-log metadata (`ReadLogCoverageTests`).
- With `Billing:Enabled` false, every feature counts as allowed (existing entitlement behaviour).

## 2. Screen (`/dashboard`)

1. Greeting "Bom dia / Boa tarde / Boa noite, {{name}}" by the practice-zone hour (05–12, 12–18, otherwise), and today's
   date written out ("quarta-feira, 16 de dezembro").
2. Three counter cards (pastel, as in the mockup), each a link:
   - "Notas a revisar" → `/note-editor?status=pending`;
   - "Notas com falha" → `/note-editor?status=failed` (muted style when 0);
   - "A receber" (formatted BRL) → `/financeiro`.
   The note list gains an optional `status` search param (`pending` | `signed` | `failed` | `all`) that seeds its filter.
3. Shortcuts row: "Nova consulta" (opens `AppointmentFormModal`, as on the calendar), "Novo paciente" (opens
   `PatientFormModal`), "Sessão ao vivo" (`/live-session`).
4. Two columns (one on small screens):
   - **Agenda de hoje** with "Ver agenda" (`/calendar?view=day&date=<today>`): time range, patient name, status badge
     (`calendar.status.*`), modality icon. A row links to `/calendar?view=day&date=<today>`. When `ownRoom` is true and
     now is within 15 minutes before start until 30 minutes after the end, the row shows "Entrar na sala"
     (`/live-session?patientId=…&appointmentId=…&method=room`, the link the appointment modal uses). Empty: "Nenhuma
     consulta hoje."
   - **Pendências**: one block per list that is non-null and has `total > 0`:
     - "Planos de segurança com revisão vencida" → each row `/patients/$patientId?tab=avaliacao`;
     - "Autorizações acabando ou encerradas" → each row `/convenios?tab=autorizacoes`;
     - "Glosas sem recurso" → each row `/convenios/$guideId`.
     Each block shows up to 5 rows and, when `total > 5`, "Ver todas (N)" to the list screen (Convênios tab for the
     two TISS lists; the patient list for safety plans has no filter, so no "Ver todas" there — the 5 oldest are shown and
     the heading carries the total). All empty: "Nada pendente."
5. Loading and error states as on the other pages. TanStack Query key `["dashboard"]`; refetch on window focus (default).
6. All strings in `pt.json` under `dashboard.*`.

## 3. Tests

Server (`anamnys-aspire.Tests/Dashboard/`):
- counts: review and failed notes counted with the note-list predicates; another provider's notes excluded; discarded
  patient excluded; receivable equals the finance `pendingAllCents` for the same data;
- today: practice-zone day boundaries (a session at 23:30 local yesterday and 00:30 local tomorrow excluded), cancelled
  excluded, ordered by start; `ownRoom` false without the plan key or the room setting;
- safety plans: overdue current plan listed, superseded or future review not listed;
- authorizations: "alerta" and "encerrada" listed, "ativa" not; null without `tiss`;
- denials: unappealed unresolved denial listed once per guide with the summed amount; appealed or resolved not listed;
  null without `tiss`;
- the 5-item cap with the true total;
- read log: one read per distinct patient in the response; 401 without a session.

Front: provider build and lint; a pure helper for the greeting/room-window logic gets a Vitest test only if it lives in
`packages/shared`.

## 4. Docs

Chapter `documentation/59-provider-dashboard.md`, the index, the status entry, the `.http` entry, and Notion (F-73 ticked).

## 5. Revision 2026-12-17 (after the user's browser test; approved in chat)

Supersedes the parts of §1–§2 it touches.

**Counters (4 cards, mockup style with icon on the right):**
- "A revisar e assinar" = notes `Draft` or `ReadyForReview`, structure not failed → `/note-editor?status=pending`.
- "Processando" = notes `Processing`, structure not failed → `/note-editor?status=pending`.
- "Pendências" = sum of the `total` of every pending list below (null lists count 0) → scrolls to the Pendências section (`#pendencias`).
- "A receber" = `receivableCents` → `/financeiro`.
JSON: `counts` becomes `{ notesToReview, notesProcessing, pendingTotal, receivableCents }` (`notesFailed` moves to the pending lists).
"Assinatura pendente" is not a separate card: in Anamnys review and signature are one step.

**Pending lists:** add `pending.failedNotes` = `{ total, items: [{ noteId, patientId, patientName, createdAt }] }` (note-list `failed` predicate, newest first, cap 5) → each row `/notes/$noteId`, "Ver todas (N)" → `/note-editor?status=failed`. Order of blocks on screen: notas com falha, planos de segurança, autorizações, glosas.

**Recent activity:** `recentActivity: [{ kind, at, patientId, patientName, targetId }]`, the 5 most recent events of the last 7 days (8 until 2026-12-18) (now − 7 days .. now), newest first, provider-scoped, discarded patients skipped. Kinds and sources:
- `note_ready` — a note reached `ReadyForReview` (use the timestamp that records that; if the schema has none, use the note's last structuring/update time and say so in the report) → link "Revisar" `/notes/$noteId` (targetId = note id);
- `note_signed` — `SignedAt` → "Ver nota" `/notes/$noteId`;
- `intake_received` — a patient intake/anamnesis submitted → "Abrir" `/patients/$patientId/intake/$intakeId` (targetId = intake id);
- `consent_signed` — recording consent signed → "Abrir" `/patients/$patientId?tab=avaliacao` (targetId = consent id);
- `payment_registered` — appointment history action `payment_changed` to paid (its `CreatedAt`) → "Abrir" `/calendar?view=day&date=<session date>` (targetId = appointment id; also return `sessionDate` "YYYY-MM-DD" in the practice zone for this kind, null otherwise).
Patients in the activity list count for the read log.

**Layout:** greeting; 4 counters; 3 action cards in the mockup's large-card style but lower (≈ half height): "Sessão ao vivo" solid primary, "Nova consulta" and "Novo paciente" light with an icon in a circle, title and a one-line description; then two columns — left "Agenda de hoje" (section title outside and larger, "Ver agenda" on the right; rows: time column, patient name larger, coloured status badge; attended/no-show rows muted with a ✓ circle, others a › circle), right "Atividade recente" (title outside; rows: icon circle, "<event> para <patient>" bold event, relative time "há 2 horas"/"ontem", action link); below, "Pendências" (`id="pendencias"`, title outside, one bordered box per list with badge rows). Every card/box has a 1px border a shade darker than the page background. Empty states: "Nenhuma consulta hoje.", "Nenhuma atividade nos últimos 7 dias.", "Nada pendente.". Reference: `specs/UI/Dashboard/code.html` and `screen.png` at the repo root.
