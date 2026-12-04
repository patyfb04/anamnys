import { useEffect, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { billingApi } from "@anamnys/shared/api/billing";
import { inputClass } from "@/components/patients/FormField";

interface Props {
  code: string;
  description: string;
  onPick: (code: string, description: string) => void;
}

// Search the TUSS Table 38 by code or text; the picked reason shows as "code · description" until changed.
export default function ReasonPicker({ code, description, onPick }: Props) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const [debounced, setDebounced] = useState("");
  useEffect(() => {
    const id = window.setTimeout(() => setDebounced(text.trim()), 250);
    return () => window.clearTimeout(id);
  }, [text]);
  const results = useQuery({
    queryKey: ["denial-reasons", debounced],
    queryFn: () => billingApi.denialReasons(debounced),
    enabled: code === "",
    staleTime: 5 * 60_000,
  });

  if (code !== "") {
    return (
      <div className="flex flex-wrap items-center gap-2 text-body-md text-onSurface">
        <span className="wrap-break-word min-w-0">
          {code} · {description}
        </span>
        <button
          type="button"
          className="text-label-md text-primary hover:underline"
          onClick={() => {
            onPick("", "");
            setText("");
          }}
        >
          {t("billing.denials.return.reasonChange")}
        </button>
      </div>
    );
  }
  const items = results.data ?? [];
  return (
    <div className="flex flex-col gap-1">
      <input
        className={inputClass}
        value={text}
        placeholder={t("billing.denials.return.reasonPlaceholder")}
        aria-label={t("billing.denials.return.reason")}
        onChange={(e) => setText(e.target.value)}
      />
      {results.isSuccess && items.length === 0 && (
        <p className="text-body-sm text-onSurfaceVariant">{t("billing.denials.return.reasonNone")}</p>
      )}
      {items.length > 0 && (
        <ul className="max-h-48 overflow-y-auto rounded-radii-md border border-outlineVariant bg-surfaceContainerLowest divide-y divide-outlineVariant">
          {items.map((r) => (
            <li key={r.code}>
              <button
                type="button"
                className="w-full text-left px-3 py-2 text-body-sm text-onSurface hover:bg-pastelLavender"
                onClick={() => onPick(r.code, r.description)}
              >
                {r.code} · {r.description}
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
