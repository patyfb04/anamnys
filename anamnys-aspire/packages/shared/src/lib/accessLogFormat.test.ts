import { describe, expect, it } from "vitest";
import {
  accessLogLine,
  accessLogTarget,
  actorName,
  appointmentHistoryLine,
  whenText,
  type AccessLogItemLike,
  type AppointmentHistoryItemLike,
} from "./accessLogFormat";

// Instants in UTC; the practice zone (America/Sao_Paulo) is UTC-3, so 17:02Z reads as 14:02.
const NOW = new Date("2026-11-25T12:00:00Z");

const read = (over: Partial<AccessLogItemLike> = {}): AccessLogItemLike => ({
  kind: "read",
  resource: "note",
  resourceId: "n1",
  actorType: "provider",
  count: 1,
  firstAt: "2026-11-12T17:02:00Z",
  lastAt: "2026-11-12T17:02:00Z",
  action: null,
  fromStartsAt: null,
  toStartsAt: null,
  fromStatus: null,
  toStatus: null,
  appointmentId: null,
  ...over,
});

const change = (over: Partial<AppointmentHistoryItemLike> = {}): AppointmentHistoryItemLike => ({
  actorType: "provider",
  action: "created",
  fromStartsAt: null,
  toStartsAt: "2026-11-20T18:00:00Z",
  fromStatus: null,
  toStatus: "scheduled",
  at: "2026-11-10T13:00:00Z",
  ...over,
});

describe("actorName", () => {
  it("names each actor", () => {
    expect(actorName("provider")).toBe("Você");
    expect(actorName("patient")).toBe("Paciente");
    expect(actorName("system")).toBe("Sistema");
    expect(actorName("staff")).toBe("Suporte");
  });
});

describe("accessLogLine for reads", () => {
  it("words a grouped read with its count and time range", () => {
    const line = accessLogLine(read({ count: 3, lastAt: "2026-11-12T17:10:00Z" }), NOW);
    expect(line).toBe("Você abriu a nota em 12/11 — 3 vezes, 14:02–14:10");
  });
  it("words a single read with its time", () => {
    expect(accessLogLine(read(), NOW)).toBe("Você abriu a nota em 12/11 às 14:02");
  });
  it("shows one time when several reads fell in the same minute", () => {
    expect(accessLogLine(read({ count: 2 }), NOW)).toBe("Você abriu a nota em 12/11 — 2 vezes, 14:02");
  });
  it("adds the year for a date outside the current year", () => {
    const line = accessLogLine(read({ firstAt: "2025-12-30T17:02:00Z", lastAt: "2025-12-30T17:02:00Z" }), NOW);
    expect(line).toBe("Você abriu a nota em 30/12/2025 às 14:02");
  });
  it("uses the practice zone for the day near midnight", () => {
    const line = accessLogLine(read({ firstAt: "2026-11-13T02:30:00Z", lastAt: "2026-11-13T02:30:00Z" }), NOW);
    expect(line).toBe("Você abriu a nota em 12/11 às 23:30");
  });
  it("words a list read in the plural when no single item was opened", () => {
    expect(accessLogLine(read({ resourceId: null }), NOW)).toBe("Você abriu as notas em 12/11 às 14:02");
    expect(accessLogLine(read({ resource: "document", resourceId: null }), NOW)).toBe("Você abriu os documentos em 12/11 às 14:02");
  });
  it("words an export and a read by support", () => {
    expect(accessLogLine(read({ resource: "export" }), NOW)).toBe("Você exportou um PDF em 12/11 às 14:02");
    expect(accessLogLine(read({ resource: "record", resourceId: null, actorType: "staff" }), NOW)).toBe(
      "Suporte abriu o prontuário em 12/11 às 14:02",
    );
  });
  it.each([
    ["record", "o prontuário"],
    ["note", "a nota"],
    ["transcript", "a transcrição"],
    ["marks", "as marcações da sessão"],
    ["document", "o documento"],
    ["external_document", "o documento recebido"],
    ["facts", "os fatos declarados"],
    ["intake", "a anamnese"],
    ["scales", "as escalas"],
    ["analysis", "a análise"],
    ["quotes", "as falas do paciente"],
    ["speech_markers", "os marcadores de fala"],
    ["timeline", "a linha do tempo"],
    ["attendance", "o comparecimento"],
    ["plans", "os planos de saúde"],
    ["authorizations", "as autorizações"],
    ["guide", "a guia TISS"],
    ["consent", "o consentimento para gravação"],
    ["dossier", "o dossiê"],
    ["excerpt", "o trecho de origem"],
    ["integrity", "a verificação de integridade"],
    ["share", "o compartilhamento"],
    ["safety_plan", "o plano de segurança"],
  ])("names the resource %s", (resource, object) => {
    expect(accessLogLine(read({ resource }), NOW)).toBe(`Você abriu ${object} em 12/11 às 14:02`);
  });
  it("falls back to a neutral object for an unknown resource", () => {
    expect(accessLogLine(read({ resource: "novo" }), NOW)).toBe("Você abriu dados do paciente em 12/11 às 14:02");
  });
});

