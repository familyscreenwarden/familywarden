using System.Security.Cryptography;
using System.Text;

namespace FamilyScreenWarden.Core;

/// <summary>Emergency codes: HMAC-SHA256(secret, "unlock:" + n), first 4 bytes big-endian, mod 1e8. Checked offline.</summary>
public static class UnlockCodes
{
    public static string Compute(string secretBase64, long counter)
    {
        using var h = new HMACSHA256(Convert.FromBase64String(secretBase64));
        var d = h.ComputeHash(Encoding.UTF8.GetBytes($"unlock:{counter}"));
        uint n = ((uint)d[0] << 24) | ((uint)d[1] << 16) | ((uint)d[2] << 8) | d[3];
        return (n % 100_000_000u).ToString("D8");
    }

    public static string Digits(string input) => new(input.Where(char.IsDigit).ToArray());

    /// <summary>
    /// The counter this code belongs to, trying only the next few after the highest one used. Codes the server
    /// voided (ran out or cancelled) are skipped and don't use up the window. Null if none.
    /// </summary>
    public static long? TryMatch(string secretBase64, string input, long highestUsed, int window = 10, ISet<long>? voided = null)
    {
        var code = Digits(input);
        if (code.Length != 8) return null;
        int tried = 0;
        for (long n = highestUsed + 1; tried < window && n <= highestUsed + window + 200; n++)
        {
            if (voided != null && voided.Contains(n)) continue;
            tried++;
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Compute(secretBase64, n)), Encoding.ASCII.GetBytes(code))) return n;
        }
        return null;
    }
}
