# Plans and Entitlements (F-50 + F-51) — Design

Status: approved in chat on 2026-12-13 (user). First delivery of the billing group (F-50..F-59). Checkout, webhooks,
e-mails, the capture cap and the subscription page are F-52..F-59 and out of scope here.

## 1. Goal

Define what each plan unlocks as data, and make the server enforce it in one place, so that moving a feature between plans
is a data edit and a downgrade never deletes anything.

Decisions (user, 2026-12-13):

- Plans are data (`Plans`, `PlanFeatures`, both already in the schema, unused until now). Three plans, version 1:
  `essencial` (Essencial), `profissional` (Profissional), `completo` (Completo). A subscription points at one plan version;
  changing a plan's content creates a new version row and existing subscribers keep theirs (acquired right).
- Keys only where plans differ. What all three plans have needs no key and is never blocked.
- `Billing:Enabled` (server configuration, default `false`). While off, every provider has every key and nothing is
  charged, so F-50..F-59 can be built and tested without blocking current use. When switched on, every provider that
  exists then without a subscription gets a 14-day trial counted from `Billing:EnabledAt`, then must subscribe.
- Trial deduplicated by council registration, not e-mail (`TrialClaims`).
- Whole-session recording ("Gravar a sessão") in person, on speakerphone or by tab capture is in EVERY plan, with a
  monthly quota per plan (F-58, not this delivery; values in section 9) (user, 2026-12-13, after a competitor check:
  Brazilian competitors from R$ 49 to R$ 69 include session transcription). Dictation ("Ditar resumo")
  is unlimited. The recording consent term goes with recording, so it is in every plan too. Only the own room (video
  call) is Completo-only, key `own_room`.
- Unlisted built features: safety plan (F-65) and third-party pseudonymization: all plans (no key); speech markers
  (F-47a): `longitudinal`; "Marcar este momento" and the in-call context panel: `own_room`.
- Pricing page: "Escalas (PHQ-9, GAD-7, BDI-II)" becomes "Escalas de uso livre (PHQ-9, GAD-7 e outras)" (BDI-II is
  proprietary; only instruments with a free commercial-use licence are offered or advertised). The matrix gains the
  features above, and the row "Captura de sessão com consentimento" row becomes "Gravação da sessão inteira, presencial ou
  online, com consentimento" in all three plans, and the prices and capture-limit text follow section 9 (published in
  this delivery; enforced by F-58).

## 2. Feature keys

| Key | Covers | Plans |
|---|---|---|
| `external_documents` | external document upload, OCR, declared-facts summary | profissional, completo |
| `scales` | applying scales, scale trajectory | profissional, completo |
| `longitudinal` | theme timeline, absence detection, medication timeline, plan adherence, patient quotes, natural-language search, case analysis, speech markers | profissional, completo |
| `sharing` | patient authorization + protected link, patient dossier | profissional, completo |
| `own_room` | own room video call (create, join as provider, room recording), own room, "Marcar este momento", in-call context panel | completo |
| `tiss` | TISS guides and batches, insurer rules, authorizations, denial history | completo |

Keys are constants in one server class (`FeatureKeys`) and referenced by name everywhere; nothing compares plan codes
outside the entitlement resolver.

## 3. Data

Migration `design/migrations/2026-12-13-plan-entitlements.sql` (idempotent; appended to `anamnys-db-script.sql`):

- Seeds the three `Plans` rows (`Code`, `Name`, `Version` 1, `Active` true, price ids null until F-52) and their
  `PlanFeatures` per section 2, with `ON CONFLICT DO NOTHING` on (`Code`,`Version`) and (`PlanId`,`FeatureKey`).
- Check on `PlanFeatures."FeatureKey"` limited to the six keys.
- New table `TrialClaims`: `Id`, `CouncilType`, `CouncilNumber`, `CouncilState`, `ProviderId` (FK `Providers`,
  restrict), `ClaimedAt`; unique (`CouncilType`,`CouncilNumber`,`CouncilState`). Numbers are stored trimmed and
  upper-cased so "06/123" and " 06/123 " collide.
- `Subscriptions` is unchanged (already has status, period, trial end, Paddle ids).

Plan versions are immutable once sold: a plan row with any subscription is never edited by code; a content change is a new
row (`Version` + 1) and the old row is set `Active = false`.

## 4. Entitlement resolver

`Billing/Entitlements.cs`, `ResolveAsync(db, providerId, now, ct)` returns `{ keys, status, planCode, trialEndsAt }`:

1. `Billing:Enabled` false: all six keys, status `billing_disabled`.
2. Subscription `trialing` with `TrialEndsAt` in the future: the keys of the active `completo` version, whatever plan was
   chosen.
3. Subscription `active` or `past_due`: the keys of the subscription's own plan version.
4. No subscription, provider created before `Billing:EnabledAt`, and `now` before `EnabledAt` + 14 days: trial as in 2
   (status `trialing`, `trialEndsAt` = `EnabledAt` + 14 days). No row is written.
5. Anything else (no subscription, `paused`, `cancelled`, `suspended`, expired trial): no keys.

Resolved once per request and cached on `HttpContext.Items`.

