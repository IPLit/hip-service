using In.ProjectEKA.HipService.Logger;

namespace In.ProjectEKA.HipService.Gateway
{
    using System;
    using System.Net.Http;
    using System.Net.Mime;
    using System.Text;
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

        public virtual async Task<Option<string>> Authenticate(String correlationId)
        {
            try
            {
                if (configuration == null)
                    return Option.None<string>();

                var token = await tokenStore
                    .GetOrCreateAsync(async () => await RequestNewSessionAsync(correlationId).ConfigureAwait(false))
                    .ConfigureAwait(false);
                return string.IsNullOrEmpty(token) ? Option.None<string>() : Option.Some(token);
            }
            catch (Exception exception)
            {
                Log.Error(exception, exception.StackTrace);
                return Option.None<string>();
            }
        }

        private async Task<GatewaySessionToken> RequestNewSessionAsync(string correlationId)
        {
            try
            {
                var json = JsonConvert.SerializeObject(new
                {
                    clientId = configuration.ClientId,
                    clientSecret = configuration.ClientSecret,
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
                    RequestUri = new Uri($"{configuration.Url}/{Constants.PATH_SESSIONS}"),
                    Method = HttpMethod.Post,
                    Content = new StringContent(json, Encoding.UTF8, MediaTypeNames.Application.Json)
                };
                // if (correlationId != null)
                //     message.Headers.Add(Constants.CORRELATION_ID, correlationId);
                message.Headers.Add("REQUEST-ID", Guid.NewGuid().ToString());
                message.Headers.Add("TIMESTAMP", DateTime.UtcNow.ToString(Constants.TIMESTAMP_FORMAT));
                message.Headers.Add("X-CM-ID", configuration.CmSuffix);
                var responseMessage = await httpClient.SendAsync(message).ConfigureAwait(false);
                var response = await responseMessage.Content.ReadAsStringAsync();

                if (!responseMessage.IsSuccessStatusCode)
                {
                    Log.Error(
                        "Failure in getting the token with status code {StatusCode}. Body: {Body}",
                        responseMessage.StatusCode, response);
                    return null;
                }

                var definition = new {accessToken = "", tokenType = "", expiresIn = 0};
                var result = JsonConvert.DeserializeAnonymousType(response, definition);
                if (result == null || string.IsNullOrEmpty(result.accessToken) || string.IsNullOrEmpty(result.tokenType))
                {
                    Log.Error(
                        "Gateway session response did not include a token. Body: {Body}",
                        response);
                    return null;
                }

                var tokenType = char.ToUpper(result.tokenType[0]) + result.tokenType.Substring(1);
                // Logged at Error so it is kept with the session-failure logs. The collected log stream drops Information.
                Log.Error(
                    "Obtained gateway session token. ExpiresInSeconds: {ExpiresInSeconds}",
                    result.expiresIn);
                return new GatewaySessionToken($"{tokenType} {result.accessToken}", result.expiresIn);
            }
            catch (Exception exception)
            {
                Log.Error(exception, exception.StackTrace);
                return null;
            }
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
                    Log.Error("Failed to obtain gateway access token; skipping request to {GatewayUrl}", gatewayUrl);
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
                            Log.Information(
                                "Gateway reports care context already linked for URI {@uri}. Body: {@body}",
                                gatewayUrl, responseBody);
                            return GatewaySendResult.DuplicateLink;
                        }

                        Log.Error(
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