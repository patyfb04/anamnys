import { useEffect, useRef, useState, type FormEvent } from "react";
import { createFileRoute, Link } from "@tanstack/react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { ApiError } from "@anamnys/shared/api/client";
import {
  billingApi,
  authorizationsKey,
  guidesKey,
  missingFieldsOf,
  patientAuthorizationsKey,
  plansKey,
  pricesKey,
  warningsOf,
  type GuideDetail,
  type GuideInput,
} from "@anamnys/shared/api/billing";
import { checkMessage, sameWarnings } from "@anamnys/shared/lib/checkFormat";
import { brlInput, formatBrl, isValidCid10, normalizeCid10, parseBrl, priceOn } from "@anamnys/shared/lib/billingFormat";
import { balanceOfLinked } from "@anamnys/shared/lib/authorizationFormat";
import { toast } from "@anamnys/shared/ui/Toaster";
import FormField, { inputClass } from "@/components/patients/FormField";
import MissingFieldsList from "@/components/billing/MissingFieldsList";
import { billingErrorMessage } from "@/components/billing/errors";
import { useProcedures } from "@/components/billing/useProcedures";
import ReturnSection from "@/components/billing/ReturnSection";
import { guideStatusLabel } from "@/components/billing/denialUi";

export const Route = createFileRoute("/_app/convenios/$guideId")({ component: GuidePage });

const guideKey = (id: string) => ["tiss-guide", id] as const;
const today = () => new Date().toLocaleDateString("sv-SE");

function GuidePage() {
  const { t } = useTranslation();
  const { guideId } = Route.useParams();
  const guide = useQuery({ queryKey: guideKey(guideId), queryFn: () => billingApi.guide(guideId) });

  return (
    <div className="p-4 md:p-8 flex flex-col gap-6 max-w-3xl">
      <Link to="/convenios" className="text-label-lg text-primary hover:underline">
        {t("billing.guides.back")}
      </Link>
      {guide.isError ? (
        <p className="text-body-md text-error">{t("billing.guides.loadFailed")}</p>
      ) : guide.data ? (
        <GuideForm key={`${guide.data.id}-${guide.data.status}`} guide={guide.data} />
      ) : null}
    </div>
  );
}

