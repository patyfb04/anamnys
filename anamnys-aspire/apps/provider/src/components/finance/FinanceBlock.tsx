import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { useFinanceMutations, type AppointmentFinance, type BillingType, type FinanceUpdate } from "@anamnys/shared/api/finance";
import type { GuideStatus } from "@anamnys/shared/api/billing";
import type { Appointment } from "@anamnys/shared/lib/types";
import { centsToInput, formatBRL, parseBRL } from "@anamnys/shared/lib/money";
import { toast } from "@anamnys/shared/ui/Toaster";
import { inputClass } from "@/components/patients/FormField";
import { formatDate } from "@/components/calendar/calendarTime";
import { guideStatusLabel } from "@/components/billing/denialUi";
import PaymentDialog from "./PaymentDialog";
import ReceiptDateDialog from "./ReceiptDateDialog";
import ComprovanteDialog from "./ComprovanteDialog";
import { financeErrorMessage, isBillableSession, secondaryBtn, primaryBtn } from "./financeUi";

type Fin = Omit<AppointmentFinance, "appointmentId">;

const fromAppointment = (a: Appointment): Fin => ({
  billingType: a.billingType ?? null,
  priceCents: a.priceCents ?? null,
  paymentStatus: a.paymentStatus ?? null,
  paidOn: a.paidOn ?? null,
  paymentMethod: a.paymentMethod ?? null,
  chargeNoShow: a.chargeNoShow ?? false,
  guideStatus: a.guideStatus ?? null,
  guideId: a.guideId ?? null,
  receiptIssuedOn: a.receiptIssuedOn ?? null,
});

