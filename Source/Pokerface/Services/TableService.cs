using Pokerface.Models;
using Pokerface.Services.DB;
using System.Threading.RateLimiting;

namespace Pokerface.Services
{
    public class TableService
    {
        public const int MaxTables = 50;
        public const int MaxChangesPerClient = 10;

        private readonly DbTableService _tableService;
        private readonly GameSessionService _sessions;
        private readonly TablePasswordService _passwords;
        private readonly SemaphoreSlim _saveGate = new(1, 1);

        private readonly PartitionedRateLimiter<string> _changeLimiter = PartitionedRateLimiter.Create<string, string>(
            clientKey => RateLimitPartition.GetFixedWindowLimiter(clientKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = MaxChangesPerClient,
                Window = TimeSpan.FromMinutes(10)
            }));

        public TableService(DbTableService tableService, GameSessionService sessions, TablePasswordService passwords)
        {
            _tableService = tableService;
            _sessions = sessions;
            _passwords = passwords;
        }

        public async Task<List<TableModel>> GetTablesAsync()
        {
            var items = await _tableService.GetItemsAsync();

            return [.. items
                .OrderBy(t => GetNamePrefix(t.Name))
                .ThenBy(t => GetNumberFromName(t.Name))
                .ThenBy(t => t.Id)];
        }

        public async Task<TableModel?> GetTableByIdAsync(int id)
        {
            return await _tableService.GetItemByIdAsync(id);
        }

        // Returns the reason for the user when the table cannot be saved
        public async Task<string?> SaveTableAsync(TableModel model, bool isNew, string? password, string clientKey)
        {
            await _saveGate.WaitAsync();

            try
            {
                if (GetChangeError(model.Id, isNew, password, clientKey) is { } error)
                    return error;

                if (isNew)
                {
                    if (await _tableService.GetCountAsync() >= MaxTables)
                        return $"Es gibt bereits {MaxTables} Tische. Bitte zuerst einen löschen.";

                    // Somebody else may have used the id since the page was opened
                    model.Id = await GetNextTableIdAsync();
                }
                else if (await _tableService.GetItemByIdAsync(model.Id) == null)
                {
                    return "Der Tisch existiert nicht mehr.";
                }

                await _tableService.SaveItemAsync(model);
                return null;
            }
            finally
            {
                _saveGate.Release();
            }
        }

        // Returns the reason for the user when the table cannot be deleted
        public async Task<string?> DeleteTableAsync(TableModel model, string? password, string clientKey)
        {
            if (GetChangeError(model.Id, false, password, clientKey) is { } error)
                return error;

            await _tableService.DeleteItemAsync(model);
            return null;
        }

        private string? GetChangeError(int tableId, bool isNew, string? password, string clientKey)
        {
            if (!isNew && _passwords.GetError(password, clientKey) is { } passwordError)
                return passwordError;

            if (!isNew && _sessions.IsTableInUse(tableId))
                return "An diesem Tisch wird gerade gespielt.";

            using var lease = _changeLimiter.AttemptAcquire(clientKey);
            return lease.IsAcquired ? null : "Zu viele Änderungen. Bitte 10 Minuten warten.";
        }

        public async Task<bool> IsTableNameUniqueAsync(int id, string desiredName)
        {
            var tables = await _tableService.GetItemsAsync();
            return !tables.Where(x => x.Id != id).Any(t => t.Name.Equals(desiredName, StringComparison.OrdinalIgnoreCase));
        }

        public async Task<TableModel> CreateNewTableAsync()
        {
            int nextID = await GetNextTableIdAsync();

            TableModel newTable = new TableModel
            {
                Id = nextID,
                Name = $"Neuer Tisch {nextID}"
            };

            return newTable;
        }

        public async Task<int> GetNextTableIdAsync()
        {
            var tables = await GetTablesAsync();

            var usedIds = tables
                .Select(t => t.Id)
                .Where(id => id > 0)
                .OrderBy(id => id)
                .ToList();

            int expectedId = 1;

            foreach (var id in usedIds)
            {
                if (id == expectedId)
                {
                    expectedId++;
                }
                else if (id > expectedId)
                {
                    // gap found
                    break;
                }
            }

            return expectedId;
        }

        private static string GetNamePrefix(string name)
        {
            // everything before the number
            return new string(name.TakeWhile(c => !char.IsDigit(c)).ToArray()).Trim();
        }

        private static int GetNumberFromName(string name)
        {
            var numberPart = new string(name.Where(char.IsDigit).ToArray());
            return int.TryParse(numberPart, out var number) ? number : int.MaxValue;
        }

    }
}
