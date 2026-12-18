import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { toast } from "@anamnys/shared/ui/Toaster";
import { ApiError } from "@anamnys/shared/api/client";
import { accessLogRootKey, appointmentHistoryRootKey } from "@anamnys/shared/api/accessLog";
import { financeApi } from "@anamnys/shared/api/finance";
import { patientsApi } from "@anamnys/shared/api/patients";
import Modal from "@/components/patients/Modal";
import { downloadBlob, financeErrorMessage, primaryBtn, secondaryBtn } from "./financeUi";
import { todayIso } from "@/components/patients/format";

interface Props {
  appointmentIds: string[];
  patientId: string;
  archived?: boolean;
  onClose: () => void;
}

// Comprovante de pagamento for paid particular sessions of one patient: "Baixar PDF" or "Enviar por e-mail" (after a
// confirmation that names the address). The file name carries only the date, never the patient.
export default function ComprovanteDialog({ appointmentIds, patientId, archived, onClose }: Props) {
  const { t } = useTranslation();
  // Shared with the patient page; the address is named in the confirmation and its absence disables sending.
  const patient = useQuery({ queryKey: ["patient", patientId], queryFn: () => patientsApi.get(patientId) });
  const email = patient.data?.contactEmail;
  const queryClient = useQueryClient();
  const noEmail = patient.isSuccess && !email;
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);

  const download = async () => {
    setBusy(true);
    try {
      downloadBlob(await financeApi.comprovantePdf(appointmentIds), `comprovante-${todayIso()}.pdf`);
      onClose();
    } catch {
      toast.error(t("finance.comprovante.downloadFailed"));
      setBusy(false);
    }
  };

  const send = async () => {
    setBusy(true);
    try {
      await financeApi.comprovanteEmail(appointmentIds);
      void queryClient.invalidateQueries({ queryKey: appointmentHistoryRootKey });
      void queryClient.invalidateQueries({ queryKey: accessLogRootKey });
      toast.success(t("finance.comprovante.sent"));
      onClose();
    } catch (e) {
      const code = e instanceof ApiError ? e.code : undefined;
      toast.error(
        code === "no_email" ? t("finance.comprovante.noEmail") : code === "archived" ? financeErrorMessage(t, e) : t("finance.comprovante.emailFailed"),
      );
      setBusy(false);
      setConfirming(false);
    }
  };

  return (
    <Modal
      title={t("finance.comprovante.title")}
      onClose={onClose}
      footer={
        confirming ? (
          <>
            <button type="button" className={secondaryBtn} disabled={busy} onClick={() => setConfirming(false)}>{t("finance.comprovante.back")}</button>
            <button type="button" className={primaryBtn} disabled={busy} onClick={() => void send()}>{t("finance.comprovante.send")}</button>
          </>
        ) : (
          <button type="button" className={secondaryBtn} onClick={onClose}>{t("common.cancel")}</button>
        )
      }
    >
      <div className="flex flex-col gap-4 p-5">
        {confirming ? (
          <p className="text-body-md text-onSurface">{t("finance.comprovante.confirmEmail", { email })}</p>
        ) : (
          <>
            <button type="button" className={primaryBtn} disabled={busy} onClick={() => void download()}>{t("finance.comprovante.download")}</button>
            <button type="button" className={secondaryBtn} disabled={busy || !email || archived} onClick={() => setConfirming(true)}>
              {t("finance.comprovante.email")}
            </button>
            {archived ? (
              <p className="text-label-md text-onSurfaceVariant">{t("finance.comprovante.archived")}</p>
            ) : (
              noEmail && <p className="text-label-md text-onSurfaceVariant">{t("finance.comprovante.noEmail")}</p>
            )}
          </>
        )}
      </div>
    </Modal>
  );
}
