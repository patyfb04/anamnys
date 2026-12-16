# Chapter 57: Plans and Entitlements (F-50, F-51)

Which plan may use which feature, and the refusal when it may not. Last checked against the code on 2026-12-14 (branch
`feature/plan-entitlements`, not merged at the time of writing). Design: `design/specs/2026-12-13-plan-entitlements-design.md`.
Chapter 10 describes the tables; this chapter is the behaviour on top of them. There is **no checkout, no payment and no
subscription screen yet** (F-52, F-53 and later): nothing in the product creates a subscription, and billing is off by default.

What a future change has to respect:

- The migration `design/migrations/2026-12-13-plan-entitlements.sql` (run after `2026-12-12-safety-plan.sql`) seeds the
  three plans, version 1, and their `PlanFeatures`; it must be applied before the new server starts and is mirrored in
  `anamnys-db-script.sql`. A plan row that has a subscription is never edited by code: a content change is a new row
  (`Version` + 1) and the old row gets `Active = false`.
- **`Billing:Enabled` is false by default and then every provider has every key**; nothing changes on screen or on any route.
  When true, `Billing:EnabledAt` is required.
- Nothing outside `Billing/Entitlements.cs` compares plan codes. Code asks for a feature key, never for a plan.
- A downgrade removes the ability to produce more, never access to what was already produced.

## Keys

Only features where plans differ have a key (`Billing/FeatureKeys.cs`, the same six in `PlanFeatures_FeatureKey_ck`):

| Key | Essencial | Profissional | Completo | What it covers |
|---|---|---|---|---|
| `external_documents` | no | yes | yes | upload, OCR extraction, facts summary |
| `scales` | no | yes | yes | recording a scale application |
| `longitudinal` | no | yes | yes | case analysis, themes timeline and absence, medication timeline, quotes, adherence, record search, speech markers |
| `sharing` | no | yes | yes | disclosure authorization, share links, dossier |
| `own_room` | no | no | yes | own room as provider, recording with source `room`, "marcar este momento", the in-call context panel |
| `tiss` | no | no | yes | guides, batches, insurer rules, authorizations, denials |

Never gated by a key, in every plan: dictation, recording the whole session in person, on speakerphone or by tab capture
(a monthly quota per plan, 20 / 60 / 120, enforced by F-58 and not yet by the code), the recording consent term, notes,
documents, signed safety plan, retention, integrity. Prices and quotas are in section 9 of the design.

## Resolver

`Entitlements.ResolveAsync(db, options, providerId, now, ct)` returns `{ keys, status, planCode, trialEndsAt }`. Rules in order:

1. Billing off: all six keys, status `billing_disabled`.
2. Subscription `trialing` with `TrialEndsAt` ahead: the keys of the active `completo` version, whatever plan was chosen.
3. `active` or `past_due`: the keys of the subscription's own plan version (a sold version keeps its keys).
4. No subscription, provider created before `Billing:EnabledAt` and now before `EnabledAt` + 14 days: trial as in 2, status
   `trialing`, nothing written.
5. Anything else: no keys, status `none`.

Resolved once per request and cached in `HttpContext.Items`. `TrialClaims.ClaimAsync` records one trial per council
registration (`claimed`, `already_used`, `no_council`); it is built and tested but nothing calls it until checkout exists.

## Enforcement (server)

- `FeatureGate.cs`: `.RequiresFeature(key)` on a route, `.NoFeatureGate(reason)` for the ones that are never gated
  (reasons `read_existing`, `export`, `revoke`, `delete`), and the group filter `AddFeatureGate()` on `/api/phi`.
- Denied: `403 { "error": "plan_required", "feature": "<key>" }`. A provider without a session still gets 401 first.
- `FeatureGateCoverageTests` fails when a route of a gated module carries neither declaration (like the read-log coverage
  test), so a new route cannot be added unguarded.
- The transcription hub checks `own_room` for `BeginRecording`/`SwitchSource` with source `room`, `Mark` and `RelabelMark`
  (`plan_required` in the ack). The other sources and dictation are never checked.
- Work already queued (an OCR, a running dossier) finishes after a downgrade; only new requests are refused.

## Endpoint and UI

- `GET /api/phi/me/entitlements` (no PHI, no read log): `{ keys, status, planCode, trialEndsAt }`.
- Shared: `api/entitlements.ts` (`useEntitlements()`, key `["entitlements"]`, `useFeature(key)` returning
  `{ allowed, loading }`) and `lib/entitlements.ts` (`hasFeature`, `requiredPlanLabel`, `isPlanRequired`). Unknown keys count
  as "no", so a screen never calls a gated route while the keys load.
- Provider: `components/billing/PlanRequired.tsx` (notice "<recurso>: disponível no plano Profissional/Completo", the feature name
  from `billing.featureName.<key>`, + "Ver planos" link to `appUrls.pricing`, the web app's `/pricing`, port 5275 in dev;
  `FeatureGate` wrapper). Gated screens show it instead of the action and keep existing data visible: patient page (scales,
  external documents, dossiers, plans, speech markers, timeline), analysis page, note page (speech markers, TISS guide
  action), document shares, appointment room actions and the live-session room entry, convenios page, settings sections
  (speech, analysis, room, insurers). Without a key only the create/edit actions disappear (`canCreate` props); lists, delete
  and archive stay. The appointment form shows a one-line own-room upsell when "Online" is chosen without `own_room`.
- The shared client shows one toast ("<recurso> não está incluído no seu plano.", from the `feature` in the body) for any
  `403 plan_required`, as a safety net.
- Dev testing: AppHost user-secrets `Billing:Enabled` / `Billing:EnabledAt` reach the server in a dev run (unset = off); give a
  provider a plan with an `active` row in `Subscriptions`.
- Web: the pricing page is driven by `pt.json` (`pricing.*`): prices R$ 79 / 149 / 219, whole-session recording in all plans with
  the per-plan quota, scales "de uso livre", rows for the signed safety plan, descriptive speech markers and marking moments.

## Tests

Server: `Tests/Billing/` (resolver, trial claims, endpoint, gate coverage, gate behaviour) and
`Data/PlanEntitlementsMigrationTests`. Shared Vitest: `lib/entitlements.test.ts`. The provider app has no test runner: build
and lint only. Browser-tested by the user on 2026-12-15 with billing on and an active Profissional subscription.

## Limits

No checkout, subscription screen or Paddle webhook (F-52, F-53); the recording quota is not enforced (F-58); trial claims
are not called; dunning, cancellation window and self-service are later (F-56, F-57, F-59).
