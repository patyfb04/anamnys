import { useState } from 'react';
import { getKcClsx } from 'keycloakify/login/lib/kcClsx';
import type { UserProfileFormFieldsProps } from 'keycloakify/login/UserProfileFormFieldsProps';
import type { LazyOrNot } from 'keycloakify/tools/LazyOrNot';
import type { JSX } from 'keycloakify/tools/JSX';
import Button from '@anamnys/shared/ui/Button';
import { Template } from '../Template';
import type { KcContext } from '../KcContext';
import type { I18n } from '../i18n';

type Props = {
  kcContext: Extract<KcContext, { pageId: 'login-update-profile.ftl' }>;
  i18n: I18n;
  UserProfileFormFields: LazyOrNot<(props: UserProfileFormFieldsProps) => JSX.Element>;
  doMakeUserConfirmPassword: boolean;
};

// Keycloak's profile check (VERIFY_PROFILE / UPDATE_PROFILE): shown at login when the account misses a field the realm's
// user profile now requires, e.g. the CRP UF for accounts registered before it existed. Fields come from
// UserProfileFormFields, as in Register.tsx.
export default function LoginUpdateProfile({ kcContext, i18n, UserProfileFormFields, doMakeUserConfirmPassword }: Props) {
  const { url, messagesPerField, isAppInitiatedAction } = kcContext;
  const { msg, msgStr } = i18n;
  const [isFormSubmittable, setIsFormSubmittable] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const { kcClsx } = getKcClsx({
    doUseDefaultCss: true,
    classes: {
      kcInputClass: 'border border-outlineVariant rounded-radii-sm px-3 py-2 !w-full box-border',
    },
  });

  return (
    <Template
      kcContext={kcContext}
      i18n={i18n}
      displayMessage={messagesPerField.exists('global')}
      headline={msg('loginProfileTitle')}
      subhead={msg('updateProfileSubhead')}
    >
      <h2 className="text-headline-md text-[24px] text-onSurface mb-1">{msg('loginProfileTitle')}</h2>
      <p className="text-body-md text-onSurfaceVariant mb-5">{msg('updateProfileSubhead')}</p>

      <form id="kc-update-profile-form" action={url.loginAction} method="post" onSubmit={() => setSubmitting(true)}>
        <UserProfileFormFields
          kcContext={kcContext}
          i18n={i18n}
          kcClsx={kcClsx}
          onIsFormSubmittableValueChange={setIsFormSubmittable}
          doMakeUserConfirmPassword={doMakeUserConfirmPassword}
        />

        <Button
          type="submit"
          title={msgStr('doSubmit')}
          loading={submitting}
          disabled={!isFormSubmittable}
          rounded="md"
          className="mt-4"
        />
        {isAppInitiatedAction && (
          <button
            type="submit"
            name="cancel-aia"
            value="true"
            formNoValidate
            className="block w-full text-center mt-4.5 text-label-lg text-primary"
          >
            {msg('doCancel')}
          </button>
        )}
      </form>
    </Template>
  );
}
