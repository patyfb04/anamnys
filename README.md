# Anamnys

A specialty-native clinical note drafting system for solo and small-group mental health
and physical therapy practices. A provider dictates a session, Whisper transcribes it,
a local LLM structures the transcript into a clinical note (SOAP/DAP), and a billing
engine derives CPT/ICD-10 codes with a denial-risk score — the provider reviews, signs,
and exports.

## Where the code lives

```
anamnys/                     <- git root (branch: develop)
└── anamnys-aspire/          <- the whole project: the only source tree
    ├── anamnys-aspire.AppHost/   AppHost.cs — resource graph (.NET Aspire)
    ├── anamnys-aspire.Server/    minimal API + service defaults
    ├── apps/                     four Vite + React + TanStack Router SPAs:
    │                             web, provider, patient, admin
    ├── apps/keycloak-theme/      Keycloakify theme for the Keycloak login pages
    ├── keycloak/                 realm JSON, Dockerfile, theme build output
    ├── documentation/            the engineering handbook (start at 00-index.md)
    └── design/                   specs and dated implementation plans
```

There is nothing outside `anamnys-aspire/` — no separate backend or frontend
repo, past or planned.

## Start here

- **New to the codebase?** Read
  [`anamnys-aspire/documentation/00-index.md`](anamnys-aspire/documentation/00-index.md)
  — a from-zero engineering handbook, eighteen chapters from product vision through
  deployment shape. It also names, plainly, which parts of the data model and frontend
  describe functionality that has no server-side implementation yet.
- **Setting up a machine for the first time?**
  [`anamnys-aspire/CLAUDE.md`](anamnys-aspire/CLAUDE.md) has the exact commands —
  user secrets, Docker/Maven prerequisites, `aspire start`, and the gotchas that bite
  a fresh clone.
- **Working on a specific feature?** Check `anamnys-aspire/design/specs/` (what's
  built) and `anamnys-aspire/design/plans/` (dated, in-progress design docs) before
  writing code — a spec for the area you're touching probably already exists.

## Secrets and keys checklist

Every value below is personal to a machine or an environment and is never committed. Set
the AppHost ones from `anamnys-aspire/` with
`dotnet user-secrets --project anamnys-aspire.AppHost set "Parameters:<name>" "<value>"`.
Never paste a value into a chat or a ticket. [`anamnys-aspire/CLAUDE.md`](anamnys-aspire/CLAUDE.md)
has the details and caveats for each one.

### Every development machine (the AppHost will not start without them)

| Parameter | How to generate | Used for |
|---|---|---|
| `provider-client-secret` | `openssl rand -hex 32` | Keycloak client secret, providers realm |
| `patient-client-secret` | `openssl rand -hex 32` | Keycloak client secret, patients realm |
| `owner-client-secret` | `openssl rand -hex 32` | Keycloak client secret, owners realm |
| `keycloak-admin-password` | `openssl rand -hex 32` | Keycloak admin console and the server's admin API calls |
| `storage-access-key` | `openssl rand -hex 16` | Object store (SeaweedFS S3) access key |
| `storage-secret-key` | `openssl rand -hex 32` | Object store (SeaweedFS S3) secret key |
| `turn-secret` | `openssl rand -hex 32` | Own room: coturn `static-auth-secret`, signs the 4-hour TURN credentials |

If you set the three client secrets after the first run, wipe the Keycloak and Postgres
data volumes (see CLAUDE.md), because the realm import only runs once.

Generated automatically on first run (nothing to do): `postgres-password`,
`keycloak-password`, `cache-password`, and with backups enabled `backup-store-access-key`,
`backup-store-secret-key` and `backup-agent-db-password`.

### Optional in development

| Parameter / setting | Used for |
|---|---|
| `resend-api-key` | Real e-mail through your own Resend account instead of Mailpit |
| `turn-external-ip` | The machine's LAN address, so coturn can be reached from another device |
| `storage-public-url` | Override the host presigned download URLs are signed for |
| `backup-enabled` = `true`, plus `backup-encryption-key` (`openssl rand -base64 32`) and `backup-alert-email` | Run the backup pipeline locally |
| `OwnRoom:ForceRelay` = `true` | Force both browsers of a room call through TURN |

### Production (publish mode) — required before the first deploy

| Parameter / setting | Notes |
|---|---|
| The seven development secrets above | New values per environment, never the development ones |
| `storage-public-url` | Absolute https URL browsers download PDFs from |
| `patient-portal-url` | Public https address of the patient app (share and room links) |
| `integrity-tsa-url`, `integrity-tsa-root-certificate` | RFC 3161 timestamp authority and the PEM of its root |
| `turn-public-url` | Comma-separated ICE URLs: STUN, TURN on 3478 (udp+tcp) and TURNS on 443; at least one `turns:` |
| `backup-s3-endpoint`, `backup-s3-bucket`, `backup-s3-access-key`, `backup-s3-secret-key`, `backup-agent-db-password` | Backup destination and the backup agent's database password |
| `backup-encryption-key` | `openssl rand -base64 32`; keep a copy outside the server: losing it makes every backup unreadable |
| `backup-alert-email` | Where backup failures are reported |
| `DataProtection:CertificateThumbprint` (+ `DataProtection:PreviousCertificateThumbprints` after a rotation) | Certificate that encrypts the data-protection and pseudonymisation key rings at rest; the server refuses to start without it |
| `KEYCLOAK_ADMIN_BASE_ADDRESS` | Keycloak admin API address for the startup guard |
| SMTP relay for Keycloak and the server | Not built yet; production has no mail relay today |

## Tech stack, at a glance

.NET 10 / ASP.NET Core Minimal APIs orchestrated by .NET Aspire, PostgreSQL, Redis,
and Keycloak (three realms: providers, patients, owners) — all Aspire-managed
containers, both locally and in production. Four React 19 + Vite + TanStack Router
SPAs, same-origin with the API via a Backend-for-Frontend: the server holds tokens,
the browser holds only an `HttpOnly` session cookie.

## AI models

Both models run inside the server process, on CPU. No audio, transcript or note ever leaves the
server, and no external AI API is called. Each model is downloaded once from Hugging Face on first
use and checked against a SHA-256 pinned in `appsettings*.json`.

| Model | Used for | Licence |
|---|---|---|
| Whisper (`ggml-base` in development, `ggml-medium` in production), via Whisper.net | Transcribing what the provider dictates in "Sessão ao Vivo" | MIT |
| Qwen2.5 7B Instruct, GGUF Q4_K_M, via LLamaSharp | Organising the transcript into the sections of the chosen note format (DAP, SOAP, Biopsychosocial) — it reorganises and cleans what was dictated; it does not interpret or add content | Apache 2.0 |

Development uses the same 4.7 GB Qwen model as production (there is no smaller development
model), so structuring a note locally needs about 6 GB of free RAM.

## A constraint worth knowing up front

Anamnys handles PHI. Every AI inference step runs in-process on the server (no cloud
AI APIs), and every PHI-touching dependency is self-hosted, not a managed third-party
service, unless it has a signed BAA. This is treated as a hard product requirement
throughout the codebase, not a suggestion — see CLAUDE.md's *HIPAA constraints*
section before introducing a new external dependency.

## Status

Actively developed on feature branches off `develop`. Large parts of the intended
product (real-time transcription, insurance billing, a provider marketplace) are
already visible in the data model and frontend but have no backend behind them yet —
the handbook's introduction chapter explains how to tell which is which.
