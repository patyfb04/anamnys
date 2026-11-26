import type { ReactNode } from "react";

// Frame of the room's steps before the call (no login): mobile first, a card that fills the phone and centres on larger
// screens. The provider's name is the only identity shown.
export default function RoomShell({ title, subtitle, children }: { title: string; subtitle?: string; children: ReactNode }) {
  return (
    <div className="min-h-[100dvh] flex items-start justify-center bg-surfaceContainerLow px-4 py-6 sm:items-center sm:py-8">
      <div className="w-full max-w-lg bg-surfaceContainerLowest rounded-radii-xl border border-outlineVariant p-5 shadow-sm sm:p-6">
        <h1 className="text-headline-sm text-onSurface">{title}</h1>
        {subtitle && <p className="mt-1 text-body-md text-onSurfaceVariant">{subtitle}</p>}
        {children}
      </div>
    </div>
  );
}

export const primaryButton =
  "px-5 py-3 bg-primary text-onPrimary rounded-radii-md text-label-lg hover:opacity-90 disabled:opacity-60 w-full sm:w-auto";
export const secondaryButton =
  "px-5 py-3 border border-outlineVariant text-onSurface rounded-radii-md text-label-lg hover:bg-surfaceContainer disabled:opacity-60 w-full sm:w-auto";