describe("appointment sentences", () => {
  it("words a confirmation by the patient (token link or portal)", () => {
    expect(appointmentHistoryLine(change({ actorType: "patient", action: "confirmed", fromStatus: "scheduled", toStatus: "confirmed" }), NOW))
      .toBe("Paciente confirmou a sessão de 20/11 15:00");
  });
  it("words a confirmation by the provider", () => {
    expect(appointmentHistoryLine(change({ action: "confirmed" }), NOW)).toBe("Você confirmou a sessão de 20/11 15:00");
  });
  it("words a reschedule on the same day", () => {
    const line = appointmentHistoryLine(
      change({ action: "rescheduled", fromStartsAt: "2026-11-18T17:00:00Z", toStartsAt: "2026-11-18T19:00:00Z" }),
      NOW,
    );
    expect(line).toBe("Sessão de 18/11 remarcada de 14:00 para 16:00 por você");
  });
  it("words a reschedule to another day and by the patient", () => {
    const line = appointmentHistoryLine(
      change({ actorType: "patient", action: "rescheduled", fromStartsAt: "2026-11-18T17:00:00Z", toStartsAt: "2026-11-19T19:00:00Z" }),
      NOW,
    );
    expect(line).toBe("Sessão de 18/11 14:00 remarcada para 19/11 16:00 pelo paciente");
  });
  it("words a status going back to scheduled", () => {
    const line = appointmentHistoryLine(
      change({ action: "status_changed", toStartsAt: "2026-11-18T17:00:00Z", fromStatus: "attended", toStatus: "scheduled" }),
      NOW,
    );
    expect(line).toBe("Sessão de 18/11 voltou para agendada por você (era realizada)");
  });
  it("words another status change", () => {
    const line = appointmentHistoryLine(
      change({ action: "status_changed", toStartsAt: "2026-11-18T17:00:00Z", fromStatus: "confirmed", toStatus: "no_show" }),
      NOW,
    );
    expect(line).toBe("Sessão de 18/11 passou de confirmada para falta por você");
  });
  it.each([
    ["created", "provider", "Você agendou a sessão de 20/11 15:00"],
    ["created", "system", "Sistema agendou a sessão de 20/11 15:00"],
    ["cancelled", "provider", "Você cancelou a sessão de 20/11 15:00"],
    ["cancelled", "patient", "Paciente cancelou a sessão de 20/11 15:00"],
    ["attended", "provider", "Você registrou a sessão de 20/11 15:00 como realizada"],
    ["no_show", "provider", "Você registrou falta na sessão de 20/11 15:00"],
    ["block_cancelled", "provider", "Você cancelou a sessão de 20/11 15:00 ao bloquear a agenda"],
    ["series_split", "provider", "Você alterou a série da sessão de 20/11 15:00"],
    ["unknown_action", "provider", "Você alterou a sessão de 20/11 15:00"],
    ["billing_type_changed", "provider", "Você mudou o tipo da sessão de 20/11 15:00 (financeiro)"],
  ])("words %s by %s", (action, actorType, expected) => {
    expect(appointmentHistoryLine(change({ action, actorType }), NOW)).toBe(expected);
  });
  it("words the finance rows", () => {
    const line = (over: object) => appointmentHistoryLine(change({ actorType: "provider", ...over }), NOW);
    expect(line({ action: "price_changed", fromPriceCents: null, toPriceCents: 15000 }))
      .toBe("Você definiu o valor da sessão de 20/11 15:00 em R$ 150,00");
    expect(line({ action: "price_changed", fromPriceCents: 15000, toPriceCents: 18000 }))
      .toBe("Você alterou o valor da sessão de 20/11 15:00 de R$ 150,00 para R$ 180,00");
    expect(line({ action: "payment_changed", toPayment: "paid", detail: "pix 2026-12-15" }))
      .toBe("Você registrou o pagamento da sessão de 20/11 15:00 (Pix)");
    expect(line({ action: "payment_changed", toPayment: "exempt" })).toBe("Você isentou a sessão de 20/11 15:00");
    expect(line({ action: "payment_changed", toPayment: "pending" })).toBe("Você voltou a sessão de 20/11 15:00 para a receber");
    expect(line({ action: "payment_changed", toPayment: "pending", detail: "no_show_charged" }))
      .toBe("Você cobrou a falta da sessão de 20/11 15:00");
    expect(line({ action: "billing_type_changed", detail: "particular→convenio" }))
      .toBe("Você mudou o tipo da sessão de 20/11 15:00 (particular para convênio)");
  });
  it("words the receipt rows", () => {
    const line = (over: object) => appointmentHistoryLine(change({ actorType: "provider", ...over }), NOW);
    expect(line({ action: "receipt_issued", detail: "2026-12-17" }))
      .toBe("Você marcou o recibo da sessão de 20/11 15:00 como emitido em 17/12/2026");
    expect(line({ action: "receipt_cleared" })).toBe("Você desfez a marcação de recibo emitido da sessão de 20/11 15:00");
    expect(line({ action: "comprovante_emailed" }))
      .toBe("Você enviou o comprovante de pagamento da sessão de 20/11 15:00 por e-mail");
  });
  it("words an occurrence removed by a series split", () => {
    const line = appointmentHistoryLine(
      change({ action: "series_split", fromStartsAt: "2026-11-20T18:00:00Z", toStartsAt: null, fromStatus: "scheduled", toStatus: null }),
      NOW,
    );
    expect(line).toBe("Você removeu a sessão de 20/11 15:00 ao alterar a série");
  });
});

