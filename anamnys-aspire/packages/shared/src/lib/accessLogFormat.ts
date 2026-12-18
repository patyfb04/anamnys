// Access log and appointment history (design/specs/2026-12-06-phi-read-logging-design.md §7): one plain Portuguese
// sentence per entry. Dates and times in the practice zone; labels around the list live in pt.json (accessLog.*).

import { formatBRL } from "./money";

export interface AccessLogItemLike {
  kind: string;
  resource: string | null;
  resourceId: string | null;
  actorType: string;
  count: number | null;
  firstAt: string;
  lastAt: string;
  action: string | null;
  fromStartsAt: string | null;
  toStartsAt: string | null;
  fromStatus: string | null;
  toStatus: string | null;
  appointmentId: string | null;
}

// appointmentId: absent on the appointment panel (the rows are that appointment's); null on a series row of the log.
export interface AppointmentHistoryItemLike {
  actorType: string;
  action: string;
  fromStartsAt: string | null;
  toStartsAt: string | null;
  fromStatus: string | null;
  toStatus: string | null;
  at: string;
  appointmentId?: string | null;
  // Session finance rows (F-72): price in cents and payment status before and after, and the short detail.
  fromPriceCents?: number | null;
  toPriceCents?: number | null;
  fromPayment?: string | null;
  toPayment?: string | null;
  detail?: string | null;
}

const ZONE = "America/Sao_Paulo";

const partsFormat = new Intl.DateTimeFormat("en-CA", {
  year: "numeric",
  month: "2-digit",
  day: "2-digit",
  hour: "2-digit",
  minute: "2-digit",
  hourCycle: "h23",
  timeZone: ZONE,
});

function parts(iso: string) {
  const p = Object.fromEntries(partsFormat.formatToParts(new Date(iso)).map((x) => [x.type, x.value]));
  return { year: p.year, day: `${p.day}/${p.month}`, time: `${p.hour}:${p.minute}` };
}

// "12/11", or "12/11/2025" outside the current year.
function dayText(iso: string, now: Date): string {
  const p = parts(iso);
  return p.year === parts(now.toISOString()).year ? p.day : `${p.day}/${p.year}`;
}

const timeText = (iso: string) => parts(iso).time;

// "12/11 14:02": when an entry happened.
export function whenText(iso: string, now: Date = new Date()): string {
  return `${dayText(iso, now)} ${timeText(iso)}`;
}

const ACTORS: Record<string, string> = { provider: "Você", patient: "Paciente", system: "Sistema", staff: "Suporte" };
const AGENTS: Record<string, string> = { provider: "por você", patient: "pelo paciente", system: "pelo sistema", staff: "pelo suporte" };

export function actorName(actorType: string): string {
  return ACTORS[actorType] ?? actorType;
}

const agent = (actorType: string) => AGENTS[actorType] ?? `por ${actorType}`;

// The object of "abriu": a single item, or the list when no single item was opened.
const RESOURCES: Record<string, string> = {
  record: "o prontuário",
  note: "a nota",
  transcript: "a transcrição",
  marks: "as marcações da sessão",
  document: "o documento",
  external_document: "o documento recebido",
  facts: "os fatos declarados",
  intake: "a anamnese",
  scales: "as escalas",
  analysis: "a análise",
  quotes: "as falas do paciente",
  speech_markers: "os marcadores de fala",
  timeline: "a linha do tempo",
  attendance: "o comparecimento",
  plans: "os planos de saúde",
  authorizations: "as autorizações",
  guide: "a guia TISS",
  consent: "o consentimento para gravação",
  dossier: "o dossiê",
  excerpt: "o trecho de origem",
  integrity: "a verificação de integridade",
  share: "o compartilhamento",
  safety_plan: "o plano de segurança",
};

const LISTS: Record<string, string> = {
  note: "as notas",
  document: "os documentos",
  external_document: "os documentos recebidos",
};

function readObject(resource: string | null, resourceId: string | null): string {
  const key = resource ?? "record";
  return (resourceId === null ? LISTS[key] : undefined) ?? RESOURCES[key] ?? "dados do paciente";
}

// "em 12/11 às 14:02", or "em 12/11 — 3 vezes, 14:02–14:10" for a 15-minute window with several reads.
function readTimes(item: AccessLogItemLike, now: Date): string {
  const day = `em ${dayText(item.firstAt, now)}`;
  const first = timeText(item.firstAt);
  const last = timeText(item.lastAt);
  const count = item.count ?? 1;
  if (count <= 1) return `${day} às ${first}`;
  return `${day} — ${count} vezes, ${first === last ? first : `${first}–${last}`}`;
}

function readLine(item: AccessLogItemLike, now: Date): string {
  const who = actorName(item.actorType);
  const what = item.resource === "export" ? "exportou um PDF" : `abriu ${readObject(item.resource, item.resourceId)}`;
  return `${who} ${what} ${readTimes(item, now)}`;
}

const STATUSES: Record<string, string> = {
  scheduled: "agendada",
  confirmed: "confirmada",
  attended: "realizada",
  cancelled: "cancelada",
  no_show: "falta",
};

