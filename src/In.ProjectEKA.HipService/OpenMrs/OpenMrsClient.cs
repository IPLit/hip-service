using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using In.ProjectEKA.HipService.Logger;

namespace In.ProjectEKA.HipService.OpenMrs
{
    public class OpenMrsClient : IOpenMrsClient
    {
        private readonly HttpClient httpClient;
        private readonly OpenMrsConfiguration configuration;
        private readonly AuthenticationHeaderValue basicAuthHeader;
        private readonly Uri baseUri;

        public OpenMrsClient(HttpClient httpClient, OpenMrsConfiguration openMrsConfiguration)
        {
            this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            configuration = openMrsConfiguration ?? throw new ArgumentNullException(nameof(openMrsConfiguration));

            var rawCredentials = $"{configuration.Username}:{configuration.Password}";
            var encodedCredentials = Convert.ToBase64String(Encoding.ASCII.GetBytes(rawCredentials));
            basicAuthHeader = new AuthenticationHeaderValue("Basic", encodedCredentials);

            var normalizedBase = configuration.Url?.TrimEnd('/') + "/";
            baseUri = new Uri(normalizedBase, UriKind.Absolute);
        }

        public async Task<HttpResponseMessage> GetAsync(string openMrsUrl)
        {
            var requestUri = new Uri(baseUri, openMrsUrl?.TrimStart('/'));
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Authorization = basicAuthHeader;

            var responseMessage = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None)
                .ConfigureAwait(false);

            if (!responseMessage.IsSuccessStatusCode)
            {
                if (responseMessage.StatusCode == System.Net.HttpStatusCode.BadRequest ||
                    responseMessage.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    Log.Information(
                        "Failure getting data from OpenMRS {Uri} with status {StatusCode}",
                        requestUri,
                        responseMessage.StatusCode);
                }
                else
                {
                    Log.Error(
                        "Failure getting data from OpenMRS {Uri} with status {StatusCode}",
                        requestUri,
                        responseMessage.StatusCode);
                    responseMessage.Dispose();
                    throw new OpenMrsConnectionException();
                }
            }
            return responseMessage;
        }

        public async Task<HttpResponseMessage> PostAsync(string openMrsUrl, string jsonContent)
        {
            var requestUri = new Uri(baseUri, openMrsUrl?.TrimStart('/'));
            using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
            request.Headers.Authorization = basicAuthHeader;
            request.Content = new StringContent(jsonContent ?? string.Empty, Encoding.UTF8, "application/json");

            var responseMessage = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None)
                .ConfigureAwait(false);

            if (!responseMessage.IsSuccessStatusCode)
            {
                var error = await responseMessage.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (error.Length > 1024)
                    error = error.Substring(0, 1024);

                Log.Error(
                    "Failure posting data to OpenMRS {Uri} with status {StatusCode}: {Error}",
                    requestUri,
                    responseMessage.StatusCode,
                    error);
                responseMessage.Dispose();
                throw new OpenMrsConnectionException();
            }
            return responseMessage;
        }
    }
}
