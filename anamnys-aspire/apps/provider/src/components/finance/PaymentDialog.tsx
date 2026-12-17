import { useState } from "react";
import { useTranslation } from "react-i18next";
import { PAYMENT_METHODS, type PaymentMethod } from "@anamnys/shared/api/finance";
import Modal from "@/components/patients/Modal";
import FormField, { inputClass } from "@/components/patients/FormField";
import { todayIso } from "@/components/patients/format";
import { primaryBtn, secondaryBtn } from "./financeUi";

interface Props {
  // How many sessions are being marked: 1 for a single session.
  count: number;
  busy?: boolean;
  onConfirm: (paidOn: string, method: PaymentMethod) => void;
  onClose: () => void;
}

// One date (default today) and one method (default Pix); used for a single session and for the bulk action.
export default function PaymentDialog({ count, busy, onConfirm, onClose }: Props) {
  const { t } = useTranslation();
  const [paidOn, setPaidOn] = useState(todayIso());
  const [method, setMethod] = useState<PaymentMethod>("pix");

  return (
    <Modal
      title={count > 1 ? t("finance.dialog.titleBulk", { count }) : t("finance.dialog.title")}
      onClose={onClose}
      footer={
        <>
          <button type="button" className={secondaryBtn} onClick={onClose}>{t("common.cancel")}</button>
          <button type="button" className={primaryBtn} disabled={busy || !paidOn} onClick={() => onConfirm(paidOn, method)}>
            {t("finance.dialog.confirm")}
          </button>
        </>
      }
    >
      <div className="flex flex-col gap-4 p-5">
        <FormField label={t("finance.dialog.paidOn")} type="date" value={paidOn} max={todayIso()} onChange={(e) => setPaidOn(e.target.value)} />
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("finance.dialog.method")}
          <select className={inputClass} value={method} onChange={(e) => setMethod(e.target.value as PaymentMethod)}>
            {PAYMENT_METHODS.map((m) => (
              <option key={m} value={m}>{t(`finance.method.${m}`)}</option>
            ))}
          </select>
        </label>
      </div>
    </Modal>
  );
}
