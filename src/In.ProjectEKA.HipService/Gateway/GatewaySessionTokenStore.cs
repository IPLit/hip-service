namespace In.ProjectEKA.HipService.Gateway
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using In.ProjectEKA.HipService.Logger;

    public sealed class GatewaySessionToken
    {
        public GatewaySessionToken(string authorizationValue, int expiresInSeconds)
        {
            AuthorizationValue = authorizationValue;
            ExpiresInSeconds = expiresInSeconds;
        }

        public string AuthorizationValue { get; }

        public int ExpiresInSeconds { get; }
    }

    /// <summary>
    /// Process-wide cache of the ABDM gateway session token.
    /// Renews proactively once the current time reaches <c>expiresAtUtc - renewalBuffer</c>
    /// (configured via <c>SessionTokenRenewalBufferMinutes</c>).
    /// One refresh runs at a time; callers arriving during a refresh wait and reuse the new token.
    /// </summary>
    public sealed class GatewaySessionTokenStore : IDisposable
    {
        private readonly TimeSpan renewalBuffer;
        private readonly Func<DateTime> clock;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly object sync = new object();
        private string authorizationValue;
        private DateTime refreshAtUtc = DateTime.MinValue;
        private bool disposed;

        public GatewaySessionTokenStore(TimeSpan renewalBuffer, Func<DateTime> utcNow = null)
        {
            this.renewalBuffer = renewalBuffer < TimeSpan.Zero ? TimeSpan.Zero : renewalBuffer;
            clock = utcNow ?? (() => DateTime.UtcNow);
        }

        public static GatewaySessionTokenStore FromConfiguration(GatewayConfiguration configuration)
        {
            var minutes = configuration?.SessionTokenRenewalBufferMinutes ?? 2;
            if (minutes < 0)
                minutes = 2;

            return new GatewaySessionTokenStore(TimeSpan.FromMinutes(minutes));
        }

        public async Task<string> GetOrCreateAsync(
            Func<Task<GatewaySessionToken>> fetch,
            CancellationToken cancellationToken = default)
        {
            if (fetch == null)
                throw new ArgumentNullException(nameof(fetch));

            var now = UtcNow();
            var cached = ReadValidToken(now);
            if (cached != null)
            {
                Log.Debug("Gateway session accessToken is valid and not expired!");
                return cached;
            }

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                now = UtcNow();
                cached = ReadValidToken(now);
                if (cached != null)
                {
                    Log.Debug("Gateway session accessToken is valid and not expired!");
                    return cached;
                }

                var created = await fetch().ConfigureAwait(false);
                if (created == null || string.IsNullOrEmpty(created.AuthorizationValue))
                {
                    // Preserve any existing cached token rather than wiping it on an empty/null response.
                    Log.Debug("Gateway session accessToken is null or empty!");
                    return null;
                }

                if (created.ExpiresInSeconds > 0)
                {
                    var fetchCompletedAtUtc = UtcNow();
                    var expiresAtUtc = fetchCompletedAtUtc.AddSeconds(created.ExpiresInSeconds);
                    var configuredRenewalBuffer = renewalBuffer;
                    var computedRefreshAtUtc = expiresAtUtc - configuredRenewalBuffer;

                    lock (sync)
                    {
                        authorizationValue = created.AuthorizationValue;
                        refreshAtUtc = computedRefreshAtUtc;
                    }
                }

                return created.AuthorizationValue;
            }
            finally
            {
                gate.Release();
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            lock (sync)
            {
                authorizationValue = null;
                refreshAtUtc = DateTime.MinValue;
            }
            gate.Dispose();
        }

        private string ReadValidToken(DateTime now)
        {
            lock (sync)
            {
                if (authorizationValue == null || now >= refreshAtUtc)
                    return null;

                return authorizationValue;
            }
        }

        private DateTime UtcNow()
        {
            return clock();
        }
    }
}
