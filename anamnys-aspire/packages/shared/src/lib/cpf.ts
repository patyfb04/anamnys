// CPF helpers for the receipt data (F-69). Same rule as the server's Finance/Cpf.cs: strip "." "-" and spaces, 11 digits,
// not all equal, both check digits valid. The server stores 11 bare digits.

export const CPF_INVALID = "CPF inválido.";

export const cpfDigits = (text: string): string => text.replace(/[.\-\s]/g, "");

export function isValidCpf(text: string): boolean {
  const d = cpfDigits(text);
  if (!/^\d{11}$/.test(d) || /^(\d)\1{10}$/.test(d)) return false;
  const check = (len: number) => {
    let sum = 0;
    for (let i = 0; i < len; i++) sum += Number(d[i]) * (len + 1 - i);
    const rest = (sum * 10) % 11;
    return rest === 10 ? 0 : rest;
  };
  return check(9) === Number(d[9]) && check(10) === Number(d[10]);
}

// Progressive mask for typing and display: "12345678901" -> "123.456.789-01"; anything but digits is dropped.
export function formatCpf(text: string): string {
  const d = text.replace(/\D/g, "").slice(0, 11);
  if (d.length <= 3) return d;
  if (d.length <= 6) return `${d.slice(0, 3)}.${d.slice(3)}`;
  if (d.length <= 9) return `${d.slice(0, 3)}.${d.slice(3, 6)}.${d.slice(6)}`;
  return `${d.slice(0, 3)}.${d.slice(3, 6)}.${d.slice(6, 9)}-${d.slice(9)}`;
}
