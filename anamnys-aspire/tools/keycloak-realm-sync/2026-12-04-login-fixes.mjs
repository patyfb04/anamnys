// Brings an already-imported Keycloak (realm import only runs on a fresh volume) in line with the 2026-12-04 realm JSON:
// OTP policy HmacSHA1 + look-ahead 1, password reset that keeps the OTP, the crpUf registration field and its claim mapper.
// Idempotent. Usage (admin password from the container, never typed into a chat):
//   KC_URL=http://localhost:<keycloak port> KC_PASSWORD=... node 2026-12-04-login-fixes.mjs [--reset-otp-of=<email>]
// --reset-otp-of deletes that account's OTP credentials in every realm (a SHA256 enrolment stops working) and asks for a new one.
const base = process.env.KC_URL, user = process.env.KC_ADMIN ?? "admin", pass = process.env.KC_PASSWORD;
const resetOtpOf = process.argv.find(a => a.startsWith("--reset-otp-of="))?.split("=")[1];
const tok = await (await fetch(`${base}/realms/master/protocol/openid-connect/token`, { method: "POST", body: new URLSearchParams({ client_id: "admin-cli", username: user, password: pass, grant_type: "password" }) })).json();
if (!tok.access_token) throw new Error("admin login failed");
const h = { Authorization: `Bearer ${tok.access_token}`, "Content-Type": "application/json" };
async function call(method, path, body) {
  const r = await fetch(`${base}/admin/realms${path}`, { method, headers: h, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!r.ok && r.status !== 409) throw new Error(`${method} ${path}: ${r.status} ${await r.text()}`);
  const t = await r.text(); return t ? JSON.parse(t) : null;
}
const alias = "reset credentials keep otp";
for (const realm of ["anamnys-providers", "anamnys-patients", "anamnys-owners"]) {
  const R = `/${realm}`;
  const flows = await call("GET", `${R}/authentication/flows`);
  if (!flows.some(f => f.alias === alias)) {
    await call("POST", `${R}/authentication/flows`, { alias, description: "Password reset by e-mail; the OTP credentials stay as they are (a lost authenticator goes through support)", providerId: "basic-flow", topLevel: true, builtIn: false });
    for (const provider of ["reset-credentials-choose-user", "reset-credential-email", "reset-password"])
      await call("POST", `${R}/authentication/flows/${encodeURIComponent(alias)}/executions/execution`, { provider });
    for (const e of await call("GET", `${R}/authentication/flows/${encodeURIComponent(alias)}/executions`))
      await call("PUT", `${R}/authentication/flows/${encodeURIComponent(alias)}/executions`, { ...e, requirement: "REQUIRED" });
  }
  const rep = await call("GET", R);
  await call("PUT", R, { ...rep, otpPolicyAlgorithm: "HmacSHA1", otpPolicyLookAheadWindow: 1, resetCredentialsFlow: alias });
  console.log(realm, "flow + OTP policy ok");
}
const P = "/anamnys-providers";
const profile = await call("GET", `${P}/users/profile`);
const region = profile.attributes.find(a => a.name === "crpRegion");
if (region) region.displayName = "Região do CRP (ex.: 06)";
if (!profile.attributes.some(a => a.name === "crpUf")) {
  const ufs = ["AC","AL","AP","AM","BA","CE","DF","ES","GO","MA","MT","MS","MG","PA","PB","PR","PE","PI","RJ","RN","RS","RO","RR","SC","SP","SE","TO"];
  profile.attributes.push({ name: "crpUf", displayName: "UF do CRP", validations: { options: { options: ufs } }, annotations: { inputType: "select" }, required: { roles: ["user"] }, permissions: { view: ["admin", "user"], edit: ["admin", "user"] }, multivalued: false });
}
await call("PUT", `${P}/users/profile`, profile);
console.log("user profile ok");
for (const c of await call("GET", `${P}/clients`)) {
  const mappers = c.protocolMappers ?? [];
  if (mappers.some(m => m.name === "crpRegion") && !mappers.some(m => m.name === "crpUf")) {
    await call("POST", `${P}/clients/${c.id}/protocol-mappers/models`, { name: "crpUf", protocol: "openid-connect", protocolMapper: "oidc-usermodel-attribute-mapper", consentRequired: false, config: { "introspection.token.claim": "true", "userinfo.token.claim": "true", "user.attribute": "crpUf", "id.token.claim": "true", "access.token.claim": "true", "claim.name": "crpUf", "jsonType.label": "String" } });
    console.log("mapper added to", c.clientId);
  }
}
if (resetOtpOf) {
  for (const realm of ["anamnys-providers", "anamnys-patients", "anamnys-owners"]) {
    for (const u of await call("GET", `/${realm}/users?email=${encodeURIComponent(resetOtpOf)}&exact=true`)) {
      const otps = (await call("GET", `/${realm}/users/${u.id}/credentials`)).filter(c => c.type === "otp");
      for (const c of otps) await call("DELETE", `/${realm}/users/${u.id}/credentials/${c.id}`);
      if (otps.length) { await call("PUT", `/${realm}/users/${u.id}`, { requiredActions: [...new Set([...(u.requiredActions ?? []), "CONFIGURE_TOTP"])] }); console.log(realm, "removed", otps.length, "OTP credential(s); CONFIGURE_TOTP set"); }
    }
  }
}
