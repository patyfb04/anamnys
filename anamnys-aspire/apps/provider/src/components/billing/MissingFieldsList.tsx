import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { missingFieldFix, missingFieldMessage, type MissingFix } from "@anamnys/shared/lib/billingFormat";

// What "Marcar como pronta" refused: each missing-field code as a plain Portuguese sentence with a link to where it is fixed.
export default function MissingFieldsList({ codes, patientId }: { codes: string[]; patientId: string }) {
  const { t } = useTranslation();
  const link = (fix: MissingFix) => {
    const cls = "text-primary hover:underline";
    switch (fix) {
      case "profile":
        return (
          <Link to="/account/profile" className={cls}>
            {t("billing.guides.fixProfile")}
          </Link>
        );
      case "insurer":
        return (
          <Link to="/settings" search={{ tab: "geral" }} className={cls}>
            {t("billing.guides.fixInsurer")}
          </Link>
        );
      case "plan":
        return (
          <Link to="/patients/$patientId" params={{ patientId }} search={{ tab: "financeiro" }} className={cls}>
            {t("billing.guides.fixPlan")}
          </Link>
        );
      default:
        return <span className="text-onSurfaceVariant">{t("billing.guides.fixGuide")}</span>;
    }
  };

  if (codes.length === 0) return null;
  return (
    <div role="alert" className="rounded-radii-md border border-error p-4">
      <p className="text-label-lg text-error">{t("billing.guides.pendingTitle")}</p>
      <ul className="mt-2 flex flex-col gap-2">
        {codes.map((code) => (
          <li key={code} className="text-body-md text-onSurface">
            {missingFieldMessage(code)} {link(missingFieldFix(code))}
          </li>
        ))}
      </ul>
    </div>
  );
}