describe("accessLogLine for appointment entries", () => {
  const entry = (over: Partial<AccessLogItemLike>): AccessLogItemLike =>
    read({ kind: "appointment", resource: null, resourceId: null, count: null, appointmentId: "a1", ...over });
  it("uses the appointment sentence", () => {
    expect(accessLogLine(entry({ actorType: "patient", action: "confirmed", toStartsAt: "2026-11-20T18:00:00Z" }), NOW))
      .toBe("Paciente confirmou a sessão de 20/11 15:00");
  });
  it("words the series rows, which carry no appointment", () => {
    expect(accessLogLine(entry({ action: "series_created", toStartsAt: "2026-11-20T18:00:00Z", appointmentId: null }), NOW))
      .toBe("Você criou uma série de sessões a partir de 20/11 15:00");
    expect(accessLogLine(entry({ action: "series_split", fromStartsAt: "2026-11-20T18:00:00Z", toStartsAt: "2026-11-27T19:00:00Z", appointmentId: null }), NOW))
      .toBe("Você alterou a série a partir de 27/11 16:00");
    expect(accessLogLine(entry({ action: "series_ended", appointmentId: null }), NOW)).toBe("Você encerrou uma série de sessões");
  });
});

describe("whenText", () => {
  it("formats an instant as day and time in the practice zone", () => {
    expect(whenText("2026-11-12T17:02:00Z", NOW)).toBe("12/11 14:02");
    expect(whenText("2025-11-12T17:02:00Z", NOW)).toBe("12/11/2025 14:02");
  });
});

describe("accessLogTarget", () => {
  it("links a single note or document", () => {
    expect(accessLogTarget(read())).toEqual({ kind: "note", id: "n1" });
    expect(accessLogTarget(read({ resource: "document", resourceId: "d1" }))).toEqual({ kind: "document", id: "d1" });
  });
  it("links nothing for lists, other resources and appointment entries", () => {
    expect(accessLogTarget(read({ resourceId: null }))).toBeNull();
    expect(accessLogTarget(read({ resource: "scales", resourceId: "s1" }))).toBeNull();
    expect(accessLogTarget(read({ kind: "appointment", resource: null }))).toBeNull();
  });
});
