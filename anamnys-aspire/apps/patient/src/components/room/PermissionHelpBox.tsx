import { useTranslation } from "react-i18next";
import { permissionHelp, type RoomBrowser } from "@anamnys/shared/lib/ownRoomBrowser";

// Plain-language steps to unblock the camera and microphone in the browser the person is using.
export default function PermissionHelpBox({ browser }: { browser: RoomBrowser }) {
  const { t } = useTranslation();
  const help = permissionHelp(browser);
  return (
    <section aria-labelledby="room-permission-help" className="rounded-radii-lg border border-outlineVariant bg-surfaceContainerLow p-4">
      <h2 id="room-permission-help" className="text-title-sm text-onSurface">{t(help.titleKey)}</h2>
      <ol className="mt-2 list-decimal pl-5 flex flex-col gap-1 text-body-md text-onSurface">
        {help.stepKeys.map((key) => (
          <li key={key}>{t(key)}</li>
        ))}
      </ol>
    </section>
  );
}
