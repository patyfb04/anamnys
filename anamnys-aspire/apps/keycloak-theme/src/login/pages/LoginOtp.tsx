import { useState } from 'react';
import { KeyRound, Smartphone } from 'lucide-react';
import Button from '@anamnys/shared/ui/Button';
import TextField from '@anamnys/shared/ui/TextField';
import { Template } from '../Template';
import type { KcContext } from '../KcContext';
import type { I18n } from '../i18n';

type Props = {
  kcContext: Extract<KcContext, { pageId: 'login-otp.ftl' }>;
  i18n: I18n;
};

export default function LoginOtp({ kcContext, i18n }: Props) {
  const { url, messagesPerField, otpLogin } = kcContext;
  const { msg, msgStr } = i18n;
  const [submitting, setSubmitting] = useState(false);
  const credentials = otpLogin.userOtpCredentials;
  const [selected, setSelected] = useState(otpLogin.selectedCredentialId ?? credentials[0]?.id ?? '');

  const error = messagesPerField.existsError('totp') ? messagesPerField.get('totp') : null;

  return (
    <Template kcContext={kcContext} i18n={i18n} displayMessage={!error} headline={msg('doLogIn')} subhead={msg('loginOtpOneTime')}>
      <h2 className="text-headline-md text-[24px] text-onSurface mb-1">{msg('loginOtpOneTime')}</h2>

      {error && (
        <div className="bg-errorContainer rounded-[10px] p-2.5 mb-4">
          <p className="text-onErrorContainer text-[13px]">{error}</p>
        </div>
      )}

      <form action={url.loginAction} method="post" onSubmit={() => setSubmitting(true)}>
        {/* With several authenticators Keycloak checks the code against the one posted as selectedCredentialId;
            without the field it always uses the first, so a code from any other device fails. */}
        {credentials.length > 1 ? (
          <fieldset className="mb-3.5">
            <legend className="text-label-md text-onSurfaceVariant mb-2">{msg('otpDeviceLegend')}</legend>
            <div className="flex flex-col gap-2">
              {credentials.map((c) => (
                <label
                  key={c.id}
                  className={`flex items-center gap-2.5 rounded-radii-md border px-3 py-2.5 cursor-pointer ${
                    selected === c.id ? 'border-primary bg-surfaceContainerLow' : 'border-outlineVariant'
                  }`}
                >
                  <input
                    type="radio"
                    name="selectedCredentialId"
                    value={c.id}
                    checked={selected === c.id}
                    onChange={() => setSelected(c.id)}
                    className="accent-primary"
                  />
                  <Smartphone size={16} className="text-onSurfaceVariant" />
                  <span className="text-body-md text-onSurface">{c.userLabel || msgStr('otpDeviceUnnamed')}</span>
                </label>
              ))}
            </div>
          </fieldset>
        ) : (
          credentials.length === 1 && <input type="hidden" name="selectedCredentialId" value={credentials[0].id} />
        )}
        <TextField
          name="otp"
          label={msgStr('loginOtpOneTime')}
          icon={KeyRound}
          autoCapitalize="none"
          autoComplete="one-time-code"
          inputMode="numeric"
          containerClassName="mb-3.5"
        />
        <Button type="submit" title={msgStr('doLogIn')} loading={submitting} rounded="md" className="mt-1" />
      </form>
    </Template>
  );
}
