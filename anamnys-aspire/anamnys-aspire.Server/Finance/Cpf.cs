namespace Anamnys.Server.Finance;

// design/specs/2026-12-17-session-receipts-design.md §1: a CPF is stored and returned as 11 bare digits; the API accepts it
// formatted (000.000.000-00) or bare.
public static class Cpf
{
    public const string InvalidMessage = "CPF inválido.";

    // The 11 bare digits, or null when the text is not a valid CPF: `.`, `-` and spaces are stripped, all-equal digits are refused
    // and both check digits must match.
    public static string? Normalize(string? text)
    {
        if (text is null)
        {
            return null;
        }
        var digits = new string([.. text.Where(c => c is not ('.' or '-' or ' '))]);
        if (digits.Length != 11 || digits.Any(c => c is < '0' or > '9') || digits.All(c => c == digits[0]))
        {
            return null;
        }
        return CheckDigit(digits, 9) == digits[9] - '0' && CheckDigit(digits, 10) == digits[10] - '0' ? digits : null;
    }

    public static bool IsValid(string? text) => Normalize(text) is not null;

    // 000.000.000-00 from 11 bare digits.
    public static string Format(string digits) => $"{digits[..3]}.{digits[3..6]}.{digits[6..9]}-{digits[9..]}";

    private static int CheckDigit(string digits, int length)
    {
        var sum = 0;
        for (var i = 0; i < length; i++)
        {
            sum += (digits[i] - '0') * (length + 1 - i);
        }
        var rest = sum * 10 % 11;
        return rest == 10 ? 0 : rest;
    }
}
