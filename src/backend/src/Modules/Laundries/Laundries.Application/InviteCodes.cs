using System.Security.Cryptography;
using System.Text;

namespace Laundry.Laundries.Application;

// The one place for the invite code: how it is made, how it is cleaned up and how it is stored.
// A code is shown to the Admin once; only its hash is kept. Joining uses the same Normalize and
// Hash, so the code that was made and the code that is typed meet in the same value.
public static class InviteCodes
{
    // No 0, 1, I, O or letters that look like them: a code is read aloud and typed by hand.
    // 32 characters, so every character carries exactly 5 bits.
    public const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    public const int Length = 10;

    // Ten characters from a cryptographic random generator. GetInt32 draws without bias.
    public static string Generate() =>
        string.Create(Length, 0, static (chars, _) =>
        {
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }
        });

    // What a person typed, made comparable: no spaces around it, upper case.
    public static string Normalize(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    // SHA-256 of the normalized code, as 64 lower-case hex characters. It normalizes first, so a
    // caller cannot forget to. The code has about 50 bits of randomness, so a fast hash is enough,
    // as for the refresh tokens of Identity.
    public static string Hash(string? code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(code))));
}
