import { kcSanitize } from 'keycloakify/lib/kcSanitize';
import type { KcContext } from './KcContext';

const tone = {
  error: 'bg-errorContainer text-onErrorContainer',
  warning: 'bg-amber-100 text-amber-900',
  info: 'bg-secondaryContainer text-onSecondaryContainer',
  success: 'bg-secondaryContainer text-onSecondaryContainer',
} as const;

// Keycloak's page-level message (kcContext.message): a rejected new password, a temporary lockout, an
// expired link. Keycloak sends it as sanitizable HTML; same rendering as keycloakify's stock Template.
export function TemplateMessage({ kcContext }: { kcContext: KcContext }) {
  const { message, isAppInitiatedAction } = kcContext;
  if (message === undefined || (message.type === 'warning' && isAppInitiatedAction)) {
    return null;
  }
  return (
    <div role={message.type === 'error' ? 'alert' : 'status'} className={`${tone[message.type]} rounded-[10px] p-2.5 mb-4`}>
      <p className="text-[13px]" dangerouslySetInnerHTML={{ __html: kcSanitize(message.summary) }} />
    </div>
  );
}