const statusName = (s: string | null) => (s === null ? "" : (STATUSES[s] ?? s));

const priceText = (cents: number | null | undefined) => (cents == null ? "sem valor" : formatBRL(cents));

const METHODS: Record<string, string> = { pix: "Pix", cash: "dinheiro", card: "cartão", transfer: "transferência" };

function paymentLine(who: string, session: string, item: AppointmentHistoryItemLike): string {
  if (item.detail === "no_show_charged") return `${who} cobrou a falta d${session}`;
  if (item.detail === "no_show_waived") return `${who} deixou de cobrar a falta d${session}`;
  if (item.toPayment === "paid") {
    const method = METHODS[item.detail?.split(" ")[0] ?? ""];
    return `${who} registrou o pagamento d${session}${method ? ` (${method})` : ""}`;
  }
  if (item.toPayment === "exempt") return `${who} isentou ${session}`;
  return `${who} voltou ${session} para a receber`;
}

export function appointmentHistoryLine(item: AppointmentHistoryItemLike, now: Date = new Date()): string {
  const who = actorName(item.actorType);
  const by = agent(item.actorType);
  const start = item.toStartsAt ?? item.fromStartsAt;
  const at = (iso: string) => `${dayText(iso, now)} ${timeText(iso)}`;
  const session = start ? `a sessão de ${at(start)}` : "a sessão";
  const sessionDay = start ? `Sessão de ${dayText(start, now)}` : "Sessão";
  const seriesRow = item.appointmentId === null;

  switch (item.action) {
    case "created":
      return `${who} agendou ${session}`;
    case "rescheduled": {
      const from = item.fromStartsAt;
      const to = item.toStartsAt;
      if (!from || !to) return `${sessionDay} remarcada ${by}`;
      return dayText(from, now) === dayText(to, now)
        ? `Sessão de ${dayText(from, now)} remarcada de ${timeText(from)} para ${timeText(to)} ${by}`
        : `Sessão de ${at(from)} remarcada para ${at(to)} ${by}`;
    }
    case "cancelled":
      return `${who} cancelou ${session}`;
    case "attended":
      return `${who} registrou ${session} como realizada`;
    case "no_show":
      return `${who} registrou falta na ${session.replace(/^a /, "")}`;
    case "confirmed":
      // The token link and the portal reach the same confirmation; the history does not record which, so no channel is named.
      return `${who} confirmou ${session}`;
    case "status_changed":
      if (item.toStatus === "scheduled") {
        return `${sessionDay} voltou para agendada ${by}${item.fromStatus ? ` (era ${statusName(item.fromStatus)})` : ""}`;
      }
      return `${sessionDay} passou de ${statusName(item.fromStatus)} para ${statusName(item.toStatus)} ${by}`;
    case "price_changed":
      return item.fromPriceCents == null
        ? `${who} definiu o valor d${session} em ${priceText(item.toPriceCents)}`
        : `${who} alterou o valor d${session} de ${priceText(item.fromPriceCents)} para ${priceText(item.toPriceCents)}`;
    case "payment_changed":
      return paymentLine(who, session, item);
    case "receipt_issued":
      return `${who} marcou o recibo d${session} como emitido${item.detail ? ` em ${item.detail.split("-").reverse().join("/")}` : ""}`;
    case "receipt_cleared":
      return `${who} desfez a marcação de recibo emitido d${session}`;
    case "comprovante_emailed":
      return `${who} enviou o comprovante de pagamento d${session} por e-mail`;
    case "billing_type_changed":
      return `${who} mudou o tipo d${session} (${item.detail?.replace("→", " para ").replace("convenio", "convênio") ?? "financeiro"})`;
    case "series_created":
      return start ? `${who} criou uma série de sessões a partir de ${at(start)}` : `${who} criou uma série de sessões`;
    case "series_split":
      if (seriesRow) return start ? `${who} alterou a série a partir de ${at(start)}` : `${who} alterou a série`;
      if (item.toStartsAt === null) return `${who} removeu ${session} ao alterar a série`;
      return `${who} alterou a série da ${session.replace(/^a /, "")}`;
    case "series_ended":
      return `${who} encerrou uma série de sessões`;
    case "block_cancelled":
      return `${who} cancelou ${session} ao bloquear a agenda`;
    default:
      return `${who} alterou ${session}`;
  }
}

export function accessLogLine(item: AccessLogItemLike, now: Date = new Date()): string {
  if (item.kind === "read") return readLine(item, now);
  return appointmentHistoryLine(
    {
      actorType: item.actorType,
      action: item.action ?? "",
      fromStartsAt: item.fromStartsAt,
      toStartsAt: item.toStartsAt,
      fromStatus: item.fromStatus,
      toStatus: item.toStatus,
      at: item.lastAt,
      appointmentId: item.appointmentId,
    },
    now,
  );
}

// Where an entry's link goes: the single note or document that was opened.
export function accessLogTarget(item: AccessLogItemLike): { kind: "note" | "document"; id: string } | null {
  if (item.kind !== "read" || item.resourceId === null) return null;
  if (item.resource === "note" || item.resource === "document") return { kind: item.resource, id: item.resourceId };
  return null;
}
