using System.Security.Cryptography;

namespace Wami.Engine;

/// <summary>
/// The owner lock. You set a PIN the first time you open WAMI; after that every
/// dashboard view and every control (modes, pause, settings) needs it.
///
///  - The PIN is stored only as a salted PBKDF2 hash, in a folder normal accounts can't read.
///  - 5 wrong tries => locked for 5 minutes (stops someone guessing).
///  - An unlock gives the app a random session token that expires after 30 idle minutes.
///  - Forgot it? An *administrator* can reset it (see README). A non-admin account can't,
///    so nobody can lock you out of your own PC.
/// </summary>
public sealed class OwnerAuth
{
    private const string PinKey = "ownerPin";
    private const int Iterations = 200_000;
    private const int MaxFails = 5;
    private static readonly TimeSpan LockoutTime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan SessionIdle = TimeSpan.FromMinutes(30);

    private readonly Store _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, DateTime> _sessions = new();
    private int _fails;
    private DateTime _lockedUntil = DateTime.MinValue;

    public OwnerAuth(Store store) => _store = store;

    public bool HasPin => _store.Get(PinKey) != null;

    public static string? ValidatePin(string? pin) =>
        pin == null || pin.Length < 4 || pin.Length > 32 ? "PIN must be 4-32 characters." : null;

    public string? SetFirstPin(string? pin)
    {
        if (ValidatePin(pin) is { } err) return err;
        lock (_lock)
        {
            if (HasPin) return "A PIN is already set.";
            SavePin(pin!);
        }
        return null;
    }

    public string? ChangePin(string? pin)
    {
        if (ValidatePin(pin) is { } err) return err;
        lock (_lock)
        {
            SavePin(pin!);
            _sessions.Clear(); // log out everything else
        }
        return null;
    }

    /// <summary>Returns a session token, or an error message.</summary>
    public (string? Token, string? Error) Unlock(string? pin)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (now < _lockedUntil)
                return (null, $"Too many wrong tries. Try again in {(int)Math.Ceiling((_lockedUntil - now).TotalMinutes)} min.");

            var stored = _store.Get(PinKey);
            if (stored == null) return (null, "No PIN set yet.");

            if (pin == null || !Verify(pin, stored))
            {
                if (++_fails >= MaxFails) { _fails = 0; _lockedUntil = now + LockoutTime; }
                return (null, "Wrong PIN.");
            }

            _fails = 0;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            _sessions[token] = now;
            return (token, null);
        }
    }

    public bool Check(string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            foreach (var t in _sessions.Where(kv => now - kv.Value > SessionIdle).Select(kv => kv.Key).ToList())
                _sessions.Remove(t);

            if (!_sessions.ContainsKey(token)) return false;
            _sessions[token] = now;
            return true;
        }
    }

    public void Lock(string? token)
    {
        if (token == null) return;
        lock (_lock) _sessions.Remove(token);
    }

    private void SavePin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, Iterations, HashAlgorithmName.SHA256, 32);
        _store.Set(PinKey, $"{Iterations}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}");
    }

    private static bool Verify(string pin, string stored)
    {
        var parts = stored.Split(':');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iter)) return false;
        var salt = Convert.FromBase64String(parts[1]);
        var expected = Convert.FromBase64String(parts[2]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(pin, salt, iter, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
