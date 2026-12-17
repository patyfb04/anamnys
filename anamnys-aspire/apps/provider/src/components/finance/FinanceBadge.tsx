import { useTranslation } from "react-i18next";
import type { Appointment } from "@anamnys/shared/lib/types";
import { guideStatusLabel } from "@/components/billing/denialUi";
import type { GuideStatus } from "@anamnys/shared/api/billing";
import { isBillableSession } from "./financeUi";

const TONE: Record<string, string> = {
  paid: "bg-pastelMint text-onPastelMint",
  pending: "bg-amber-100 text-amber-900",
  exempt: "bg-surfaceContainerHighest text-onSurfaceVariant",
  convenio: "bg-pastelBlue text-onPastelBlue",
};

// Calendar card chip: green "pago", amber "a receber", grey "isento"; a convênio session shows its guide's status.
export default function FinanceBadge({ appointment: a }: { appointment: Appointment }) {
  const { t } = useTranslation();
  if (!isBillableSession(a)) return null;

  let tone: string;
  let label: string;
  if (a.billingType === "convenio") {
    tone = TONE.convenio;
    label = a.guideStatus ? guideStatusLabel(t, a.guideStatus as GuideStatus, 0) : t("finance.block.noGuide");
  } else if (a.paymentStatus) {
    tone = TONE[a.paymentStatus];
    label = t(`finance.badge.${a.paymentStatus}`);
  } else {
    return null;
  }
  return <span className={`inline-block max-w-full truncate rounded-radii-full px-2 text-label-md normal-case ${tone}`}>{label}</span>;
}
