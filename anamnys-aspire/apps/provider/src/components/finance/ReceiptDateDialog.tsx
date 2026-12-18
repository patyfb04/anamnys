import { useState } from "react";
import { useTranslation } from "react-i18next";
import Modal from "@/components/patients/Modal";
import FormField from "@/components/patients/FormField";
import { todayIso } from "@/components/patients/format";
import { primaryBtn, secondaryBtn } from "./financeUi";

interface Props {
  // How many receipts are being marked: 1 for a single session.
  count: number;
  busy?: boolean;
  onConfirm: (issuedOn: string) => void;
  onClose: () => void;
}

// The Receita Saúde issue date (default today) for one session or a selection.
export default function ReceiptDateDialog({ count, busy, onConfirm, onClose }: Props) {
  const { t } = useTranslation();
  const [issuedOn, setIssuedOn] = useState(todayIso());

  return (
    <Modal
      title={t("finance.receipt.dialogTitleBulk", { count })}
      onClose={onClose}
      footer={
        <>
          <button type="button" className={secondaryBtn} onClick={onClose}>{t("common.cancel")}</button>
          <button type="button" className={primaryBtn} disabled={busy || !issuedOn} onClick={() => onConfirm(issuedOn)}>
            {t("finance.receipt.confirm")}
          </button>
        </>
      }
    >
      <div className="p-5">
        <FormField label={t("finance.receipt.issuedDate")} type="date" value={issuedOn} max={todayIso()} onChange={(e) => setIssuedOn(e.target.value)} />
      </div>
    </Modal>
  );
}
