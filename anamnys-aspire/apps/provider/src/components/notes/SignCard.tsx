import IntegrityBadge from "@/components/integrity/IntegrityBadge";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { FeatureGate } from "@/components/billing/PlanRequired";
import { Link } from "@tanstack/react-router";
import { isAxiosError } from "axios";
import { FileDown, PenLine } from "lucide-react";
import { ApiError } from "@anamnys/shared/api/client";
import { notesApi } from "@anamnys/shared/api/notes";
import type { NoteDetail } from "@anamnys/shared/lib/types";
import { toast } from "@anamnys/shared/ui/Toaster";
import { registrationDisplay } from "@anamnys/shared/lib/council";
import NoteGuideAction from "@/components/billing/NoteGuideAction";
import DetailCard from "@/components/patients/detail/DetailCard";
import ConfirmDialog from "@/components/patients/ConfirmDialog";

interface Props {
  note: NoteDetail;
  onSigned: () => unknown | Promise<unknown>;
  // Only after a successful signing (not after an export refresh).
  afterSign?: () => unknown | Promise<unknown>;
}

// Signing locks the note for good. Shown only once the note is ready for review.
export default function SignCard({ note, onSigned, afterSign }: Props) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [confirming, setConfirming] = useState(false);
  const [exporting, setExporting] = useState(false);

  const exportPdf = async () => {
    setExporting(true);
    try {
      const { url } = await notesApi.exportPdf(note.id);
      if (!note.exportedAt) await onSigned(); // refresh: the note is now Exported
      window.location.assign(url);
    } catch (e) {
      toast.error(e instanceof ApiError && (e.status === 409 || e.status === 503) ? e.message : t("noteView.exportFailed"));
    } finally {
      setExporting(false);
    }
  };

  const sign = async () => {
    setConfirming(false);
    setBusy(true);
    setError(null);
    try {
      await notesApi.sign(note.id);
      onSigned();
      void afterSign?.();
    } catch (e) {
      const reason = isAxiosError(e) ? (e.response?.data as { reason?: string } | undefined)?.reason : undefined;
      setError(reason === "locked" || reason === "no_sections" || reason === "missing_crp" ? reason : "generic");
    } finally {
      setBusy(false);
    }
  };

  if (note.signedAt) {
    return (
      <DetailCard title={t("noteView.signTitle")} icon={<PenLine size={20} />}>
        <p className="text-body-md text-onSurface">
          {t("noteView.signedAt", { date: new Date(note.signedAt).toLocaleString("pt-BR"), crp: registrationDisplay(note.signedByCrp) })}
        </p>
        <div className="mt-1">
          <IntegrityBadge subject={{ type: "note", id: note.id }} version={note.signedAt} />
        </div>
        {note.exportedAt && (
          <p className="mt-1 text-body-sm text-onSurfaceVariant">
            {t("noteView.exportedAt", { date: new Date(note.exportedAt).toLocaleString("pt-BR") })}
          </p>
        )}
        <button
          type="button"
          disabled={exporting}
          onClick={() => void exportPdf()}
          className="mt-3 inline-flex w-full items-center justify-center gap-2 rounded-radii-lg border border-primary px-4 py-3 text-label-lg text-primary disabled:opacity-60"
        >
          <FileDown size={16} aria-hidden />
          {note.exportedAt ? t("noteView.downloadPdf") : t("noteView.exportPdf")}
        </button>
        <p className="mt-2 text-body-sm text-onSurfaceVariant">{t("noteView.pdfLinkHint")}</p>
        <FeatureGate feature="tiss">
          <NoteGuideAction noteId={note.id} patientId={note.patientId} />
        </FeatureGate>
      </DetailCard>
    );
  }

  return (
    <DetailCard title={t("noteView.signTitle")} icon={<PenLine size={20} />}>
      {!note.providerHasCrp && (
        <p className="mb-3 text-body-md text-onSurfaceVariant">
          {t("noteView.signNeedsCrp")}{" "}
          <Link to="/account/profile" className="text-primary hover:underline">
            {t("noteView.goToProfile")}
          </Link>
        </p>
      )}
      <button
        type="button"
        disabled={busy || !note.providerHasCrp || note.structureStatus === "pending" || note.sections.length === 0}
        onClick={() => setConfirming(true)}
        className="inline-flex w-full items-center justify-center gap-2 rounded-radii-lg bg-primary px-4 py-3 text-label-lg text-onPrimary disabled:opacity-60"
      >
        <PenLine size={16} aria-hidden />
        {t("noteView.signButton")}
      </button>
      {error && (
        <p role="alert" className="mt-2 text-body-sm text-error">
          {t(`noteView.signErrors.${error}`)}
        </p>
      )}
      <ConfirmDialog
        open={confirming}
        onOpenChange={setConfirming}
        title={t("noteView.signConfirmTitle")}
        description={t("noteView.signConfirm")}
        confirmLabel={t("noteView.signButton")}
        pending={busy}
        onConfirm={() => void sign()}
      />
    </DetailCard>
  );
}
