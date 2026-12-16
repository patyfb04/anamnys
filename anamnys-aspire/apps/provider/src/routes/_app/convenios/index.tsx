import { useState, type FormEvent } from "react";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { ApiError } from "@anamnys/shared/api/client";
import {
  batchesKey,
  batchIssues,
  authorizationsKey,
  billingApi,
  guidesKey,
  insurersKey,
  type Authorization,
  type AuthorizationStatus,
  type Batch,
  type BatchIssue,
  type GuideListItem,
  type GuideStatus,
} from "@anamnys/shared/api/billing";
import { formatBrl, tissPathLabel } from "@anamnys/shared/lib/billingFormat";
import { sessionsText } from "@anamnys/shared/lib/authorizationFormat";
import AuthorizationBadge from "@/components/billing/AuthorizationBadge";
import { toast } from "@anamnys/shared/ui/Toaster";
import FolderTabs from "@/components/FolderTabs";
import FormField, { inputClass } from "@/components/patients/FormField";
import Modal from "@/components/patients/Modal";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import { billingErrorMessage } from "@/components/billing/errors";
import DenialReportTab from "@/components/billing/DenialReportTab";
import { guideStatusLabel } from "@/components/billing/denialUi";
import PlanRequired from "@/components/billing/PlanRequired";
import { useFeature } from "@anamnys/shared/api/entitlements";

type Tab = "rascunhos" | "prontas" | "lotes" | "enviadas" | "glosas" | "autorizacoes";
const TABS: Tab[] = ["rascunhos", "prontas", "lotes", "enviadas", "glosas", "autorizacoes"];

export const Route = createFileRoute("/_app/convenios/")({
  validateSearch: (search: Record<string, unknown>): { tab?: Tab } => ({
    tab: TABS.includes(search.tab as Tab) ? (search.tab as Tab) : undefined,
  }),
  component: ConveniosPage,
});

const dayOf = (iso: string) => new Date(`${iso}T12:00:00`).toLocaleDateString("pt-BR");
const primaryBtn = "px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50";
const secondaryBtn = "px-4 py-2 rounded-radii-md border border-outlineVariant text-label-lg text-onSurface disabled:opacity-50";

function ConveniosPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const tab = Route.useSearch().tab ?? "rascunhos";
  const [generating, setGenerating] = useState(false);
  const tiss = useFeature("tiss");

  return (
    <div className="p-4 md:p-8 flex flex-col gap-6">
      {!tiss.loading && !tiss.allowed && <PlanRequired feature="tiss" />}
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="text-headline-sm text-onSurface">{t("billing.page.title")}</h1>
          <p className="text-body-md text-onSurfaceVariant">{t("billing.page.subtitle")}</p>
        </div>
        <button type="button" className={primaryBtn} disabled={!tiss.loading && !tiss.allowed} onClick={() => setGenerating(true)}>
          {t("billing.batches.generate")}
        </button>
      </div>
      <FolderTabs
        label={t("billing.page.tabsLabel")}
        active={tab}
        onSelect={(id) => void navigate({ to: "/convenios", search: { tab: id } })}
        tabs={TABS.map((id) => ({
          id,
          label: id === "glosas" ? t("billing.denials.tab") : id === "enviadas" ? t("billing.denials.sentTab") : t(`billing.page.tabs.${id}`),
        }))}
      >
        {tab === "autorizacoes" ? (
          <AuthorizationList />
        ) : tab === "lotes" ? (
          <BatchList />
        ) : tab === "glosas" ? (
          <DenialReportTab />
        ) : tab === "enviadas" ? (
          <SentList />
        ) : (
          <GuideList status={tab === "rascunhos" ? "draft" : "ready"} />
        )}
      </FolderTabs>
      {generating && <GenerateBatchModal onClose={() => setGenerating(false)} />}
    </div>
  );
}

