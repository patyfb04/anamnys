import { authorizationStatusBadge, type BadgeTone } from "@anamnys/shared/lib/authorizationFormat";

const TONE: Record<BadgeTone, string> = {
  success: "bg-pastelMint text-onSurface",
  warning: "bg-secondaryContainer text-onSecondaryContainer",
  neutral: "bg-surfaceContainerHigh text-onSurfaceVariant",
};

// ativa / alerta / encerrada as a small pill (the label is also text, so colour is never the only signal).
export default function AuthorizationBadge({ status }: { status: string }) {
  const { label, tone } = authorizationStatusBadge(status);
  return <span className={`rounded-radii-full px-2 py-0.5 text-label-md ${TONE[tone]}`}>{label}</span>;
}
