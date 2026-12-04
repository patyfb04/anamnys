import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { billingApi, denialReportKey, insurersKey } from "@anamnys/shared/api/billing";
import { formatBrl } from "@anamnys/shared/lib/billingFormat";
import { percentText } from "@anamnys/shared/lib/denialFormat";
import FormField, { inputClass } from "@/components/patients/FormField";
import { useProcedures } from "@/components/billing/useProcedures";
import { dayText } from "@/components/billing/denialUi";

const th = "text-left text-label-md text-onSurfaceVariant px-2 py-2 whitespace-nowrap";
const td = "px-2 py-2 text-body-sm text-onSurface";
const num = "text-right";

// Convênios > Glosas: most frequent reasons, totals per insurer and the appeals still to work.
export default function DenialReportTab() {
  const { t } = useTranslation();
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [insurerId, setInsurerId] = useState("");
  const [procedureCode, setProcedureCode] = useState("");
  const insurers = useQuery({ queryKey: insurersKey, queryFn: billingApi.insurers });
  const { procedures } = useProcedures();
  const filter = {
    ...(from ? { from } : {}),
    ...(to ? { to } : {}),
    ...(insurerId ? { insurerId } : {}),
    ...(procedureCode ? { procedureCode } : {}),
  };
  const rangeOk = from === "" || to === "" || from <= to;
  const report = useQuery({
    queryKey: [...denialReportKey, filter],
    queryFn: () => billingApi.denialReport(filter),
    enabled: rangeOk,
  });
  const data = report.data;

  return (
    <div className="flex flex-col gap-6">
      <p className="text-body-md text-onSurfaceVariant">{t("billing.denials.report.subtitle")}</p>
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <FormField label={t("billing.denials.report.from")} type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
        <FormField label={t("billing.denials.report.to")} type="date" value={to} onChange={(e) => setTo(e.target.value)} />
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("billing.denials.report.insurer")}
          <select className={inputClass} value={insurerId} onChange={(e) => setInsurerId(e.target.value)}>
            <option value="">{t("billing.denials.report.allInsurers")}</option>
            {(insurers.data ?? []).map((i) => (
              <option key={i.id} value={i.id}>
                {i.name}
              </option>
            ))}
          </select>
        </label>
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("billing.denials.report.procedure")}
          <select className={inputClass} value={procedureCode} onChange={(e) => setProcedureCode(e.target.value)}>
            <option value="">{t("billing.denials.report.procedureAll")}</option>
            {procedures.map((p) => (
              <option key={p.code} value={p.code}>
                {p.code} · {p.description}
              </option>
            ))}
          </select>
        </label>
      </div>
      {!rangeOk ? (
        <p className="text-body-md text-error">{t("billing.denials.errors.invalid_range")}</p>
      ) : report.isError ? (
        <p className="text-body-md text-error">{t("billing.denials.report.loadFailed")}</p>
      ) : !data ? null : (
        <>
          <section className="flex flex-col gap-2">
            <h2 className="text-label-lg text-onSurface">{t("billing.denials.report.topTitle")}</h2>
            {data.topReasons.length === 0 ? (
              <p className="text-body-md text-onSurfaceVariant">{t("billing.denials.report.topEmpty")}</p>
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full">
                  <thead>
                    <tr>
                      <th className={th}>{t("billing.denials.report.code")}</th>
                      <th className={th}>{t("billing.denials.report.description")}</th>
                      <th className={`${th} ${num}`}>{t("billing.denials.report.count")}</th>
                      <th className={`${th} ${num}`}>{t("billing.denials.report.amountDenied")}</th>
                      <th className={`${th} ${num}`}>{t("billing.denials.report.amountRecovered")}</th>
                      <th className={`${th} ${num}`}>{t("billing.denials.report.recoveryRate")}</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-outlineVariant">
                    {data.topReasons.map((r) => (
                      <tr key={r.code}>
                        <td className={td}>{r.code}</td>
                        <td className={td}>{r.description}</td>
                        <td className={`${td} ${num}`}>{r.count}</td>
                        <td className={`${td} ${num}`}>{formatBrl(r.amountDenied)}</td>
                        <td className={`${td} ${num}`}>{formatBrl(r.amountRecovered)}</td>
                        <td className={`${td} ${num}`}>{percentText(r.recoveryRate)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
          <section className="flex flex-col gap-2">
            <h2 className="text-label-lg text-onSurface">{t("billing.denials.report.insurerTitle")}</h2>
            {data.byInsurer.length === 0 ? (
              <p className="text-body-md text-onSurfaceVariant">{t("billing.denials.report.insurerEmpty")}</p>
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full">
                  <thead>
                    <tr>
                      <th className={th}>{t("billing.denials.report.insurer")}</th>
                      <th className={`${th} ${num}`}>{t("billing.denials.report.sent")}</th>
                      <th className={`${th} ${num}`}>{t("billing.denials.report.denied")}</th>
                      <th className={`${th} ${num}`}>{t("billing.denials.report.deniedPercent")}</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-outlineVariant">
                    {data.byInsurer.map((i) => (
                      <tr key={i.insurerId}>
                        <td className={td}>{i.name}</td>
                        <td className={`${td} ${num}`}>{formatBrl(i.sentAmount)}</td>
                        <td className={`${td} ${num}`}>{formatBrl(i.deniedAmount)}</td>
                        <td className={`${td} ${num}`}>{percentText(i.deniedPercent)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
          <section className="flex flex-col gap-2">
            <h2 className="text-label-lg text-onSurface">{t("billing.denials.report.pendingTitle")}</h2>
            {data.pendingAppeals.length === 0 ? (
              <p className="text-body-md text-onSurfaceVariant">{t("billing.denials.report.pendingEmpty")}</p>
            ) : (
              <ul className="flex flex-col divide-y divide-outlineVariant">
                {data.pendingAppeals.map((p) => (
                  <li key={p.denialId}>
                    <Link
                      to="/convenios/$guideId"
                      params={{ guideId: p.guideId }}
                      className="flex flex-wrap items-center justify-between gap-2 py-3 hover:bg-pastelLavender px-2 rounded-radii-md"
                    >
                      <div className="min-w-0">
                        <p className="text-label-lg text-onSurface">
                          {t("billing.denials.report.pendingLine", { patient: p.patientName, insurer: p.insurerName, date: dayText(p.returnedAt) })}
                        </p>
                        <p className="text-body-sm text-onSurfaceVariant wrap-break-word">
                          {p.reasonCode} · {p.reasonDescription} · {t(`billing.denials.appeal.${p.appealStatus}`)}
                          {p.appealSentAt ? ` (${dayText(p.appealSentAt)})` : ""}
                        </p>
                      </div>
                      <span className="text-label-lg text-onSurface">{formatBrl(p.amount)}</span>
                    </Link>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}
    </div>
  );
}