function GuideList({ status }: { status: GuideStatus }) {
  const { t } = useTranslation();
  const guides = useQuery({ queryKey: [...guidesKey, status], queryFn: () => billingApi.guides({ status }) });
  const items: GuideListItem[] = guides.data ?? [];

  if (guides.isError) return <p className="text-body-md text-error">{t("billing.guides.loadFailed")}</p>;
  if (guides.isPending) return null;
  if (items.length === 0)
    return (
      <div className="flex flex-col gap-2">
        <p className="text-body-md text-onSurfaceVariant">{t(`billing.guides.empty.${status}`)}</p>
        {status === "draft" && <p className="text-body-sm text-onSurfaceVariant">{t("billing.page.setupHint")}</p>}
      </div>
    );
  return (
    <ul className="flex flex-col divide-y divide-outlineVariant">
      {items.map((g) => (
        <li key={g.id}>
          <Link to="/convenios/$guideId" params={{ guideId: g.id }} className="flex flex-wrap items-center justify-between gap-2 py-3 hover:bg-pastelLavender px-2 rounded-radii-md">
            <div className="min-w-0">
              <p className="text-label-lg text-onSurface">
                {g.patientName} · {g.insurerName}
              </p>
              <p className="text-body-sm text-onSurfaceVariant">
                {dayOf(g.serviceDate)} · {g.procedureCode ? `${g.procedureCode} ${g.procedureDescription ?? ""}` : t("billing.guides.noProcedure")}
                {g.guideNumber ? ` · ${t("billing.guides.number", { number: g.guideNumber })}` : ""}
                {g.batchId ? ` · ${t("billing.guides.inBatch")}` : ""}
              </p>
            </div>
            <span className="flex items-center gap-3">
              {g.pendingWarnings > 0 && (
                <span className="rounded-radii-md bg-pastelLavender px-2 py-0.5 text-label-md text-onSurface">
                  {t("billing.checks.badge", { count: g.pendingWarnings })}
                </span>
              )}
              <span className="text-label-lg text-onSurface">{formatBrl(g.totalValue)}</span>
            </span>
          </Link>
        </li>
      ))}
    </ul>
  );
}

