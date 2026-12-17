# Chapter 59: Provider Dashboard (F-73)

The provider's home screen ("Painel", `/dashboard`): counters, quick actions, today's schedule, recent activity and what is pending,
on one screen. Read-only: every block links to the screen that does the work. Last checked against the code on 2026-12-17 (branch
`feature/provider-dashboard`, not merged at the time of writing; revision of spec §5 after the first browser test). Design:
`design/specs/2026-12-16-provider-dashboard-design.md` (§5 supersedes the parts of §1–§2 it touches).

## Endpoint

`GET /api/phi/dashboard` (provider session, `Cache-Control: no-store`, no feature key). The server module is
`anamnys-aspire.Server/Dashboard/`; the JSON is `DashboardView` (`counts`, `today[]`, `pending`, `recentActivity[]`), mirrored in
`packages/shared/src/api/dashboard.ts` (`dashboardApi.get`, `useDashboard`, query key `["dashboard"]`). Every query is scoped to the
provider and skips discarded patients (archived ones are listed). One `"record"` read is logged per distinct patient anywhere in the
answer, the recent activity included.

- `counts.notesToReview`: notes `Draft` or `ReadyForReview`; `counts.notesProcessing`: notes `Processing`. Both are the note list's
  `pending` predicate (shared with `NoteList`) narrowed by status, so the structure is never `failed`.
- `counts.pendingTotal`: the sum of the `total` of every pending list (a `null` list counts 0).
- `counts.receivableCents`: the same number as `totals.pendingAllCents` of the finance read.
- `today`: appointments starting today in the practice zone, not cancelled, by start. `ownRoom` needs the `own_room` key, the
  "offer own room" setting and an online appointment.
- `pending.failedNotes`: the note list's `failed` predicate, newest first (`noteId`, `patientId`, `patientName`, `createdAt`).
- `pending.safetyPlans`: current signed plans whose review date has passed. `pending.authorizations` ("alerta" or "encerrada") and
  `pending.denials` (unappealed, unresolved, one item per guide) are `null` without the `tiss` key.
- Each pending list has at most 5 items and the true `total`.
- `recentActivity`: the 8 newest events of the last 7 days (`now − 7 days` exclusive to `now` inclusive), newest first, each
  `{ kind, at, patientId, patientName, targetId, sessionDate }`:
  - `note_ready` (target: the note): no column records the move to `ReadyForReview`, so a note still `ReadyForReview`, unsigned,
    with its structuring finished (`StructureStatus` not `pending` or `failed`) counts at its `UpdatedAt`. The structuring job sets
    `UpdatedAt` when it finishes, but a later section edit moves it too. Notes generated from an intake are left to `intake_received`.
  - `note_signed` (the note): `Notes.SignedAt`.
  - `intake_received` (the intake): the intake's answers became its Anamnese note, at that note's `CreatedAt`. There is no
    patient-side submission yet; the intake is filled in by the provider.
  - `consent_signed` (the recording consent): `RecordingConsents.SignedAt`, still listed if the consent was revoked later.
  - `payment_registered` (the appointment): an appointment-history `payment_changed` row whose new payment status is `paid`, at its
    `At`; `sessionDate` is the session's practice-zone date ("YYYY-MM-DD"), `null` for the other kinds.

## Screen

Provider app: `routes/_app/dashboard.tsx` and `components/dashboard/` (`CounterCards`, `TodaySchedule`, `RecentActivity`,
`PendingBlocks`, `dashboardUi.ts`). Strings are under `dashboard.*` in `pt.json` (`dashboard.greeting` stays: the patient app uses it).
Layout after `specs/UI/Dashboard/code.html`; every card and box has a 1px `surfaceContainerHighest` border.

- Greeting by the practice-zone hour (05-12 "Bom dia", 12-18 "Boa tarde", otherwise "Boa noite") and the date written out.
- Four counters, number above an uppercase label, icon in a circle on the right: "A revisar e assinar" and "Processando"
  (`/note-editor?status=pending`), "Pendências" (scrolls to `#pendencias`) and "A receber" (`/financeiro`). The note list accepts an
  optional `status` search param (`pending | signed | failed | all`) that seeds its filter. Review and signature are one step in
  Anamnys, so there is no separate "Assinatura pendente" card.
- Three action cards (icon circle, title, one-line description): "Sessão ao vivo" (solid primary, `/live-session`), "Nova consulta"
  (`AppointmentFormModal`, today 09:00) and "Novo paciente" (`PatientFormModal`).
- "Agenda de hoje" (with "Ver agenda"): time column (start over end), patient name, coloured status badge and modality; attended and
  no-show rows are muted with a ✓ circle, the others carry a › circle. The row links to the day view. "Entrar na sala"
  (`/live-session` with `method=room`) shows when `ownRoom` is true and now is from 15 minutes before the start to 30 minutes after
  the end.
- "Atividade recente": icon circle, "<event> para <patient>", a relative time ("há 2 horas", "ontem") and the action: "Revisar" /
  "Ver nota" (`/notes/$noteId`), "Abrir" (the intake page, the patient's "Avaliação" tab for a consent, or the day view of the
  session for a payment). Empty: "Nenhuma atividade nos últimos 7 dias.".
- "Pendências" (`id="pendencias"`): one bordered box per non-empty list, in this order: failed notes (rows to the note, "Ver todas
  (N)" to `/note-editor?status=failed`), safety plans (rows to the patient's "Avaliação" tab; no "Ver todas", the patient list has no
  such filter), authorizations (to Convênios, "Autorizações") and denials (to the guide). Each heading carries its total; "Ver todas
  (N)" shows when a list has more than 5. All empty: "Nada pendente.".

## Limits

No charts, productivity metrics or global search. The data refetches on window focus and after any appointment change
(`useAppointmentMutations`); there is no polling, and a finance or note change elsewhere shows on the next focus. The clock of the
page ticks every 30 seconds (greeting, relative times, the room window).
