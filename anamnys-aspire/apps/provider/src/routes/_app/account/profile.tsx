import { useState, type FormEvent, type ReactNode } from "react";
import { createFileRoute } from "@tanstack/react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import Button from "@anamnys/shared/ui/Button";
import TextField from "@anamnys/shared/ui/TextField";
import { toast } from "@anamnys/shared/ui/Toaster";
import AccountPage from "@anamnys/shared/components/AccountPage";
import ProfileEmailRow from "@anamnys/shared/components/ProfileEmailRow";
import { useAuthStore } from "@anamnys/shared/lib/store/authStore";
import { BRAZILIAN_UFS } from "@anamnys/shared/lib/billingFormat";
import { CBO_OPTIONS, councilLabel, defaultCbo } from "@anamnys/shared/lib/council";
import { inputClass } from "@/components/patients/FormField";
import { profileApi, ProfileValidationError, type ProviderProfile } from "@anamnys/shared/api/profile";

export const Route = createFileRoute("/_app/account/profile")({ component: ProfilePage });

function ProfilePage() {
  const { t } = useTranslation();
  const { data } = useQuery({ queryKey: ["profile", "provider"], queryFn: profileApi.getProvider });

  return (
    <AccountPage title={t("accountMenu.profile")} subtitle={t("accountPages.profile.subtitle")}>
      {data && <ProfileForm key={data.email} initial={data} />}
    </AccountPage>
  );
}

function ProfileForm({ initial }: { initial: ProviderProfile }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const loadUser = useAuthStore((s) => s.loadUser);
  const [name, setName] = useState(initial.name);
  // The product covers psychology only for now (user, 2026-12-01): the council is always CRP in the UI. The server and the
  // data model stay generic (CRP/CREFITO); a stored CREFITO value is kept as it is.
  const [councilNumber, setCouncilNumber] = useState(initial.councilNumber ?? "");
  const councilType = initial.councilType === "CREFITO" ? "CREFITO" : councilNumber.trim() ? "CRP" : "";
  const [councilState, setCouncilState] = useState(initial.councilState ?? "");
  const [councilUf, setCouncilUf] = useState(initial.councilUf ?? "");
  const [cboCode, setCboCode] = useState(initial.cboCode ?? defaultCbo(initial.councilType ?? "CRP"));
  const cboOptions = CBO_OPTIONS[councilLabel(councilType || "CRP")];
  const [practiceCity, setPracticeCity] = useState(initial.practiceCity ?? "");
  const [errors, setErrors] = useState<Record<string, string[]>>({});

  const save = useMutation({
    // practiceCity is always sent: the server overwrites it with whatever the request carries.
    mutationFn: () =>
      profileApi.updateProvider({
        name,
        councilType: (councilType || null) as ProviderProfile["councilType"],
        councilNumber: councilNumber || null,
        councilState: councilState || null,
        councilUf: councilType ? councilUf || null : null,
        cboCode: cboCode || null,
        practiceCity: practiceCity || null,
      }),
    onMutate: () => setErrors({}),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["profile", "provider"] });
      toast.success(t("accountPages.profile.saved"));
      await loadUser("provider");
    },
    onError: (error) => {
      if (error instanceof ProfileValidationError) setErrors(error.errors);
      else toast.error(t("accountPages.profile.saveError"));
    },
  });

  const onSubmit = (e: FormEvent) => {
    e.preventDefault();
    save.mutate();
  };

  return (
    <form onSubmit={onSubmit} noValidate>
      <ProfileEmailRow realm="provider" email={initial.email} />
      <Field error={errors.name?.[0]}>
        <TextField label={t("accountPages.profile.name")} value={name} onChange={(e) => setName(e.target.value)} />
      </Field>
      {errors.councilType?.[0] && <p className="text-error text-body-sm mb-2">{errors.councilType[0]}</p>}
      <div className="grid sm:grid-cols-3 gap-4">
        <Field error={errors.councilNumber?.[0]}>
          <TextField
            label={t("accountPages.profile.councilNumber")}
            value={councilNumber}
            onChange={(e) => setCouncilNumber(e.target.value)}
          />
        </Field>
        <Field error={errors.councilState?.[0]}>
          <TextField
            label={t("accountPages.profile.councilState")}
            value={councilState}
            onChange={(e) => setCouncilState(e.target.value)}
          />
        </Field>
        <Field error={errors.councilUf?.[0]}>
          <label className="block text-label-sm text-onSurfaceVariant mb-1.5">{t("accountPages.profile.councilUf")}</label>
          <select className={inputClass} value={councilUf} onChange={(e) => setCouncilUf(e.target.value)}>
            <option value="">—</option>
            {BRAZILIAN_UFS.map((uf) => (
              <option key={uf} value={uf}>
                {uf}
              </option>
            ))}
          </select>
        </Field>
      </div>
      <Field error={errors.cboCode?.[0]}>
        <label className="block text-label-sm text-onSurfaceVariant mb-1.5">{t("accountPages.profile.cboCode")}</label>
        <select className={inputClass} value={cboCode} onChange={(e) => setCboCode(e.target.value)}>
          {cboCode && !cboOptions.some((o) => o.code === cboCode) && <option value={cboCode}>{cboCode}</option>}
          {cboOptions.map((o) => (
            <option key={o.code} value={o.code}>
              {o.code} · {o.name}
            </option>
          ))}
        </select>
      </Field>
      <Field error={errors.practiceCity?.[0]}>
        <TextField
          label={t("accountPages.profile.practiceCity")}
          value={practiceCity}
          onChange={(e) => setPracticeCity(e.target.value)}
        />
        <p className="mt-1 text-body-sm text-onSurfaceVariant">{t("accountPages.profile.practiceCityHint")}</p>
      </Field>
      <div className="mt-2">
        <Button type="submit" title={t("accountPages.profile.save")} loading={save.isPending} fullWidth={false} rounded="md" />
      </div>
    </form>
  );
}

function Field({ error, children }: { error?: string; children: ReactNode }) {
  return (
    <div className="mb-4">
      {children}
      {error && <p className="mt-1 text-body-md text-error">{error}</p>}
    </div>
  );
}
