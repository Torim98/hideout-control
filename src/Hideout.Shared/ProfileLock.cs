using System.Security.Cryptography;
using System.Text;

namespace Hideout.Shared;

public enum ProfileResult { Done, WrongPassword, TooManyTries, TooShort, SignedOut, Unknown }

/// <summary>Ein Profil in der Liste der Anmeldung. Der Name fehlt, solange es keinen Charakter gibt.</summary>
public sealed record ProfileEntry(string Id, string Login, string? Name, bool Locked);

/// <param name="Password">Jetziges Kennwort, nur nötig bei einem geschützten Profil.</param>
/// <param name="Wanted">Neues Kennwort, leer hebt den Schutz auf.</param>
public sealed record ProfilePassword(string Id, string? Password, string? Wanted);
public sealed record ProfileLogin(string Id, string? Password, string? Token);
/// <param name="Token">Damit meldet sich dieser PC künftig von selbst an.</param>
public sealed record ProfileAnswer(ProfileResult Result, string? Token = null);

/// <summary>Kennwortschutz eines Profils. Gespeichert werden nur Prüfsummen, nie das Kennwort oder die Schlüssel der PCs.</summary>
public sealed record ProfileLock
{
    public const int Shortest = 4;
    /// <summary>So lange darf ein PC nach der letzten Anfrage weiterspielen, ohne sich neu anzumelden.</summary>
    public static readonly TimeSpan Trust = TimeSpan.FromHours(24);
    private const int Rounds = 210_000, MostTokens = 10;

    public string Salt { get; init; } = "";
    public string Hash { get; init; } = "";
    /// <summary>Prüfsummen der angemeldeten PCs.</summary>
    public List<string> Tokens { get; init; } = [];
    /// <summary>Adresse eines angemeldeten PCs und wann er zuletzt da war.</summary>
    public Dictionary<string, DateTimeOffset> Devices { get; init; } = [];

    public static ProfileLock Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return new ProfileLock { Salt = Convert.ToHexString(salt), Hash = Convert.ToHexString(Derive(password, salt)) };
    }

    public bool Matches(string? password) => !string.IsNullOrEmpty(password) && CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromHexString(Salt)), Convert.FromHexString(Hash));

    public string AddToken()
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        Tokens.Add(Sum(token));
        if (Tokens.Count > MostTokens) Tokens.RemoveAt(0);
        return token;
    }

    public bool Knows(string? token) => !string.IsNullOrEmpty(token) && Tokens.Contains(Sum(token));

    public bool Trusts(string device, DateTimeOffset now) => Devices.TryGetValue(device, out var seen) && now - seen < Trust;

    private static string Sum(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static byte[] Derive(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, Rounds, HashAlgorithmName.SHA256, 32);
}
