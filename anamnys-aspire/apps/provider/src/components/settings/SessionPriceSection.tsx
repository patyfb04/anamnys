import { useEffect, useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { ApiError } from "@anamnys/shared/api/client";
import { financeApi, sessionPriceKey, useSessionPrice } from "@anamnys/shared/api/finance";
import { centsToInput, parseBRL } from "@anamnys/shared/lib/money";
import { toast } from "@anamnys/shared/ui/Toaster";
import FormField from "../patients/FormField";

// "Valor padrão da sessão": the price a particular session gets when its patient has no price of their own.
export default function SessionPriceSection() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const { data } = useSessionPrice();
  const [text, setText] = useState("");
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (data !== undefined) setText(centsToInput(data));
  }, [data]);

  const save = useMutation({
    mutationFn: () => {
      const cents = text.trim() === "" ? null : parseBRL(text);
      if (text.trim() !== "" && cents === null) throw new Error("invalid");
      return financeApi.setPrice(cents);
    },
    onSuccess: () => {
      setError(null);
      toast.success(t("settings.sessionPrice.saved"));
      void queryClient.invalidateQueries({ queryKey: sessionPriceKey });
    },
    onError: (e) => {
      if ((e instanceof Error && e.message === "invalid") || (e instanceof ApiError && e.errors?.priceCents)) {
        setError(t("settings.sessionPrice.invalid"));
      }
      else toast.error(t("settings.sessionPrice.saveFailed"));
    },
  });

  return (
    <section className="bg-surfaceContainerLowest border border-outlineVariant rounded-radii-md p-6 flex flex-col gap-4">
      <div>
        <h2 className="text-title-md text-onSurface">{t("settings.sessionPrice.title")}</h2>
        <p className="text-body-md text-onSurfaceVariant">{t("settings.sessionPrice.description")}</p>
      </div>
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <div className="flex flex-col gap-1">
          <FormField
            label={t("settings.sessionPrice.label")}
            inputMode="decimal"
            value={text}
            error={error ? [error] : undefined}
            onChange={(e) => {
              setText(e.target.value);
              setError(null);
            }}
            className="w-48"
          />
          {!error && <span className="text-label-md text-outline">{t("settings.sessionPrice.hint")}</span>}
        </div>
        <button
          type="submit"
          disabled={save.isPending}
          className="self-start bg-primary text-onPrimary rounded-radii-md px-4 py-2 text-label-lg disabled:opacity-50"
        >
          {t("settings.sessionPrice.save")}
        </button>
      </form>
    </section>
  );
}