function GuideForm({ guide }: { guide: GuideDetail }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const editable = guide.status === "draft";
  const plans = useQuery({ queryKey: plansKey(guide.patientId), queryFn: () => billingApi.plans(guide.patientId) });
  const { procedures, needsProfile } = useProcedures();

  const [planId, setPlanId] = useState(guide.patientPlanId);
  const [procedure, setProcedure] = useState(guide.procedureCode ?? "");
  const [date, setDate] = useState(guide.serviceDate);
  const [duration, setDuration] = useState(guide.durationMinutes?.toString() ?? "");
  const [quantity, setQuantity] = useState(String(guide.quantity));
  const [value, setValue] = useState(brlInput(guide.unitValue));
  const [authNumber, setAuthNumber] = useState(guide.authorizationNumber ?? "");
  const [authDate, setAuthDate] = useState(guide.authorizationDate ?? "");
  const [cid, setCid] = useState(guide.cid10 ?? "");
  // The authorization link: authorizationId is sent only once the provider changed it (absent keeps the link, null unlinks).
  const [authId, setAuthId] = useState<string | null>(guide.authorizationId);
  const [linkChanged, setLinkChanged] = useState(false);
  const [linkError, setLinkError] = useState(false);
  const authorizations = useQuery({
    queryKey: patientAuthorizationsKey(guide.patientId),
    queryFn: () => billingApi.patientAuthorizations(guide.patientId),
    enabled: editable || guide.authorizationId !== null,
  });
  const candidates = (authorizations.data ?? []).filter(
    (a) =>
      a.id === authId ||
      (a.patientPlanId === planId && a.procedureCode === procedure && a.validFrom <= date && date <= a.validUntil && a.balance > 0),
  );
  const linked = (authorizations.data ?? []).find((a) => a.id === authId) ?? null;
  const linkedBalance = authId === null ? null : !linkChanged ? guide.authorizationBalance : linked?.balance ?? null;
  const insurerId = (plans.data ?? []).find((p) => p.id === planId)?.insurerId ?? guide.insurerId;
  const insurerName = (plans.data ?? []).find((p) => p.id === planId)?.insurerName ?? guide.insurerName;
  const prices = useQuery({
    queryKey: pricesKey(insurerId),
    queryFn: () => billingApi.prices(insurerId),
    enabled: editable,
  });
  const tablePrice = procedure && prices.data ? priceOn(prices.data, procedure, date)?.unitValue ?? null : null;
  // True while the value on screen came from the price table, so a new procedure or date may replace it.
  const autoFilled = useRef(false);
  const [missing, setMissing] = useState<string[]>([]);
  const [error, setError] = useState<string | null>(null);

  const qty = Number(quantity);
  const dur = duration === "" ? null : Number(duration);
  const unit = value.trim() === "" ? null : parseBrl(value);
  const cidOk = cid.trim() === "" || isValidCid10(cid);
  const authOk = (authNumber.trim() === "") === (authDate === "");
  const valid =
    Number.isInteger(qty) && qty >= 1 && qty <= 99 &&
    (dur === null || (Number.isInteger(dur) && dur >= 1 && dur <= 1440)) &&
    (value.trim() === "" || unit !== null) &&
    date !== "" && date <= today() &&
    cidOk && authOk && planId !== "";

  const input = (): GuideInput => ({
    patientPlanId: planId,
    procedureCode: procedure || null,
    serviceDate: date,
    durationMinutes: dur,
    quantity: qty,
    unitValue: unit,
    cid10: normalizeCid10(cid),
    authorizationNumber: authNumber.trim() || null,
    authorizationDate: authDate || null,
    ...(linkChanged ? { authorizationId: authId } : {}),
  });

  const chooseAuthorization = (id: string | null) => {
    setLinkChanged(true);
    setLinkError(false);
    setError(null);
    setAuthId(id);
    if (id === null) toast.message(t("billing.guides.authorizationUnlinked"));
    const a = id === null ? null : (authorizations.data ?? []).find((x) => x.id === id);
    if (a) {
      setAuthNumber(a.number);
      setAuthDate(a.authorizationDate);
    }
  };

  useEffect(() => {
    if (!editable || tablePrice === null) return;
    if (value.trim() === "" || autoFilled.current) {
      setValue(brlInput(tablePrice));
      autoFilled.current = true;
    }
    // Only a new table price (procedure, date, plan or loaded prices) may refill; typing must not.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tablePrice, editable]);

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: guideKey(guide.id) });
    await queryClient.invalidateQueries({ queryKey: guidesKey });
    await queryClient.invalidateQueries({ queryKey: authorizationsKey });
    await queryClient.invalidateQueries({ queryKey: plansKey(guide.patientId) });
  };

  const save = useMutation({
    mutationFn: () => billingApi.saveGuide(guide.id, input()),
    onSuccess: async () => {
      setMissing([]);
      setLinkChanged(false);
      toast.success(t("billing.guides.saved"));
      await refresh();
    },
    onError: (e) => onSaveError(e),
  });

  const onSaveError = (e: unknown) => {
    setLinkError(e instanceof ApiError && (e.code === "authorization_out_of_validity" || e.code === "authorization_mismatch"));
    setError(billingErrorMessage(t, e));
  };

  // Saves what is on screen first, so the server checks what the provider sees.
  const ready = useMutation({
    mutationFn: async () => {
      const saved = await billingApi.saveGuide(guide.id, input());
      // Acknowledge only the warnings the provider saw: if saving changed which ones are pending, the server lists them (409) first.
      const acknowledge = guide.pendingWarnings > 0 && sameWarnings(saved.warnings, guide.warnings);
      return billingApi.markReady(guide.id, acknowledge);
    },
    onSuccess: async () => {
      toast.success(t("billing.guides.markedReady"));
      await refresh();
    },
    onError: async (e) => {
      if (e instanceof ApiError && e.code === "missing_fields") setMissing(missingFieldsOf(e.body));
      else if (e instanceof ApiError && e.code === "warnings_pending") {
        setError(warningsOf(e.body).length > 0 ? t("billing.checks.pendingNotice") : billingErrorMessage(t, e));
      } else onSaveError(e);
      await refresh();
    },
  });

  const draft = useMutation({
    mutationFn: () => billingApi.backToDraft(guide.id),
    onSuccess: async () => {
      toast.success(t("billing.guides.backedToDraft"));
      await refresh();
    },
    onError: (e) => setError(billingErrorMessage(t, e)),
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    if (valid) save.mutate();
  };
  const busy = save.isPending || ready.isPending || draft.isPending;
  const total = unit !== null && Number.isInteger(qty) ? unit * qty : null;

  return (
    // The return section opens its own dialog with its own <form>: it must sit outside the guide's form, or the
    // dialog's submit would also submit (and reload) the guide form.
    <div className="flex flex-col gap-4">
      <div>
        <h1 className="text-headline-sm text-onSurface">{t("billing.guides.editTitle")}</h1>
        <p className="text-body-md text-onSurfaceVariant">
          {guide.guideNumber ? t("billing.guides.number", { number: guide.guideNumber }) : t("billing.guides.noNumber")} ·{" "}
          {guideStatusLabel(t, guide.status, guide.denials.length)} · {t("billing.guides.patient")}: {guide.patientName} ·{" "}
          {t("billing.guides.insurer")}: {guide.insurerName}
        </p>
        <Link to="/notes/$noteId" params={{ noteId: guide.noteId }} className="text-label-lg text-primary hover:underline">
          {t("billing.guides.viewNote")}
        </Link>
      </div>
      {!editable && (
        <p className="text-body-md text-onSurfaceVariant">
          {guide.status === "ready" ? t("billing.guides.readOnly") : t("billing.guides.submittedReadOnly")}
        </p>
      )}
      {(guide.status === "submitted" || guide.status === "paid" || guide.status === "denied") && <ReturnSection guide={guide} />}
      <form onSubmit={submit} className="flex flex-col gap-4">
      <MissingFieldsList codes={missing} patientId={guide.patientId} />
      {guide.warnings.length > 0 && (
        <section className="rounded-radii-md border border-outlineVariant bg-surfaceContainerLowest p-4 flex flex-col gap-2">
          <h2 className="text-label-lg text-onSurface">{t("billing.checks.warningsTitle")}</h2>
          <p className="text-body-sm text-onSurfaceVariant">{t("billing.checks.warningsHint")}</p>
          <ul className="list-disc pl-5 flex flex-col gap-1">
            {guide.warnings.map((w) => (
              <li key={w.ruleKey} className={w.dismissed ? "text-body-md text-onSurfaceVariant" : "text-body-md text-onSurface"}>
                {checkMessage(w.ruleKey, w.params, { insurer: guide.insurerName, code: guide.procedureCode })}
                {w.dismissed && <span className="ml-2 text-label-md">({t("billing.checks.dismissed")})</span>}
              </li>
            ))}
          </ul>
        </section>
      )}
      <fieldset disabled={!editable || busy} className="flex flex-col gap-4 border-0 p-0 m-0 min-w-0">
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("billing.guides.plan")}
          <select className={inputClass} value={planId} onChange={(e) => setPlanId(e.target.value)}>
            {!(plans.data ?? []).some((p) => p.id === planId) && (
              <option value={planId}>{t("billing.guides.planLabel", { insurer: guide.insurerName, card: guide.plan.cardNumber })}</option>
            )}
            {(plans.data ?? []).map((p) => (
              <option key={p.id} value={p.id} disabled={p.insurerArchived && p.id !== guide.patientPlanId}>
                {t("billing.guides.planLabel", { insurer: p.insurerName, card: p.cardNumber })}
              </option>
            ))}
          </select>
        </label>
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("billing.guides.procedureField")}
          {needsProfile && <span className="text-error">{t("billing.profileCouncilHint")}</span>}
          <select className={inputClass} value={procedure} onChange={(e) => setProcedure(e.target.value)}>
            <option value="">{t("billing.guides.pickProcedure")}</option>
            {procedure && !procedures.some((p) => p.code === procedure) && <option value={procedure}>{procedure}</option>}
            {procedures.map((p) => (
              <option key={p.code} value={p.code}>
                {p.code} · {p.description}
              </option>
            ))}
          </select>
        </label>
        <div className="grid gap-4 sm:grid-cols-3">
          <FormField label={t("billing.guides.serviceDate")} type="date" max={today()} value={date} onChange={(e) => setDate(e.target.value)} />
          <FormField label={t("billing.guides.duration")} inputMode="numeric" value={duration} onChange={(e) => setDuration(e.target.value)} />
          <FormField label={t("billing.guides.quantity")} inputMode="numeric" value={quantity} onChange={(e) => setQuantity(e.target.value)} />
        </div>
        <div className="flex flex-col gap-1">
          <FormField
            label={t("billing.guides.unitValue")}
            inputMode="decimal"
            value={value}
            onChange={(e) => {
              autoFilled.current = false;
              setValue(e.target.value);
            }}
            error={value.trim() === "" || unit !== null ? undefined : [t("billing.guides.valueInvalid")]}
          />
          {editable && guide.suggestedUnitValue !== null && guide.suggestedUnitValue !== unit && (
            <p className="text-body-sm text-onSurfaceVariant">
              {t("billing.guides.suggestedValue", { value: formatBrl(guide.suggestedUnitValue) })}{" "}
              <button type="button" className="text-primary hover:underline" onClick={() => setValue(brlInput(guide.suggestedUnitValue))}>
                {t("billing.guides.useSuggested")}
              </button>
            </p>
          )}
          {editable && tablePrice !== null && tablePrice !== unit && (
            <p className="text-body-sm text-onSurfaceVariant">
              <button
                type="button"
                className="text-primary hover:underline"
                onClick={() => {
                  autoFilled.current = true;
                  setValue(brlInput(tablePrice));
                }}
              >
                {t("billing.guides.useTableValue")}
              </button>
            </p>
          )}
          {editable && procedure && prices.data && tablePrice === null && (
            <p className="text-body-sm text-onSurfaceVariant">
              {t("billing.guides.noTableValue", { code: procedure, insurer: insurerName, date: date.split("-").reverse().join("/") })}{" "}
              <Link to="/settings" search={{ tab: "geral" }} className="text-primary hover:underline">
                {t("billing.guides.noTableValueLink")}
              </Link>
            </p>
          )}
          {total !== null && <p className="text-body-sm text-onSurface">{t("billing.guides.totalValue", { value: formatBrl(total) })}</p>}
        </div>
        {(editable ? candidates.length > 0 || authId !== null : authId !== null) && (
          <div className="flex flex-col gap-1">
            <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
              {t("billing.guides.authorizationSelect")}
              <select className={inputClass} value={authId ?? ""} onChange={(e) => chooseAuthorization(e.target.value || null)}>
                <option value="">{t("billing.guides.authorizationNone")}</option>
                {authId !== null && !candidates.some((a) => a.id === authId) && <option value={authId}>{linked ? `${linked.number} · ${linked.procedureCode} · ${linked.validFrom.split("-").reverse().join("/")} – ${linked.validUntil.split("-").reverse().join("/")}` : guide.authorizationNumber ?? ""}</option>}
                {candidates.map((a) => (
                  <option key={a.id} value={a.id}>
                    {t("billing.guides.authorizationOption", { number: a.number, balance: balanceOfLinked(a.balance), date: a.validUntil.split("-").reverse().join("/") })}
                  </option>
                ))}
              </select>
            </label>
            {linkedBalance !== null && <p className="text-body-sm text-onSurface">{balanceOfLinked(linkedBalance)}</p>}
            {authId !== null && editable && (
              <p className="text-body-sm text-onSurfaceVariant">
                {t("billing.guides.authorizationLinked")}{" "}
                <button type="button" className="text-primary hover:underline" onClick={() => chooseAuthorization(null)}>
                  {t("billing.guides.authorizationUnlink")}
                </button>
              </p>
            )}
          </div>
        )}
        <div className="grid gap-4 sm:grid-cols-2">
          <FormField
            label={t("billing.guides.authorizationNumber")}
            maxLength={20}
            value={authNumber}
            readOnly={authId !== null}
            onChange={(e) => setAuthNumber(e.target.value)}
          />
          <FormField
            label={t("billing.guides.authorizationDate")}
            type="date"
            max={today()}
            readOnly={authId !== null}
            value={authDate}
            onChange={(e) => setAuthDate(e.target.value)}
            error={authOk ? undefined : [authNumber.trim() === "" ? t("billing.guides.authorizationNumberRequired") : t("billing.guides.authorizationDateRequired")]}
          />
        </div>
        <div className="flex flex-col gap-1">
          <FormField
            label={t("billing.guides.cid10")}
            maxLength={6}
            value={cid}
            onChange={(e) => setCid(e.target.value)}
            error={cidOk ? undefined : [t("billing.guides.cid10Invalid")]}
          />
          <p className="text-body-sm text-onSurfaceVariant">{t("billing.guides.cid10Note")}</p>
        </div>
      </fieldset>
      {error && (
        <p role="alert" className="text-body-md text-error">
          {error}
          {linkError && authId !== null && (
            <>
              {" "}
              <button type="button" className="text-primary hover:underline" onClick={() => chooseAuthorization(null)}>
                {t("billing.guides.authorizationUnlink")}
              </button>
            </>
          )}
        </p>
      )}
      <div className="flex flex-wrap gap-2">
        {editable ? (
          <>
            <button
              type="submit"
              disabled={!valid || busy}
              className="px-4 py-2 rounded-radii-md border border-outlineVariant text-label-lg text-onSurface disabled:opacity-50"
            >
              {t("billing.guides.save")}
            </button>
            <button
              type="button"
              disabled={!valid || busy}
              onClick={() => {
                setError(null);
                setMissing([]);
                ready.mutate();
              }}
              className="px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50"
            >
              {guide.pendingWarnings > 0 ? t("billing.checks.acknowledgeReady") : t("billing.guides.markReady")}
            </button>
          </>
        ) : (
          guide.status === "ready" &&
          !guide.batchId && (
            <button
              type="button"
              disabled={busy}
              onClick={() => {
                setError(null);
                draft.mutate();
              }}
              className="px-4 py-2 rounded-radii-md border border-outlineVariant text-label-lg text-onSurface disabled:opacity-50"
            >
              {t("billing.guides.backToDraft")}
            </button>
          )
        )}
      </div>
      </form>
    </div>
  );
}
