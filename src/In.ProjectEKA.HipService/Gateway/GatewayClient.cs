using In.ProjectEKA.HipService.Logger;

namespace In.ProjectEKA.HipService.Gateway
{
    using System;
    using System.Net;
    using System.Net.Http;
    using System.Threading.Tasks;
    using Common;
    using Model;
    using static Common.HttpRequestHelper;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Serialization;
    using Optional;

    public interface IGatewayClient
    {
        Task SendDataToGateway<T>(string urlPath, T response, string cmSuffix,string correlationId, string hipId = null, string requestId = null, string linkToken = null);
        Task<GatewaySendResult> TrySendDataToGateway<T>(string urlPath, T response, string cmSuffix, string correlationId, string hipId = null, string requestId = null, string linkToken = null);
        Task<HttpResponseMessage> CallABHAService<T>(HttpMethod method, string baseUrl, string urlPath, T representation,
            string correlationId, string xtoken = null, string tToken = null, string transactionId = null);
    }
    
    public class GatewayClient: IGatewayClient
    {
        private readonly GatewayConfiguration configuration;
        private readonly HttpClient httpClient;
        private readonly GatewaySessionTokenStore tokenStore;
        private readonly object sessionCooldownSync = new object();
        private DateTime sessionCooldownUntilUtc = DateTime.MinValue;
        private static readonly TimeSpan SessionFailureCooldown = TimeSpan.FromSeconds(15);

        public GatewayClient(HttpClient httpClient, GatewayConfiguration gatewayConfiguration)
            : this(httpClient, gatewayConfiguration, null)
        {
        }

        public GatewayClient(
            HttpClient httpClient,
            GatewayConfiguration gatewayConfiguration,
            GatewaySessionTokenStore tokenStore = null)
        {
            this.httpClient = httpClient;
            configuration = gatewayConfiguration;
            this.tokenStore = tokenStore ?? GatewaySessionTokenStore.FromConfiguration(gatewayConfiguration);
        }

        public virtual async Task<Option<string>> Authenticate(string correlationId)
        {
            try
            {
                if (configuration == null)
                    return Option.None<string>();

                var token = await tokenStore
                    .GetOrCreateAsync(async () => await RequestNewSessionAsync().ConfigureAwait(false))
                    .ConfigureAwait(false);
                return string.IsNullOrEmpty(token) ? Option.None<string>() : Option.Some(token);
            }
            catch (Exception exception)
            {
                Log.Error(exception, exception.StackTrace);
                return Option.None<string>();
            }
        }

        private async Task<GatewaySessionToken> RequestNewSessionAsync()
        {
            if (string.IsNullOrWhiteSpace(configuration?.Url))
            {
                Log.Warn("Gateway url is not configured; cannot request a session token.");
                return null;
            }

            lock (sessionCooldownSync)
            {
                if (DateTime.UtcNow < sessionCooldownUntilUtc)
                {
                    Log.Warn(
                        "Skipping gateway session request until {RetryAfterUtc} after a recent failure.",
                        sessionCooldownUntilUtc);
                    return null;
                }
            }

            try
            {
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    var (token, retry) = await RequestSessionOnceAsync().ConfigureAwait(false);
                    if (token != null)
                    {
                        lock (sessionCooldownSync)
                            sessionCooldownUntilUtc = DateTime.MinValue;
                        return token;
                    }

                    if (!retry || attempt == 2)
                        break;
                }

                lock (sessionCooldownSync)
                    sessionCooldownUntilUtc = DateTime.UtcNow.Add(SessionFailureCooldown);
                return null;
            }
            catch (Exception exception)
            {
                Log.Error(exception, exception.StackTrace);
                lock (sessionCooldownSync)
                    sessionCooldownUntilUtc = DateTime.UtcNow.Add(SessionFailureCooldown);
                return null;
            }
        }

        private async Task<(GatewaySessionToken token, bool retry)> RequestSessionOnceAsync()
        {
            var requestId = Guid.NewGuid().ToString();
            var sessionUri = new Uri($"{configuration.Url.Trim().TrimEnd('/')}/{Constants.PATH_SESSIONS}");
            var json = JsonConvert.SerializeObject(new
            {
                clientId = configuration.ClientId?.Trim(),
                clientSecret = configuration.ClientSecret?.Trim(),
                grantType = "client_credentials"
            }, new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore,
                ContractResolver = new DefaultContractResolver
                {
                    NamingStrategy = new CamelCaseNamingStrategy()
                }
            });
            var message = new HttpRequestMessage
            {
                RequestUri = sessionUri,
                Method = HttpMethod.Post,
                Content = CreateJsonContent(json)
            };
            message.Headers.Add("REQUEST-ID", requestId);
            message.Headers.Add("TIMESTAMP", GatewayTimestamp());
            if (!string.IsNullOrWhiteSpace(configuration.CmSuffix))
                message.Headers.Add("X-CM-ID", configuration.CmSuffix.Trim());
            else
                Log.Warn("Gateway cmSuffix is empty. Session request {RequestId} has no X-CM-ID.", requestId);

