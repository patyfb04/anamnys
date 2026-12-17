// Money in integer cents (F-72): "R$ 1.234,56" for display, "150", "150,00", "1.234,56" accepted as input.

const MAX_CENTS = 10_000_000;

const brl = new Intl.NumberFormat("pt-BR", { style: "currency", currency: "BRL" });

// Intl separates the symbol with a no-break space; normal text keeps it a plain space ("R$ 1.234,56").
export function formatBRL(cents: number): string {
  return brl.format(cents / 100).replace(/\u00a0/g, " ");
}

// What a field shows for a stored amount: "150,00", "" for none.
export function centsToInput(cents: number | null | undefined): string {
  return cents == null ? "" : (cents / 100).toFixed(2).replace(".", ",");
}

// "150" -> 15000, "150,5" -> 15050, "1.234,56" -> 123456; a negative, junk or more than two decimals -> null.
export function parseBRL(text: string): number | null {
  let s = text.replace(/R\$/gi, "").replace(/\s/g, "");
  if (s === "" || !/^[0-9.,]+$/.test(s)) return null;
  if (s.includes(",")) {
    if (s.split(",").length > 2) return null;
    s = s.replace(/\./g, "").replace(",", ".");
  } else if (/^[0-9]{1,3}(\.[0-9]{3})+$/.test(s)) {
    s = s.replace(/\./g, "");
  }
  if (!/^[0-9]+(\.[0-9]{1,2})?$/.test(s)) return null;
  const cents = Math.round(Number(s) * 100);
  return cents <= MAX_CENTS ? cents : null;
}

// The sum of the sessions that have a price; a session "sem valor" (null) stays out.
export function sumCents(prices: ReadonlyArray<number | null | undefined>): number {
  return prices.reduce<number>((sum, p) => sum + (p ?? 0), 0);
}