// "Financeiro" block of the appointment details: a billable session's value, type and payment, and "Cobrar falta" /
// "Não cobrar" on a no-show. The details modal holds a snapshot of the appointment, so the block keeps the server's last answer.
export default function FinanceBlock({ appointment: a }: { appointment: Appointment }) {
  const { t } = useTranslation();
  const { update, chargeNoShow, setReceipt } = useFinanceMutations();
  const [fin, setFin] = useState<Fin>(() => fromAppointment(a));
  const [editingValue, setEditingValue] = useState(false);
  const [valueText, setValueText] = useState("");
  const [valueError, setValueError] = useState(false);
  const [paying, setPaying] = useState(false);
  const [markingReceipt, setMarkingReceipt] = useState(false);
  const [comprovante, setComprovante] = useState(false);
  // From the appointment list itself: no extra read of the patient.
  const archived = a.patientArchived === true;

  const noShow = a.status === "no_show";
  const billable = isBillableSession({ ...a, ...fin, chargeNoShow: fin.chargeNoShow });
  if (!billable && !noShow) return null;

  const busy = update.isPending || chargeNoShow.isPending;
  const settle = (r: AppointmentFinance, message: string) => {
    setFin({
      billingType: r.billingType,
      priceCents: r.priceCents,
      paymentStatus: r.paymentStatus,
      paidOn: r.paidOn,
      paymentMethod: r.paymentMethod,
      chargeNoShow: r.chargeNoShow,
      guideStatus: r.guideStatus,
      guideId: r.guideId,
      receiptIssuedOn: r.receiptIssuedOn,
    });
    toast.success(message);
  };
  const change = async (request: FinanceUpdate, message: string, then?: () => void) => {
    try {
      settle(await update.mutateAsync({ id: a.id, request }), message);
      then?.();
    } catch (e) {
      toast.error(financeErrorMessage(t, e));
    }
  };
  const charge = async (on: boolean) => {
    try {
      settle(await chargeNoShow.mutateAsync({ id: a.id, charge: on }), t("finance.toast.saved"));
    } catch (e) {
      toast.error(financeErrorMessage(t, e));
    }
  };

  const changeReceipt = async (issuedOn: string | null) => {
    try {
      settle(await setReceipt.mutateAsync({ id: a.id, issuedOn }), t(issuedOn ? "finance.receipt.marked" : "finance.receipt.cleared"));
      setMarkingReceipt(false);
    } catch (e) {
      toast.error(financeErrorMessage(t, e));
    }
  };

  const saveValue = () => {
    const cents = parseBRL(valueText);
    if (cents == null) {
      setValueError(true);
      return;
    }
    void change({ priceCents: cents }, t("finance.toast.saved"), () => setEditingValue(false));
  };

  const paid = fin.paymentStatus === "paid";
  const method = fin.paymentMethod ? t(`finance.method.${fin.paymentMethod}`) : "";
  const paidText = fin.paidOn
    ? method
      ? t("finance.block.paidOn", { date: formatDate(fin.paidOn), method })
      : t("finance.block.paidOnly", { date: formatDate(fin.paidOn) })
    : "";
  // The server refuses convênio on a no-show, so the type is only offered on an attended session.
  const typeSelect = !archived && !noShow && !paid && (
    <label className="flex items-center gap-2 text-label-md text-onSurfaceVariant">
      {t("finance.block.type")}
      <select
        className={`${inputClass} w-auto`}
        value={fin.billingType ?? "particular"}
        disabled={busy}
        onChange={(e) => void change({ billingType: e.target.value as BillingType }, t("finance.toast.saved"))}
      >
        <option value="particular">{t("finance.billingType.particular")}</option>
        <option value="convenio">{t("finance.billingType.convenio")}</option>
      </select>
    </label>
  );

  return (
    <section aria-label={t("finance.block.title")} className="flex flex-col gap-3 rounded-radii-lg border border-outlineVariant bg-surfaceContainerLow p-3">
      <h3 className="text-label-lg text-onSurface">{t("finance.block.title")}</h3>

      {archived && <p className="text-body-md text-onSurfaceVariant">{t("finance.block.archived")}</p>}

      {noShow && !fin.chargeNoShow && (
        <div className="flex flex-wrap items-center gap-3">
          <span className="text-body-md text-onSurfaceVariant">{t("finance.block.noShowNotCharged")}</span>
          {!archived && (
            <button type="button" className={secondaryBtn} disabled={busy} onClick={() => void charge(true)}>
              {t("finance.block.chargeNoShow")}
            </button>
          )}
        </div>
      )}

      {billable && fin.billingType === "convenio" && (
        <div className="flex flex-col gap-2 text-body-md text-onSurface">
          <span>
            {t("finance.billingType.convenio")} · {t("finance.block.guide")}:{" "}
            {fin.guideStatus ? guideStatusLabel(t, fin.guideStatus as GuideStatus, 0) : t("finance.block.noGuide")}
          </span>
          {fin.guideId ? (
            <Link to="/convenios/$guideId" params={{ guideId: fin.guideId }} className="self-start text-label-lg text-primary">
              {t("finance.convenio.openGuide")}
            </Link>
          ) : (
            <Link to="/convenios" className="self-start text-label-lg text-primary">{t("finance.block.openConvenios")}</Link>
          )}
          {typeSelect}
        </div>
      )}

      {billable && fin.billingType === "particular" && (
        <div className="flex flex-col gap-3 text-body-md text-onSurface">
          <div className="flex flex-wrap items-center gap-x-6 gap-y-2">
            <span>
              <span className="text-onSurfaceVariant">{t("finance.block.value")}: </span>
              {fin.priceCents == null ? t("finance.block.noValue") : formatBRL(fin.priceCents)}
            </span>
            <span>
              <span className="text-onSurfaceVariant">{t("finance.block.status")}: </span>
              {fin.paymentStatus ? t(`finance.status.${fin.paymentStatus}`) : ""}
              {paid && paidText && ` · ${paidText}`}
            </span>
          </div>

          {!archived && editingValue && (
            <div className="flex flex-wrap items-end gap-2">
              <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
                {t("finance.block.valueLabel")}
                <input
                  className={`${inputClass} w-40`}
                  inputMode="decimal"
                  value={valueText}
                  aria-invalid={valueError || undefined}
                  aria-describedby={valueError ? "finance-value-error" : undefined}
                  autoFocus
                  onChange={(e) => {
                    setValueText(e.target.value);
                    setValueError(false);
                  }}
                />
              </label>
              <button type="button" className={primaryBtn} disabled={busy} onClick={saveValue}>{t("finance.block.saveValue")}</button>
              <button type="button" className={secondaryBtn} onClick={() => setEditingValue(false)}>{t("common.cancel")}</button>
              {valueError && <span id="finance-value-error" className="w-full text-label-md text-error">{t("finance.errors.invalidValue")}</span>}
            </div>
          )}

          {!archived && !editingValue && !paid && fin.priceCents == null && (
            <p className="text-label-md text-onSurfaceVariant">{t("finance.block.needsValue")}</p>
          )}

          {!archived && !editingValue && (
            <div className="flex flex-wrap gap-2">
              <button
                type="button"
                className={secondaryBtn}
                disabled={busy}
                onClick={() => {
                  setValueText(centsToInput(fin.priceCents));
                  setValueError(false);
                  setEditingValue(true);
                }}
              >
                {t("finance.block.editValue")}
              </button>
              {!paid && (
                <button
                  type="button"
                  className={secondaryBtn}
                  disabled={busy || fin.priceCents == null}
                  title={fin.priceCents == null ? t("finance.block.needsValue") : undefined}
                  onClick={() => setPaying(true)}
                >
                  {t("finance.block.markPaid")}
                </button>
              )}
              {fin.paymentStatus === "pending" && (
                <button type="button" className={secondaryBtn} disabled={busy}
                  onClick={() => void change({ paymentStatus: "exempt" }, t("finance.toast.saved"))}>
                  {t("finance.block.exempt")}
                </button>
              )}
              {fin.paymentStatus !== "pending" && (
                <button type="button" className={secondaryBtn} disabled={busy}
                  onClick={() => void change({ paymentStatus: "pending" }, t("finance.toast.saved"))}>
                  {t("finance.block.backToPending")}
                </button>
              )}
              {typeSelect}
            </div>
          )}
        </div>
      )}

      {billable && fin.billingType === "particular" && paid && (
        <div className="flex flex-wrap items-center gap-3 text-body-md text-onSurface">
          <span>
            <span className="text-onSurfaceVariant">{t("finance.receipt.label")}: </span>
            {fin.receiptIssuedOn ? t("finance.receipt.issuedOn", { date: formatDate(fin.receiptIssuedOn) }) : t("finance.receipt.notIssued")}
          </span>
          {!archived && !fin.receiptIssuedOn && (
            <button type="button" className={secondaryBtn} disabled={busy || setReceipt.isPending} onClick={() => setMarkingReceipt(true)}>
              {t("finance.receipt.markIssued")}
            </button>
          )}
          {!archived && fin.receiptIssuedOn && (
            <button type="button" className={secondaryBtn} disabled={busy || setReceipt.isPending} onClick={() => void changeReceipt(null)}>
              {t("finance.receipt.undo")}
            </button>
          )}
          <button type="button" className={secondaryBtn} onClick={() => setComprovante(true)}>{t("finance.receipt.comprovante")}</button>
        </div>
      )}

      {noShow && fin.chargeNoShow && !paid && !archived && (
        <div className="flex flex-wrap items-center gap-3">
          <span className="text-body-md text-onSurfaceVariant">{t("finance.block.noShowCharged")}</span>
          <button type="button" className={secondaryBtn} disabled={busy} onClick={() => void charge(false)}>
            {t("finance.block.waiveNoShow")}
          </button>
        </div>
      )}

      {markingReceipt && (
        <ReceiptDateDialog count={1} busy={setReceipt.isPending} onClose={() => setMarkingReceipt(false)} onConfirm={(on) => void changeReceipt(on)} />
      )}
      {comprovante && <ComprovanteDialog appointmentIds={[a.id]} patientId={a.patientId} archived={archived} onClose={() => setComprovante(false)} />}

      {paying && (
        <PaymentDialog
          count={1}
          busy={update.isPending}
          onClose={() => setPaying(false)}
          onConfirm={(paidOn, paymentMethod) =>
            void change({ paymentStatus: "paid", paidOn, paymentMethod }, t("finance.toast.paid"), () => setPaying(false))
          }
        />
      )}
    </section>
  );
}
