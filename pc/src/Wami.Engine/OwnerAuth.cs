using System.Security.Cryptography;
using System.Text.Json;

namespace Wami.Engine;

/// <summary>
/// The owner lock. You set a PIN the first time you open WAMI; after that every
/// dashboard view and every control (profiles, pause, settings) needs it.
///
///  - The PIN is stored only as a salted PBKDF2 hash, in a folder normal accounts can't read.
///  - Wrong tries are counted PER WINDOWS ACCOUNT (audit M-1), so someone using another account
///    can't lock the owner out. After 5 wrong tries that account must wait 1 minute, then 2, 4, 8...
///    up to 24 hours. The count is saved to disk, so restarting WAMI doesn't reset it.
///  - New and changed PINs must be 6+ characters; changing the PIN needs the current PIN (M-2).
///  - An unlock gives the app a random session token that expires after 30 idle minutes. The token
///    only works for the Windows account that unlocked (audit L-3): copied to another account, it's useless.
///  - Forgot it? An *administrator* can reset it (see README).
/// </summary>
public sealed class OwnerAuth
{
    private const string PinKey = "ownerPin";
    private const string FailsKey = "pinFails";
    private const int Iterations = 200_000;
    private const int FreeTries = 5;
    public const int MinPinLength = 6;
    private static readonly TimeSpan MaxWait = TimeSpan.FromHours(24);
    public static readonly TimeSpan SessionIdle = TimeSpan.FromMinutes(30);

    private sealed class FailState
    {
        public int Fails { get; set; }
        public DateTime LockedUntilUtc { get; set; }
    }

    private readonly Store _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime Seen, string Client)> _sessions = new();
    private readonly Dictionary<string, FailState> _fails;

    public OwnerAuth(Store store)
    {
        _store = store;
        _fails = LoadFails();
    }

    public bool HasPin => _store.Get(PinKey) != null;

    public static string? ValidateNewPin(string? pin) =>
        pin == null || pin.Length < MinPinLength || pin.Length > 64
            ? $"PIN must be {MinPinLength}-64 characters."
            : pin.Distinct().Count() == 1 || "0123456789012345678901234567890".Contains(pin) || "9876543210987654321098765432109".Contains(pin)
                ? "That PIN is too easy to guess (like 111111 or 123456). Pick another."
                : null;

    public string? SetFirstPin(string? pin)
    {
        if (ValidateNewPin(pin) is { } err) return err;
        lock (_lock)
        {
            if (HasPin) return "A PIN is already set.";
            SavePin(pin!);
        }
        return null;
    }

    /// <summary>Change the PIN. Needs the current PIN, checked with the same per-account lockout.</summary>
    public string? ChangePin(string? currentPin, string? newPin, string client)
    {
        if (ValidateNewPin(newPin) is { } err) return err;
        lock (_lock)
        {
            if (CheckPinLocked(currentPin, client) is { } wrong) return wrong == "Wrong PIN." ? "Your current PIN is wrong." : wrong;
            SavePin(newPin!);
            _sessions.Clear(); // log out everything else
        }
        return null;
    }

    /// <summary>Returns a session token (and whether the PIN is weak), or an error message.</summary>
    public (string? Token, bool WeakPin, string? Error) Unlock(string? pin, string client)
    {
        lock (_lock)
        {
            if (CheckPinLocked(pin, client) is { } err) return (null, false, err);
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            _sessions[token] = (DateTime.UtcNow, client);
            return (token, pin!.Length < MinPinLength, null);
        }
    }

    /// <summary>Checks a PIN for one Windows account, applying and updating its lockout. Null = correct.</summary>
    private string? CheckPinLocked(string? pin, string client)
    {
        var now = DateTime.UtcNow;
        _fails.TryGetValue(client, out var state);
        if (state != null && now < state.LockedUntilUtc)
            return $"Too many wrong tries from this Windows account. Try again in {Wait(state.LockedUntilUtc - now)}.";

        var stored = _store.Get(PinKey);
        if (stored == null) return "No PIN set yet.";

        if (pin != null && Verify(pin, stored))
        {
            if (_fails.Remove(client)) SaveFails();
            return null;
        }

        state ??= new FailState();
        state.Fails++;
        if (state.Fails >= FreeTries)
        {
            var minutes = Math.Pow(2, state.Fails - FreeTries); // 1, 2, 4, 8 ... minutes
            var wait = TimeSpan.FromMinutes(Math.Min(minutes, MaxWait.TotalMinutes));
            state.LockedUntilUtc = now + wait;
        }
        _fails[client] = state;
        SaveFails();
        return state.Fails >= FreeTries
            ? $"Wrong PIN. Too many wrong tries - wait {Wait(state.LockedUntilUtc - now)}."
            : "Wrong PIN.";
    }

    private static string Wait(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{Math.Ceiling(t.TotalHours)} h" : $"{Math.Max(1, Math.Ceiling(t.TotalMinutes))} min";

    public bool Check(string? token, string client)
    {
        if (string.IsNullOrEmpty(token)) return false;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            foreach (var t in _sessions.Where(kv => now - kv.Value.Seen > SessionIdle).Select(kv => kv.Key).ToList())
                _sessions.Remove(t);

            if (!_sessions.TryGetValue(token, out var s) || s.Client != client) return false;
            _sessions[token] = (now, s.Client);
            return true;
        }
    }

    public void Lock(string? token, string client)
    {
        if (token == null) return;
        lock (_lock)
            if (_sessions.TryGetValue(token, out var s) && s.Client == client) _sessions.Remove(token);
    }

    private Dictionary<string, FailState> LoadFails()
    {
        try
        {
            var json = _store.Get(FailsKey);
            return json == null ? new() : JsonSerializer.Deserialize<Dictionary<string, FailState>>(json) ?? new();
        }
        catch { return new(); }
    }

    private void SaveFails() => _store.Set(FailsKey, _fails.Count == 0 ? null : JsonSerializer.Serialize(_fails));

    private void SavePin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, Iterations, HashAlgorithmName.SHA256, 32);
        _store.Set(PinKey, $"{Iterations}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}");
    }

    private static bool Verify(string pin, string stored)
    {
        try
        {
            var parts = stored.Split(':');
            if (parts.Length != 3 || !int.TryParse(parts[0], out var iter) || iter < 1000) return false;
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(pin, salt, iter, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}
