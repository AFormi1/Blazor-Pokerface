using System.Security.Cryptography;
using System.Text;

namespace Pokerface.Services
{
    // Protects existing tables from strangers; playing and creating tables stays open to everybody
    public class TablePasswordService
    {
        public const string ConfigurationKey = "TABLE_PASSWORD";
        public const int MaxFailedAttempts = 3;
        public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(10);

        private readonly string? _password;
        private readonly TimeProvider _timeProvider;
        private readonly Lock _lock = new();
        private readonly Dictionary<string, FailedAttempts> _failedAttempts = [];

        private sealed record FailedAttempts(int Count, DateTimeOffset LastAttempt);

        public TablePasswordService(IConfiguration configuration, TimeProvider timeProvider)
        {
            _password = configuration[ConfigurationKey];
            _timeProvider = timeProvider;
        }

        // Returns the reason for the user when the password is not accepted
        public string? GetError(string? password, string clientKey)
        {
            if (string.IsNullOrEmpty(_password))
                return "Auf diesem Server ist kein Passwort zum Bearbeiten eingerichtet.";

            var now = _timeProvider.GetUtcNow();

            lock (_lock)
            {
                RemoveExpired(now);

                var count = _failedAttempts.TryGetValue(clientKey, out var failed) ? failed.Count : 0;

                if (count >= MaxFailedAttempts)
                    return $"Zu viele Fehlversuche. Bitte {LockDuration.TotalMinutes} Minuten warten.";

                if (IsCorrect(password))
                {
                    _failedAttempts.Remove(clientKey);
                    return null;
                }

                _failedAttempts[clientKey] = new FailedAttempts(count + 1, now);
                return "Das Passwort ist falsch.";
            }
        }

        // Hashed first, so the comparison takes the same time for every length
        private bool IsCorrect(string? password) => CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(password ?? string.Empty)),
            SHA256.HashData(Encoding.UTF8.GetBytes(_password!)));

        private void RemoveExpired(DateTimeOffset now)
        {
            foreach (var (key, failed) in _failedAttempts)
            {
                if (now - failed.LastAttempt >= LockDuration)
                    _failedAttempts.Remove(key);
            }
        }
    }
}