// Guides already sent to the insurer, with their return status (Enviada, Paga, Paga parcialmente, Glosada).
function SentList() {
  const { t } = useTranslation();
  const guides = useQuery({ queryKey: [...guidesKey, "sent"], queryFn: () => billingApi.guides() });
  const items = (guides.data ?? []).filter((g) => g.status === "submitted" || g.status === "paid" || g.status === "denied");

  if (guides.isError) return <p className="text-body-md text-error">{t("billing.guides.loadFailed")}</p>;
  if (guides.isPending) return null;
  return (
    <div className="flex flex-col gap-3">
      <p className="text-body-md text-onSurfaceVariant">{t("billing.denials.sentSubtitle")}</p>
      {items.length === 0 ? (
        <p className="text-body-md text-onSurfaceVariant">{t("billing.denials.sentEmpty")}</p>
      ) : (
        <ul className="flex flex-col divide-y divide-outlineVariant">
          {items.map((g) => (
            <li key={g.id}>
              <Link to="/convenios/$guideId" params={{ guideId: g.id }} className="flex flex-wrap items-center justify-between gap-2 py-3 hover:bg-pastelLavender px-2 rounded-radii-md">
                <div className="min-w-0">
                  <p className="text-label-lg text-onSurface">
                    {g.patientName} · {g.insurerName}
                  </p>
                  <p className="text-body-sm text-onSurfaceVariant">
                    {dayOf(g.serviceDate)} · {g.procedureCode ? `${g.procedureCode} ${g.procedureDescription ?? ""}` : t("billing.guides.noProcedure")}
                    {g.guideNumber ? ` · ${t("billing.guides.number", { number: g.guideNumber })}` : ""}
                  </p>
                </div>
                <span className="flex items-center gap-3">
                  <span className="rounded-radii-md bg-pastelLavender px-2 py-0.5 text-label-md text-onSurface">
                    {guideStatusLabel(t, g.status, g.denials?.length ?? 0)}
                  </span>
                  <span className="text-label-lg text-onSurface">{formatBrl(g.totalValue)}</span>
                </span>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

type AuthFilter = "default" | "all" | AuthorizationStatus;
const AUTH_FILTERS: AuthFilter[] = ["default", "all", "ativa", "alerta", "encerrada"];

// Every authorization of the provider; the default view shows the ones that matter (ativa and alerta).
function AuthorizationList() {
  const { t } = useTranslation();
  const [filter, setFilter] = useState<AuthFilter>("default");
  const list = useQuery({
    queryKey: [...authorizationsKey, "list", filter],
    queryFn: () => billingApi.authorizations(filter === "default" || filter === "all" ? {} : { status: filter }),
  });
  const items: Authorization[] = (list.data ?? []).filter((a) => filter !== "default" || a.status !== "encerrada");

  return (
    <div className="flex flex-col gap-4">
      <p className="text-body-md text-onSurfaceVariant">{t("billing.authorizations.tab.subtitle")}</p>
      <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant w-full sm:w-64">
        {t("billing.authorizations.tab.statusLabel")}
        <select className={inputClass} value={filter} onChange={(e) => setFilter(e.target.value as AuthFilter)}>
          {AUTH_FILTERS.map((f) => (
            <option key={f} value={f}>
              {f === "default" || f === "all" ? t(`billing.authorizations.tab.${f}`) : t(`billing.authorizations.status.${f}`)}
            </option>
          ))}
        </select>
      </label>
      {list.isError ? (
        <p className="text-body-md text-error">{t("billing.authorizations.loadFailed")}</p>
      ) : list.isPending ? null : items.length === 0 ? (
        <p className="text-body-md text-onSurfaceVariant">{t("billing.authorizations.tab.empty")}</p>
      ) : (
        <ul className="flex flex-col divide-y divide-outlineVariant">
          {items.map((a) => (
            <li key={a.id}>
              <Link
                to="/patients/$patientId"
                params={{ patientId: a.patientId }}
                className="flex flex-wrap items-center justify-between gap-2 py-3 hover:bg-pastelLavender px-2 rounded-radii-md"
              >
                <div className="min-w-0">
                  <p className="text-label-lg text-onSurface">
                    {a.patientName} · {a.insurerName}
                  </p>
                  <p className="text-body-sm text-onSurfaceVariant">
                    {a.procedureCode} {a.procedureDescription} · {t("billing.authorizations.tab.numberCol")} {a.number} ·{" "}
                    {sessionsText(a.performed, a.sessionsAuthorized)} · {t("billing.authorizations.tab.validUntilCol")} {dayOf(a.validUntil)}
                  </p>
                </div>
                <AuthorizationBadge status={a.status} />
              </Link>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function BatchList() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const batches = useQuery({ queryKey: batchesKey, queryFn: billingApi.batches });
  const [sending, setSending] = useState<Batch | null>(null);
  const [deleting, setDeleting] = useState<Batch | null>(null);

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: batchesKey });
    await queryClient.invalidateQueries({ queryKey: guidesKey });
    await queryClient.invalidateQueries({ queryKey: ["tiss-guide"] });
  };
  const download = useMutation({
    mutationFn: async ({ id, kind }: { id: string; kind: "xml" | "pdfs" }) => billingApi.batchDownloadUrl(id, kind),
    onSuccess: (url) => window.location.assign(url),
    onError: (e) => toast.error(billingErrorMessage(t, e)),
  });
  const markSent = useMutation({
    mutationFn: (b: Batch) => billingApi.markBatchSent(b.id),
    onSuccess: async () => {
      setSending(null);
      toast.success(t("billing.batches.markedSent"));
      await refresh();
    },
    onError: async (e) => {
      setSending(null);
      toast.error(billingErrorMessage(t, e));
      await refresh();
    },
  });
  const remove = useMutation({
    mutationFn: (b: Batch) => billingApi.deleteBatch(b.id),
    onSuccess: async () => {
      setDeleting(null);
      toast.success(t("billing.batches.deleted"));
      await refresh();
    },
    onError: async (e) => {
      setDeleting(null);
      toast.error(billingErrorMessage(t, e));
      await refresh();
    },
  });

  if (batches.isError) return <p className="text-body-md text-error">{t("billing.batches.loadFailed")}</p>;
  if (batches.isPending) return null;
  const items = batches.data ?? [];
  if (items.length === 0) return <p className="text-body-md text-onSurfaceVariant">{t("billing.batches.empty")}</p>;

  return (
    <>
      <ul className="flex flex-col gap-3">
        {items.map((b) => (
          <li key={b.id} className="rounded-radii-md border border-outlineVariant bg-surfaceContainerLowest p-4 flex flex-col gap-2">
            <div className="flex flex-wrap items-baseline justify-between gap-2">
              <p className="text-label-lg text-onSurface">
                {t("billing.batches.title", { number: b.batchNumber })} · {b.insurerName}
              </p>
              <p className="text-body-sm text-onSurfaceVariant">
                {b.sentAt ? t("billing.batches.sent", { date: new Date(b.sentAt).toLocaleDateString("pt-BR") }) : t("billing.batches.notSent")}
              </p>
            </div>
            <p className="text-body-sm text-onSurfaceVariant">
              {dayOf(b.periodFrom)} – {dayOf(b.periodTo)} · {t("billing.batches.guideCount", { count: b.guideCount })} · TISS {b.tissVersion}
            </p>
            {b.guidesWithDismissedWarnings > 0 && (
              <p className="text-body-sm text-onSurfaceVariant">{t("billing.checks.batchDismissed", { count: b.guidesWithDismissedWarnings })}</p>
            )}
            {b.filesRemovedAt ? (
              <p className="text-body-sm text-onSurfaceVariant">{t("billing.batches.filesRemoved")}</p>
            ) : (
              <div className="flex flex-wrap gap-2">
                <button type="button" className={secondaryBtn} disabled={download.isPending} onClick={() => download.mutate({ id: b.id, kind: "xml" })}>
                  {t("billing.batches.downloadXml")}
                </button>
                <button type="button" className={secondaryBtn} disabled={download.isPending} onClick={() => download.mutate({ id: b.id, kind: "pdfs" })}>
                  {t("billing.batches.downloadPdfs")}
                </button>
                {!b.sentAt && (
                  <>
                    <button type="button" className={primaryBtn} onClick={() => setSending(b)}>
                      {t("billing.batches.markSent")}
                    </button>
                    <button type="button" className={secondaryBtn} onClick={() => setDeleting(b)}>
                      {t("billing.batches.delete")}
                    </button>
                  </>
                )}
              </div>
            )}
            {b.filesRemovedAt && !b.sentAt && (
              <div>
                <button type="button" className={secondaryBtn} onClick={() => setDeleting(b)}>
                  {t("billing.batches.delete")}
                </button>
              </div>
            )}
          </li>
        ))}
      </ul>
      <ConfirmDialog
        open={sending !== null}
        onOpenChange={(open) => !open && setSending(null)}
        title={t("billing.batches.markSentTitle")}
        description={t("billing.batches.markSentDescription")}
        confirmLabel={t("billing.batches.markSent")}
        pending={markSent.isPending}
        onConfirm={() => sending && markSent.mutate(sending)}
      />
      <ConfirmDialog
        open={deleting !== null}
        onOpenChange={(open) => !open && setDeleting(null)}
        title={t("billing.batches.deleteTitle")}
        description={t("billing.batches.deleteDescription")}
        confirmLabel={t("billing.batches.delete")}
        destructive
        pending={remove.isPending}
        onConfirm={() => deleting && remove.mutate(deleting)}
      />
    </>
  );
}

interface Refusal {
  code: string;
  issues: BatchIssue[];
}

// "Gerar lote": insurer + period. A refusal lists what to fix, field by field, in plain Portuguese.
function GenerateBatchModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const insurers = useQuery({ queryKey: insurersKey, queryFn: billingApi.insurers });
  const today = new Date().toLocaleDateString("sv-SE");
  const monthStart = `${today.slice(0, 8)}01`;
  const [insurerId, setInsurerId] = useState("");
  const [from, setFrom] = useState(monthStart);
  const [to, setTo] = useState(today);
  const [refusal, setRefusal] = useState<Refusal | null>(null);
  const [error, setError] = useState<string | null>(null);

  const valid = insurerId !== "" && from !== "" && to !== "" && from <= to;
  const generate = useMutation({
    mutationFn: () => billingApi.generateBatch({ insurerId, from, to }),
    onSuccess: async (batch) => {
      await queryClient.invalidateQueries({ queryKey: batchesKey });
      await queryClient.invalidateQueries({ queryKey: guidesKey });
      await queryClient.invalidateQueries({ queryKey: ["tiss-guide"] });
      toast.success(
        t("billing.batches.created", { number: batch.batchNumber, count: batch.guideCount }) +
          (batch.guidesWithDismissedWarnings > 0 ? ` ${t("billing.checks.batchDismissed", { count: batch.guidesWithDismissedWarnings })}.` : ""),
      );
      onClose();
      void navigate({ to: "/convenios", search: { tab: "lotes" } });
    },
    onError: (e) => {
      if (e instanceof ApiError && e.status === 422 && e.code) setRefusal({ code: e.code, issues: batchIssues(e.body) });
      else setError(billingErrorMessage(t, e));
    },
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    setRefusal(null);
    setError(null);
    if (valid) generate.mutate();
  };

  return (
    <Modal
      title={t("billing.batches.generateTitle")}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.cancel")}
          </button>
          <button type="submit" form="batch-form" disabled={!valid || generate.isPending} className={primaryBtn}>
            {t("billing.batches.submit")}
          </button>
        </>
      }
    >
      <form id="batch-form" onSubmit={submit} className="flex flex-col gap-4 p-5">
        <p className="text-body-md text-onSurfaceVariant">{t("billing.batches.generateHint")}</p>
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("billing.batches.insurer")}
          <select className={inputClass} value={insurerId} onChange={(e) => setInsurerId(e.target.value)}>
            <option value="">{t("billing.plans.pickInsurer")}</option>
            {(insurers.data ?? [])
              .filter((i) => !i.archivedAt)
              .map((i) => (
                <option key={i.id} value={i.id}>
                  {i.name}
                </option>
              ))}
          </select>
        </label>
        <div className="grid gap-4 sm:grid-cols-2">
          <FormField label={t("billing.batches.from")} type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
          <FormField label={t("billing.batches.to")} type="date" value={to} onChange={(e) => setTo(e.target.value)} />
        </div>
        {refusal && (
          <div role="alert" className="rounded-radii-md border border-error p-4 flex flex-col gap-2">
            <p className="text-label-lg text-error">{t("billing.batches.refusedTitle")}</p>
            <p className="text-body-md text-onSurface">{t(`billing.batches.reason.${refusal.code}`, { defaultValue: t("billing.errors.generic") })}</p>
            {refusal.issues.length > 0 && (
              <ul className="list-disc pl-5 flex flex-col gap-1">
                {refusal.issues.map((i, n) => (
                  <li key={n} className="text-body-md text-onSurface">
                    <span className="text-label-lg">{tissPathLabel(i.path)}</span>
                    {i.message && <span className="block text-body-sm text-onSurfaceVariant wrap-break-word">{i.message}</span>}
                  </li>
                ))}
              </ul>
            )}
            <p className="text-body-sm text-onSurfaceVariant">{t("billing.batches.refusedHint")}</p>
            <div className="flex flex-wrap gap-3">
              <Link to="/account/profile" className="text-label-lg text-primary hover:underline" onClick={onClose}>
                {t("billing.batches.fixProfile")}
              </Link>
              <Link to="/settings" search={{ tab: "geral" }} className="text-label-lg text-primary hover:underline" onClick={onClose}>
                {t("billing.batches.fixInsurer")}
              </Link>
              <Link to="/convenios" search={{ tab: "prontas" }} className="text-label-lg text-primary hover:underline" onClick={onClose}>
                {t("billing.batches.fixGuides")}
              </Link>
            </div>
          </div>
        )}
        {error && (
          <p role="alert" className="text-body-md text-error">
            {error}
          </p>
        )}
      </form>
    </Modal>
  );
}
