using System.Threading.RateLimiting;
using Pokerface.Helpers;

namespace Pokerface.Extensions
{
    // The app has no sign-in, so these limits keep a single visitor from using up the server
    public static class ClientRateLimitExtensions
    {
        private const string CircuitPath = "/_blazor";

        private const int RequestsPerMinute = 120;

        // Players at home share one address, and every open tab is a connection of its own
        private const int CircuitsPerClient = 20;
        private const int CircuitsInTotal = 200;

        public static void AddClientRateLimits(this IServiceCollection services)
        {
            services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.OnRejected = async (context, cancellationToken) =>
                    await context.HttpContext.Response.WriteAsync("Zu viele Anfragen. Bitte kurz warten.", cancellationToken);

                options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                    PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPartition.GetFixedWindowLimiter(
                        ClientAddress.GetKey(context.Connection.RemoteIpAddress),
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = RequestsPerMinute, Window = TimeSpan.FromMinutes(1) })),
                    CreateCircuitLimiter(context => ClientAddress.GetKey(context.Connection.RemoteIpAddress), CircuitsPerClient),
                    CreateCircuitLimiter(_ => string.Empty, CircuitsInTotal));
            });
        }

        // The request of a Blazor connection runs as long as the connection is open
        private static PartitionedRateLimiter<HttpContext> CreateCircuitLimiter(Func<HttpContext, string> getKey, int permitLimit)
        {
            return PartitionedRateLimiter.Create<HttpContext, string>(context => context.Request.Path == CircuitPath
                ? RateLimitPartition.GetConcurrencyLimiter(getKey(context), _ => new ConcurrencyLimiterOptions { PermitLimit = permitLimit })
                : RateLimitPartition.GetNoLimiter("other"));
        }
    }
}
