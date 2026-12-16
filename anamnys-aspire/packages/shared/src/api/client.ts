import axios, { type AxiosInstance, type AxiosError } from "axios";
import i18n from "i18next";
import { toast } from "@anamnys/shared/ui/Toaster";

// Unset in normal Aspire-hosted dev/prod — relative "/api" already resolves through
// vite.config.ts's same-origin proxy to the server resource (see also lib/signalr.ts).
const BASE_URL = import.meta.env.VITE_API_BASE_URL ?? "/api";

const api: AxiosInstance = axios.create({
  baseURL: BASE_URL,
  timeout: 30_000,
  headers: { "Content-Type": "application/json" },
  // The API sets an HttpOnly `auth_token` cookie on login/register; this makes the browser
  // actually send it (and accept the Set-Cookie response) on cross-origin requests. There is
  // no JS-readable token anywhere in this app — that's the point: an XSS'd page can't
  // exfiltrate it.
  withCredentials: true,
});

// Normalised API failure. `errors` carries ASP.NET's ValidationProblem field errors
// (camelCase keys, e.g. "medications[0].drug") so forms can show them next to the field;
// `code` carries a machine-readable reason where an endpoint returns one (e.g. invitation
// acceptance's "email_mismatch"). The message prefers the body's `message`, then a
// ProblemDetails `detail`.
export class ApiError extends Error {
  readonly status?: number;
  readonly errors?: Record<string, string[]>;
  readonly code?: string;
  // The raw response body, for endpoints whose error carries more than a message (e.g. a 409 with a list).
  readonly body?: unknown;

  constructor(message: string, status?: number, errors?: Record<string, string[]>, code?: string, body?: unknown) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.errors = errors;
    this.code = code;
    this.body = body;
  }
}

api.interceptors.response.use(
  (r) => r,
  (error: AxiosError) => {
    const data = error.response?.data as
      | { message?: string; detail?: string; code?: string; error?: string; feature?: string; errors?: Record<string, string[]> }
      | undefined;
    const msg = data?.message ?? data?.detail ?? error.message ?? "An unexpected error occurred.";
    // A gated call the plan does not cover (403 plan_required): one shared notice, whichever screen made the call.
    if (error.response?.status === 403 && data?.error === "plan_required") {
      const featureKey = `billing.featureName.${data.feature}`;
      const text = data.feature && i18n.exists(featureKey)
        ? i18n.t("billing.planRequired.toast", { feature: i18n.t(featureKey) })
        : i18n.t("billing.planRequired.toastGeneric");
      toast.error(text, { id: "plan-required" });
    }
    return Promise.reject(new ApiError(msg, error.response?.status, data?.errors, data?.code, data));
  }
);

export default api;
