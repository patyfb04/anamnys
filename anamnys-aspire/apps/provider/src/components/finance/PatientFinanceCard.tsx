import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Wallet } from "lucide-react";
import { useFinanceMonth } from "@anamnys/shared/api/finance";
import { formatBRL } from "@anamnys/shared/lib/money";
import DetailCard from "@/components/patients/detail/DetailCard";
import { currentMonth } from "./financeUi";
import PendingList from "./PendingList";

// Patient page -> "Financeiro": all the patient's particular sessions still to receive, of any month (the finance list,
// filtered). The month only feeds the endpoint's month totals, which the card does not show.
export default function PatientFinanceCard({ patientId, readOnly }: { patientId: string; readOnly?: boolean }) {
  const { t } = useTranslation();
  const [month] = useState(currentMonth);
  const query = useFinanceMonth(month, patientId);
  const pending = query.data?.pending.filter((p) => p.patientId === patientId) ?? [];

  return (
    <DetailCard title={t("finance.card.title")} icon={<Wallet size={20} />}>
      {query.isError ? (
        <p className="text-body-md text-error">{t("finance.loadFailed")}</p>
      ) : query.isPending ? (
        <p className="text-body-md text-onSurfaceVariant">{t("finance.loading")}</p>
      ) : (
        <div className="flex flex-col gap-3">
          {pending.length > 0 && (
            <p className="text-label-lg text-onSurface">{t("finance.card.total", { value: formatBRL(query.data.totals.pendingAllCents) })}</p>
          )}
          <PendingList pending={pending} readOnly={readOnly} hidePatientNames stale={query.isPlaceholderData} emptyText={t("finance.card.empty")} />
        </div>
      )}
    </DetailCard>
  );
}