            var responseMessage = await httpClient.SendAsync(message).ConfigureAwait(false);
            var response = responseMessage.Content == null
                ? string.Empty
                : await responseMessage.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!responseMessage.IsSuccessStatusCode)
            {
                var retry = string.IsNullOrWhiteSpace(response) && IsTransientGatewayStatus(responseMessage.StatusCode);
                Log.Warn(
                    "Failure in getting the token with status code {StatusCode}. Body: {Body}. SessionUrl: {SessionUrl}. RequestId: {RequestId}",
                    responseMessage.StatusCode, response, sessionUri, requestId);
                return (null, retry);
            }

            var definition = new {accessToken = "", tokenType = "", expiresIn = 0};
            var result = JsonConvert.DeserializeAnonymousType(response, definition);
            if (result == null || string.IsNullOrEmpty(result.accessToken) || string.IsNullOrEmpty(result.tokenType))
            {
                Log.Warn(
                    "Gateway session response did not include a token. Body: {Body}. SessionUrl: {SessionUrl}. RequestId: {RequestId}",
                    response, sessionUri, requestId);
                return (null, false);
            }

            var tokenType = char.ToUpper(result.tokenType[0]) + result.tokenType.Substring(1);
            Log.Information(
                "Obtained gateway session token. ExpiresInSeconds: {ExpiresInSeconds}",
                result.expiresIn);
            return (new GatewaySessionToken($"{tokenType} {result.accessToken}", result.expiresIn), false);
        }

        private static bool IsTransientGatewayStatus(HttpStatusCode statusCode)
        {
            return statusCode == HttpStatusCode.InternalServerError
                   || statusCode == HttpStatusCode.ServiceUnavailable
                   || statusCode == HttpStatusCode.GatewayTimeout;
        }

        public virtual async Task SendDataToGateway<T>(string urlPath, T response, string cmSuffix, string correlationId, string hipId = null,string requestId=null, string linkToken = null)
        {
            await TrySendDataToGateway(urlPath, response, cmSuffix, correlationId, hipId, requestId, linkToken)
                .ConfigureAwait(false);
        }

        public virtual async Task<GatewaySendResult> TrySendDataToGateway<T>(string urlPath, T response, string cmSuffix,
            string correlationId, string hipId = null, string requestId = null, string linkToken = null)
        {
            return await PostTo(configuration.Url + urlPath, response, cmSuffix, correlationId, hipId, requestId,
                linkToken).ConfigureAwait(false);
        }

        public virtual async Task<HttpResponseMessage> CallABHAService<T>(HttpMethod method, string baseUrl,string urlPath,
            T representation, string correlationId, string xtoken = null, string tToken = null, string transactionId = null)
        {
            var token = await Authenticate(correlationId).ConfigureAwait(false);
            HttpResponseMessage response = null;
            if (token.HasValue)
            {
                try
                {
                    Log.Information("Initiating Request to ABHA Service for URI {@uri} with method {@method}", baseUrl + urlPath,method);
                    Log.Debug("Request Payload {@payload}", representation);
                    response = await httpClient
                        .SendAsync(CreateHttpRequest(method, baseUrl + urlPath, representation, token.ValueOr(String.Empty),
                            configuration.CmSuffix, correlationId, xtoken, tToken, transactionId))
                        .ConfigureAwait(false);
                    Log.Information("Response Status from ABHA Service for URI {@uri} is {@status}", baseUrl + urlPath, response.StatusCode);
                    if (response?.Content != null)
                    {
                        var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Log.Debug("Response Payload {@payload}", responseBody);
                    }
                }
                catch (Exception exception)
                {
                    Log.Error(exception, exception.StackTrace);
                }
            }
            return response;
        }

        private async Task<GatewaySendResult> PostTo<T>(string gatewayUrl, T representation, string cmSuffix, string correlationId, string hipId, string requestId, string linkToken = null)
        {
            try
            {
                var token = await Authenticate(correlationId).ConfigureAwait(false);
                if (!token.HasValue)
                {
                    Log.Warn("Failed to obtain gateway access token; skipping request to {GatewayUrl}", gatewayUrl);
                    return GatewaySendResult.Failure;
                }

                try
                {
                    var accessToken = token.ValueOr(String.Empty);
                    Log.Information("Initiating Request to Gateway for URI {@uri}", gatewayUrl);
                    Log.Debug("Request Payload {@payload}", representation);
                    var responseMessage = await httpClient
                        .SendAsync(CreateHttpRequest(HttpMethod.Post, gatewayUrl, representation, accessToken,
                            cmSuffix, correlationId, hipId: hipId, requestId: requestId, linkToken: linkToken))
                        .ConfigureAwait(false);
                    Log.Information("Response Status from Gateway for URI {@uri} is {@status}", gatewayUrl,
                        responseMessage.StatusCode);
                    var responseBody = await responseMessage.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Log.Debug("Response Payload {@payload}", responseBody);
                    if (!responseMessage.IsSuccessStatusCode)
                    {
                        if (IsDuplicateHipLink(responseBody))
                        {
                            Log.Warn(
                                "Gateway reports care context already linked for URI {@uri}. Body: {@body}",
                                gatewayUrl, responseBody);
                            return GatewaySendResult.DuplicateLink;
                        }

                        Log.Warn(
                            "Gateway returned non-success status {@status} for URI {@uri}. Body: {@body}",
                            responseMessage.StatusCode, gatewayUrl, responseBody);
                        return GatewaySendResult.Failure;
                    }
                    return GatewaySendResult.Success;
                }
                catch (Exception exception)
                {
                    Log.Error(exception, exception.StackTrace);
                    return GatewaySendResult.Failure;
                }
            }
            catch (Exception exception)
            {
                Log.Error(exception, exception.StackTrace);
                return GatewaySendResult.Failure;
            }
        }

        private static bool IsDuplicateHipLink(string responseBody)
        {
            return !string.IsNullOrEmpty(responseBody)
                   && responseBody.IndexOf("Duplicate HIP link request", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public void SendDataToGateway(object pATH_CONSENT_ON_NOTIFY, GatewayConsentRepresentation gatewayRevokedConsentRepresentation, string id)
        {
            throw new NotImplementedException();
        }
    }
}