`TrialClaims.ClaimAsync(db, provider, now, ct)` returns `claimed` or `already_used` (unique violation or a provider
without a complete council registration returns `no_council`). F-52 calls it at checkout; F-50 only builds and tests it.

## 5. Enforcement (F-51)

- Endpoint filter `.RequiresFeature(FeatureKeys.X)` on every route that USES a gated feature. Denied:
  `403 { "error": "plan_required", "feature": "<key>" }`, distinguishable from a permission 403.
- Never gated: reading and downloading what already exists (documents, scale applications, guides, denials, dossiers
  already generated), the account export, revoking a share link, deleting one's own records. A downgrade removes the
  ability to produce more, never access to what was produced.
- Gated routes, by module: `ExternalDocuments` and `DocumentFacts` (upload, extraction) → `external_documents`;
  `Scales` (record) → `scales`; `Analysis` (case analysis, quotes, adherence, record search), theme timeline and absence
  reads, `Medications` timeline, `SpeechMarkers` reads → `longitudinal`; `Sharing` (create link), `Dossiers` (generate)
  → `sharing`; `OwnRoom` (create/join as provider), `LiveSession` recordings with source `room` (checked in the hub method), `MarkEndpoints` → `own_room`. Recording in person, on speakerphone and by tab capture, the recording consent term and dictation are never gated here (quota is F-58); `Tiss` (create/edit
  guides, batches, rules, authorizations, denials) → `tiss`. Analysis views are the feature itself, so their GETs are
  gated; viewing a record produced by a feature is not.
- Coverage test: every `/api/phi` route in those modules has `.RequiresFeature(...)` or `.NoFeatureGate(reason)`
  (reasons: `read_existing`, `export`, `revoke`, `delete`), like `ReadLogCoverageTests`.
- Background work started before a downgrade (a queued OCR, a running dossier) finishes; only new requests are refused.

## 6. API and UI

- `GET /api/phi/me/entitlements` → `{ keys: string[], status, planCode, trialEndsAt }` (`.NoReadLog`, no PHI).
- Shared: `useEntitlements()` hook (query key `["entitlements"]`) and `hasFeature(keys, key)`.
- Provider app: where a key is missing, the card or button shows "Disponível no plano Profissional" (or Completo) with a
  link to the pricing page; existing data stays visible. A `403 plan_required` from any call shows the same message as a
  toast (safety net).
- With `Billing:Enabled` off nothing changes on screen.
- Web app: pricing matrix text change and added rows (section 1).

## 7. Tests

- Resolver: disabled; trialing (chosen essencial gets completo keys); active and past_due use own version; version 1 vs
  version 2 of the same code; paused/cancelled/suspended/none get nothing; pre-launch provider inside and after the
  14 days; provider created after `EnabledAt` without subscription gets nothing.
- `TrialClaims`: claim, same registration twice (`already_used`), whitespace/case variants collide, no council.
- Coverage test for the gated modules; one endpoint test per key (write refused with the 403 body, an existing-record
  read passes); `GET /api/phi/me/entitlements` 401 without cookie, body shape.
- Migration shape test (old chain vs bootstrap, re-run no-op, keys check).
- Shared Vitest for `hasFeature` and the plan label; provider and web build and lint.

## 8. Out of scope

Checkout and price ids (F-52), webhooks and subscription state changes (F-53), trial e-mails (F-54), plan change (F-55),
dunning (F-56), cancellation window (F-57), recording quota and `UsageCounters` (F-58), billing self-service (F-59).

## 9. Prices and quotas (user, 2026-12-13)

Published on the pricing page in this delivery; the quotas are enforced by F-58. The cost basis is an estimate: real
measurement only comes once testers use the app (user, 2026-12-13); then compare real machine time per 50-minute session
(Whisper `medium` + Qwen 7B passes, CPU) with the estimate below and revise prices or quotas if needed (any change to
subscribers needs 30 days notice).

| | Essencial | Profissional | Completo |
|---|---|---|---|
| Monthly price | R$ 79 (was R$ 89) | R$ 149 (was R$ 179) | R$ 219 (was R$ 239) |
| Annual (20% off), per month | R$ 63 | R$ 119 | R$ 175 |
| Dictation | unlimited | unlimited | unlimited |
| Whole-session recordings per month | 20 | 60 | 120 |
| Own room | — | — | yes |

Basis (estimates, not measured): about 15 to 25 minutes of an 8-core machine per 50-minute session; a dedicated 8-core,
64 GB server at about R$ 400 to 450 a month handles about 500 to 600 sessions a month in business hours, so about R$ 0.70
to 0.90 per session (a 3-minute dictation about R$ 0.05). Worst case at full quota: about 23 % (Essencial), 36 %
(Profissional) and 49 % (Completo) of the price in processing; most accounts will not use the full quota. Paddle fee
about 5 % + US$ 0.50 per charge. No extra-session packs: above the quota, upgrade. Competitors checked on 2026-12-13
(vendor pages): PsiLuz R$ 69.90 with in-person and online transcription; Psipront R$ 59 / 99 / 149 with 10 h / 40 h /
unlimited transcription; brainn.care from R$ 69.90 (annual); PsiNota AI free (10 sessions) / R$ 49 / R$ 119.
