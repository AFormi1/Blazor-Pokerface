using System.Collections.Concurrent;
using Pokerface.Models;
using Pokerface.Services.DB;

namespace Pokerface.Services
{
    public class GameSessionService
    {
        public const int MaxPlayerNameLength = 20;

        // Players at home share one address; a full table of them must be possible
        public const int MaxPlayersPerClient = 8;

        // Long enough for reloading the page
        public static readonly TimeSpan AbandonedAfter = TimeSpan.FromMinutes(1);

        private readonly DbTableService _tableService;
        private readonly TimeProvider _timeProvider;
        private readonly ConcurrentDictionary<int, GameSessionModel> _sessions = new();

        // Several browsers act on the same table at the same time
        private readonly SemaphoreSlim _gate = new(1, 1);

        public EventHandler<TableModel>? CurrentTableUsersChanged;

        public GameSessionService(DbTableService tableService, TimeProvider timeProvider)
        {
            _tableService = tableService;
            _timeProvider = timeProvider;
        }

        public GameSessionModel? GetGameSessionById(int sessionId) => _sessions.GetValueOrDefault(sessionId);

        public bool IsTableInUse(int tableId) => GetGameSessionById(tableId)?.CurrentGame.PlayersPending.Count > 0;

        public async Task<JoinResult> JoinGameSessionAsync(int tableId, string playerName, string clientKey)
        {
            var name = playerName.Trim();

            if (name.Length is 0 or > MaxPlayerNameLength)
                return new JoinResult(null, $"Der Spielername muss 1 bis {MaxPlayerNameLength} Zeichen lang sein!");

            await _gate.WaitAsync();

            try
            {
                if (_sessions.Values.Sum(s => s.CurrentGame.PlayersPending.Count(p => p.ClientKey == clientKey)) >= MaxPlayersPerClient)
                    return new JoinResult(null, $"Von deinem Anschluss spielen bereits {MaxPlayersPerClient} Spieler!");

                var session = GetGameSessionById(tableId);

                if (session == null)
                {
                    // Not the table of the page: it may have been changed or deleted meanwhile
                    var table = await _tableService.GetItemByIdAsync(tableId);

                    if (table == null)
                        return new JoinResult(null, "Der Tisch existiert nicht mehr!");

                    session = new GameSessionModel(_tableService, table);
                    _sessions[tableId] = session;
                }

                var players = session.CurrentGame.PlayersPending;

                if (players.Count >= TableModel.MaxPlayers)
                    return new JoinResult(null, "Maximale Spieleranzahl erreicht!");

                if (players.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    return new JoinResult(null, "Spielername bereits vorhanden!");

                int freeChair = Enumerable
                    .Range(1, TableModel.MaxPlayers)
                    .Except(players.Select(p => p.Chair))
                    .First();

                var player = new PlayerModel(freeChair, name)
                {
                    ClientKey = clientKey,
                    DisconnectedAt = _timeProvider.GetUtcNow()
                };

                session.AddPlayer(player);
                CurrentTableUsersChanged?.Invoke(this, session.CurrentGame);

                return new JoinResult(player.Id, null);
            }
            finally
            {
                _gate.Release();
            }
        }

        public void RegisterConnection(PlayerModel player)
        {
            lock (player)
            {
                player.Connections++;
                player.DisconnectedAt = null;
            }
        }

        public void RegisterDisconnect(PlayerModel player)
        {
            lock (player)
            {
                if (--player.Connections == 0)
                    player.DisconnectedAt = _timeProvider.GetUtcNow();
            }
        }

        public async Task StartGameAsync(GameSessionModel session)
        {
            await _gate.WaitAsync();

            try
            {
                session.StartGame();
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task CommitActionAsync(GameSessionModel session, PlayerModel player, ActionOption option)
        {
            await _gate.WaitAsync();

            try
            {
                // A late click may belong to an earlier turn
                if (session.AvailableActions?.Contains(option) == true)
                    await player.TakeActionAsync(option);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task RemovePlayerFromSessionAsync(GameSessionModel session, PlayerModel player)
        {
            await _gate.WaitAsync();

            try
            {
                await RemovePlayerAsync(session, player);
                await CloseSessionIfEmptyAsync(session);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task RemoveAbandonedPlayersAsync()
        {
            var disconnectedBefore = _timeProvider.GetUtcNow() - AbandonedAfter;

            await _gate.WaitAsync();

            try
            {
                foreach (var session in _sessions.Values)
                {
                    foreach (var player in session.CurrentGame.PlayersPending.Where(p => p.DisconnectedAt <= disconnectedBefore))
                        await RemovePlayerAsync(session, player);

                    await CloseSessionIfEmptyAsync(session);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task RemovePlayerAsync(GameSessionModel session, PlayerModel player)
        {
            if (!session.CurrentGame.PlayersPending.Contains(player))
                return;

            await session.RemovePlayer(player);
            CurrentTableUsersChanged?.Invoke(this, session.CurrentGame);
        }

        private async Task CloseSessionIfEmptyAsync(GameSessionModel session)
        {
            if (session.CurrentGame.PlayersPending.Count > 0 || !_sessions.TryRemove(session.CurrentGame.Id, out _))
                return;

            await session.DisposeAsync();
        }
    }
}
