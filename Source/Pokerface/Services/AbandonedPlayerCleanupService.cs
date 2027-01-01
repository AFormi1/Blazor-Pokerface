namespace Pokerface.Services
{
    // Frees the seats of players whose browser is gone without leaving the table
    public class AbandonedPlayerCleanupService : BackgroundService
    {
        private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);

        private readonly GameSessionService _sessions;
        private readonly ILogger<AbandonedPlayerCleanupService> _logger;

        public AbandonedPlayerCleanupService(GameSessionService sessions, ILogger<AbandonedPlayerCleanupService> logger)
        {
            _sessions = sessions;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(CheckInterval);

            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await _sessions.RemoveAbandonedPlayersAsync();
                }
                catch (Exception ex)
                {
                    // An exception leaving this method would stop the whole app
                    _logger.LogError(ex, "Removing abandoned players failed");
                }
            }
        }
    }
}
