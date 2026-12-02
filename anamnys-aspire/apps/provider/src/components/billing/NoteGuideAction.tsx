import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useNavigate } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { FileSpreadsheet } from "lucide-react";
import { ApiError } from "@anamnys/shared/api/client";
import { billingApi, guidesKey, plansKey } from "@anamnys/shared/api/billing";
import { toast } from "@anamnys/shared/ui/Toaster";
import { billingErrorMessage } from "./errors";

// Signed note page: "Criar guia TISS" when the patient has a primary plan at an active insurer and the note has no guide yet;
// a link to the guide when there is one.
export default function NoteGuideAction({ noteId, patientId }: { noteId: string; patientId: string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const plans = useQuery({ queryKey: plansKey(patientId), queryFn: () => billingApi.plans(patientId) });
  const guides = useQuery({ queryKey: guidesKey, queryFn: () => billingApi.guides() });

  const create = useMutation({
    mutationFn: () => billingApi.createForNote(noteId),
    onSuccess: async (guide) => {
      toast.success(t("billing.noteAction.created"));
      await queryClient.invalidateQueries({ queryKey: guidesKey });
      void navigate({ to: "/convenios/$guideId", params: { guideId: guide.id } });
    },
    onError: (e) => {
      if (e instanceof ApiError && e.code === "exists") {
        void queryClient.invalidateQueries({ queryKey: guidesKey });
        return;
      }
      toast.error(billingErrorMessage(t, e));
    },
  });

  if (!plans.data || !guides.data) return null;
  const existing = guides.data.find((g) => g.noteId === noteId);
  if (existing) {
    return (
      <p className="mt-3 text-body-md">
        <Link to="/convenios/$guideId" params={{ guideId: existing.id }} className="text-primary hover:underline">
          {t("billing.noteAction.open")}
        </Link>
      </p>
    );
  }
  if (!plans.data.some((p) => p.isPrimary && !p.insurerArchived)) return null;

  return (
    <div className="mt-3">
      <button
        type="button"
        disabled={create.isPending}
        onClick={() => create.mutate()}
        className="inline-flex w-full items-center justify-center gap-2 rounded-radii-lg border border-primary px-4 py-3 text-label-lg text-primary disabled:opacity-60"
      >
        <FileSpreadsheet size={16} aria-hidden />
        {t("billing.noteAction.create")}
      </button>
      <p className="mt-2 text-body-sm text-onSurfaceVariant">{t("billing.noteAction.hint")}</p>
    </div>
  );
}
