using System.Collections.Generic;
using Newtonsoft.Json.Converters;

namespace In.ProjectEKA.HipService.Common
{
    using System;
    using System.Globalization;
    using System.Net.Http;
    using System.Net.Mime;
    using System.Text;
    using Microsoft.Net.Http.Headers;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Serialization;
    using static Constants;

    public static class HttpRequestHelper
    {
        public static HttpRequestMessage CreateHttpRequest<T>(
            HttpMethod method,
            string url,
            T content,
            string token,
            string cmSuffix,
            string correlationId,
            string xtoken = null,
            string tToken = null,
            string transactionId = null,
            string hipId = null,
            string requestId = null,
            string linkToken = null
            )
        {
            HttpRequestMessage httpRequestMessage = new HttpRequestMessage(method, new Uri($"{url}"));
            
            if (content != null)
            {
                var json = JsonConvert.SerializeObject(content, new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore,
                    ContractResolver = new DefaultContractResolver
                    {
                        NamingStrategy = new CamelCaseNamingStrategy()
                    },
                    Converters = new List<JsonConverter>
                    {
                        new StringEnumConverter()
                    }
                });
                httpRequestMessage.Content = CreateJsonContent(json);
            }

            if (token != null)
                httpRequestMessage.Headers.Add(HeaderNames.Authorization, token);
            if (xtoken != null)
                httpRequestMessage.Headers.Add("X-Token", xtoken);
            if (tToken != null)
                httpRequestMessage.Headers.Add("T-token", tToken);
            if (cmSuffix != null)
                httpRequestMessage.Headers.Add("X-CM-ID", cmSuffix);
            if (correlationId != null)
                httpRequestMessage.Headers.Add(CORRELATION_ID, correlationId);
            if (transactionId != null)
                httpRequestMessage.Headers.Add("Transaction_Id", transactionId);
            if (hipId != null)
                httpRequestMessage.Headers.Add("X-HIP-ID", hipId);
            if (linkToken != null)
                httpRequestMessage.Headers.Add("X-LINK-TOKEN", linkToken);
            httpRequestMessage.Headers.Add("REQUEST-ID", requestId ?? Guid.NewGuid().ToString());
            httpRequestMessage.Headers.Add("TIMESTAMP", GatewayTimestamp());
            return httpRequestMessage;
        }

        public static HttpRequestMessage CreateHttpRequest<T>(HttpMethod method, string url, T content,
            String correlationId)
        {
            // ReSharper disable once IntroduceOptionalParameters.Global
            return CreateHttpRequest(method, url, content, null, null, correlationId);
        }

        public static HttpRequestMessage CreateHttpRequestWithContentType<T>(
            HttpMethod method,
            string url,
            T content,
            string token,
            string cmSuffix,
            string correlationId,
            string contentType,
            string hipId = null,
            string requestId = null,
            string linkToken = null,
            string xtoken = null,
            string tToken = null,
            string transactionId = null
            )
        {
            HttpRequestMessage httpRequestMessage = new HttpRequestMessage(method, new Uri($"{url}"));
            
            if (content != null)
            {
                var json = JsonConvert.SerializeObject(content, new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore,
                    ContractResolver = new DefaultContractResolver
                    {
                        NamingStrategy = new CamelCaseNamingStrategy()
                    },
                    Converters = new List<JsonConverter>
                    {
                        new StringEnumConverter()
                    }
                });
                httpRequestMessage.Content = CreateJsonContent(json, contentType ?? MediaTypeNames.Application.Json);
            }
            if (token != null)
                httpRequestMessage.Headers.Add(HeaderNames.Authorization, token);
            if (xtoken != null)
                httpRequestMessage.Headers.Add("X-Token", xtoken);
            if (tToken != null)
                httpRequestMessage.Headers.Add("T-token", tToken);
            if (cmSuffix != null)
                httpRequestMessage.Headers.Add("X-CM-ID", cmSuffix);
            if (correlationId != null)
                httpRequestMessage.Headers.Add(CORRELATION_ID, correlationId);
            if (transactionId != null)
                httpRequestMessage.Headers.Add("Transaction_Id", transactionId);
            if (hipId != null)
                httpRequestMessage.Headers.Add("X-HIU-ID", hipId);
            if (linkToken != null)
                httpRequestMessage.Headers.Add("X-LINK-TOKEN", linkToken);
            httpRequestMessage.Headers.Add("REQUEST-ID", requestId ?? Guid.NewGuid().ToString());
            httpRequestMessage.Headers.Add("TIMESTAMP", GatewayTimestamp());
            return httpRequestMessage;
        }

        public static StringContent CreateJsonContent(string json, string mediaType = null)
        {
            var content = new StringContent(json ?? string.Empty, new UTF8Encoding(false));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(mediaType) ? MediaTypeNames.Application.Json : mediaType);
            return content;
        }

        public static string GatewayTimestamp()
        {
            return DateTime.UtcNow.ToString(TIMESTAMP_FORMAT, CultureInfo.InvariantCulture);
        }

    }
}
