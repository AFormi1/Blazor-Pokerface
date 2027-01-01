using Microsoft.Extensions.Configuration;
using Pokerface.Enums;
using Pokerface.Models;
using Pokerface.Services;
using Pokerface.Services.DB;

namespace Pokerface.Tests
{
    public sealed class AbuseProtectionTests : IAsyncLifetime
    {
        private const string Client = "203.0.113.5";
        private const string OtherClient = "203.0.113.6";

        private readonly string _folder = Directory.CreateTempSubdirectory("pokerface-tests").FullName;
        private readonly string _password = Guid.NewGuid().ToString();
        private readonly ManualTimeProvider _time = new();
        private readonly DbTableService _database;
        private readonly GameSessionService _sessions;
        private readonly TableService _tables;

        public AbuseProtectionTests()
        {
            _database = new DbTableService(new BaseDataBase("Table.db", _folder));
            _sessions = new GameSessionService(_database, _time);
            _tables = CreateTableService(_password);
        }

        private TableService CreateTableService(string? password)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [TablePasswordService.ConfigurationKey] = password })
                .Build();

            return new TableService(_database, _sessions, new TablePasswordService(configuration, _time));
        }

        private sealed class ManualTimeProvider : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => Now;
        }

        public async Task InitializeAsync()
        {
            await _database.Init();

            // Without forced bets, so the first player may bet at once
            foreach (var id in new[] { 1, 2 })
                await _database.SaveItemAsync(new TableModel { Id = id, Name = $"Tisch {id}", Ante = 0, SmallBlind = 0, BigBlind = 0 });
        }

        public async Task DisposeAsync()
        {
            await _database.DataBase.Database.CloseAsync();
            Directory.Delete(_folder, true);
        }

        private async Task<PlayerModel> JoinAsync(string name, string client = Client, int tableId = 1)
        {
            var result = await _sessions.JoinGameSessionAsync(tableId, name, client);
            Assert.Null(result.Error);
            return _sessions.GetGameSessionById(tableId)!.GetPlayerById(result.PlayerId!.Value)!;
        }

        private async Task<(GameSessionModel Session, PlayerModel Next, PlayerModel Other)> StartGameAsync()
        {
            var players = new[] { await JoinAsync("Anna"), await JoinAsync("Bert") };
            var session = _sessions.GetGameSessionById(1)!;
            await _sessions.StartGameAsync(session);
            return (session, players.Single(p => p.IsNext), players.Single(p => !p.IsNext));
        }

        private async Task BetAsync(GameSessionModel session, PlayerModel player, int amount)
        {
            var bet = session.AvailableActions!.Single(a => a.ActionType == EnumPlayerAction.Bet);
            bet.SelectedAmount = amount;
            await _sessions.CommitActionAsync(session, player, bet);
        }

        [Fact]
        public async Task TableTakesNoMorePlayersThanSeats()
        {
            for (var i = 0; i < TableModel.MaxPlayers; i++)
                await JoinAsync($"P{i}", i % 2 == 0 ? Client : OtherClient);

            Assert.NotNull((await _sessions.JoinGameSessionAsync(1, "TooMany", "203.0.113.7")).Error);
            Assert.Equal(TableModel.MaxPlayers, _sessions.GetGameSessionById(1)!.CurrentGame.PlayersPending.Count);
        }

        [Fact]
        public async Task OneClientCannotFillSeveralTables()
        {
            for (var i = 0; i < GameSessionService.MaxPlayersPerClient; i++)
                await JoinAsync($"P{i}");

            Assert.NotNull((await _sessions.JoinGameSessionAsync(2, "Next", Client)).Error);
            await JoinAsync("Next", OtherClient, 2);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("123456789012345678901")]
        public async Task RejectsUnusablePlayerNames(string name)
        {
            Assert.NotNull((await _sessions.JoinGameSessionAsync(1, name, Client)).Error);
        }

        [Fact]
        public async Task DeletedTableCannotBeJoined()
        {
            Assert.NotNull((await _sessions.JoinGameSessionAsync(99, "Anna", Client)).Error);
        }

        [Fact]
        public async Task AbandonedPlayersAreRemovedAfterTheGracePeriod()
        {
            var connected = await JoinAsync("Anna");
            var gone = await JoinAsync("Bert");
            _sessions.RegisterConnection(connected);
            _sessions.RegisterConnection(gone);
            _sessions.RegisterDisconnect(gone);

            await _sessions.RemoveAbandonedPlayersAsync();
            Assert.Equal(2, _sessions.GetGameSessionById(1)!.CurrentGame.PlayersPending.Count);

            _time.Now += GameSessionService.AbandonedAfter;
            await _sessions.RemoveAbandonedPlayersAsync();
            Assert.Equal([connected], _sessions.GetGameSessionById(1)!.CurrentGame.PlayersPending);

            _sessions.RegisterDisconnect(connected);
            _time.Now += GameSessionService.AbandonedAfter;
            await _sessions.RemoveAbandonedPlayersAsync();
            Assert.Null(_sessions.GetGameSessionById(1));
        }

        [Fact]
        public async Task ReloadedPageKeepsTheSeat()
        {
            var player = await JoinAsync("Anna");
            _sessions.RegisterConnection(player);
            _sessions.RegisterDisconnect(player);
            _sessions.RegisterConnection(player);

            _time.Now += TimeSpan.FromHours(1);
            await _sessions.RemoveAbandonedPlayersAsync();

            Assert.NotNull(_sessions.GetGameSessionById(1));
        }

        [Fact]
        public async Task RoundEndsWhenAllPlayersAreGone()
        {
            var (session, next, other) = await StartGameAsync();
            session.CurrentGame.CurrentRound = BettingRound.Ante;

            // Was an endless loop; on a thread of its own, so the test fails instead of hanging
            await Task.Run(async () =>
            {
                await _sessions.RemovePlayerFromSessionAsync(session, other);
                await _sessions.RemovePlayerFromSessionAsync(session, next);
            }).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Null(_sessions.GetGameSessionById(1));
        }

        [Theory]
        [InlineData(-1000, 5)]
        [InlineData(int.MinValue, 5)]
        [InlineData(20, 20)]
        [InlineData(int.MaxValue, 100)]
        public async Task BetStaysBetweenMinimumAndStack(int selected, int expectedBet)
        {
            var (session, next, _) = await StartGameAsync();

            await BetAsync(session, next, selected);

            Assert.Equal(100 - expectedBet, next.RemainingStack);
            Assert.Equal(expectedBet, session.CurrentGame.Pot);
        }

        [Fact]
        public async Task ActionThatIsNotOfferedIsIgnored()
        {
            var (session, next, _) = await StartGameAsync();

            await _sessions.CommitActionAsync(session, next, new ActionOption(EnumPlayerAction.Bet, 5) { SelectedAmount = 20 });

            Assert.True(next.IsNext);
            Assert.Equal(0, session.CurrentGame.Pot);
        }

        [Fact]
        public async Task RunningGameCannotBeRestarted()
        {
            var (session, next, _) = await StartGameAsync();
            await BetAsync(session, next, 20);

            await _sessions.StartGameAsync(session);

            Assert.Equal(20, session.CurrentGame.Pot);
        }

        [Fact]
        public async Task TableInUseCannotBeChangedOrDeleted()
        {
            await JoinAsync("Anna");
            var table = (await _tables.GetTableByIdAsync(1))!;

            Assert.NotNull(await _tables.SaveTableAsync(table, false, _password, OtherClient));
            Assert.NotNull(await _tables.DeleteTableAsync(table, _password, OtherClient));
            Assert.NotNull(await _tables.GetTableByIdAsync(1));
        }

        [Fact]
        public async Task ExistingTablesNeedThePassword()
        {
            var table = (await _tables.GetTableByIdAsync(1))!;

            Assert.NotNull(await _tables.DeleteTableAsync(table, null, Client));
            Assert.NotNull(await _tables.SaveTableAsync(table, false, _password + "x", Client));
            Assert.Null(await _tables.SaveTableAsync(table, false, _password, Client));
            Assert.Null(await _tables.DeleteTableAsync(table, _password, Client));
        }

        [Fact]
        public async Task WrongPasswordsLockTheClientForAWhile()
        {
            var table = (await _tables.GetTableByIdAsync(1))!;

            for (var i = 0; i < TablePasswordService.MaxFailedAttempts; i++)
                Assert.NotNull(await _tables.DeleteTableAsync(table, "wrong", Client));

            Assert.NotNull(await _tables.SaveTableAsync(table, false, _password, Client));
            Assert.Null(await _tables.SaveTableAsync(table, false, _password, OtherClient));

            _time.Now += TablePasswordService.LockDuration;
            Assert.Null(await _tables.SaveTableAsync(table, false, _password, Client));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task MissingPasswordSettingAllowsNoChanges(string? setting)
        {
            var tables = CreateTableService(setting);
            var table = (await tables.GetTableByIdAsync(1))!;

            Assert.NotNull(await tables.DeleteTableAsync(table, setting, Client));
        }

        [Fact]
        public async Task ChangesPerClientAreLimited()
        {
            for (var i = 0; i < TableService.MaxChangesPerClient; i++)
                Assert.Null(await _tables.SaveTableAsync(await _tables.CreateNewTableAsync(), true, null, Client));

            Assert.NotNull(await _tables.SaveTableAsync(await _tables.CreateNewTableAsync(), true, null, Client));
            Assert.Null(await _tables.SaveTableAsync(await _tables.CreateNewTableAsync(), true, null, OtherClient));
        }

        [Fact]
        public async Task NumberOfTablesIsLimited()
        {
            for (var id = 3; id <= TableService.MaxTables; id++)
                await _database.SaveItemAsync(new TableModel { Id = id, Name = $"Tisch {id}" });

            Assert.NotNull(await _tables.SaveTableAsync(await _tables.CreateNewTableAsync(), true, null, Client));
            Assert.Equal(TableService.MaxTables, await _database.GetCountAsync());
        }

        [Fact]
        public async Task NewTablesNeverOverwriteEachOther()
        {
            var first = await _tables.CreateNewTableAsync();
            var second = await _tables.CreateNewTableAsync();

            Assert.Null(await _tables.SaveTableAsync(first, true, null, Client));
            Assert.Null(await _tables.SaveTableAsync(second, true, null, OtherClient));

            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal(4, await _database.GetCountAsync());
        }
    }
}
