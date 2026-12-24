using Hl7.Fhir.Model;

namespace In.ProjectEKA.HipServiceTest.Gateway
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Net.Mime;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Common;
    using Common.Builder;
    using FluentAssertions;
    using HipLibrary.Patient.Model;
    using HipService.Gateway;
    using HipService.Gateway.Model;
    using Moq;
    using Moq.Protected;
    using Newtonsoft.Json;
    using Xunit;
    using static HipService.Common.Constants;

    [Collection("Gateway Client Tests")]
    public class GatewayClientTest
    {
        [Fact]
        private void ShouldReturnDataToGateway()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            var gatewayConfiguration = new GatewayConfiguration {Url = "http://someUrl"};
            var authenticationUri = new Uri($"{gatewayConfiguration.Url}/{PATH_SESSIONS}");
            var expectedUri = new Uri($"{gatewayConfiguration.Url}{PATH_ON_DISCOVER}");
            var patientDiscoveryRepresentations = new List<PatientDiscoveryRepresentation>
            {
                new PatientDiscoveryRepresentation(
                    "123",
                    "Jack",
                    new List<CareContextRepresentation>
                    {
                        new CareContextRepresentation("ref1","display1")
                    },
                    HiType.Prescription.ToString(),
                    1)
            };
            var gatewayDiscoveryRepresentation = new GatewayDiscoveryRepresentation(
                patientDiscoveryRepresentations,
                new List<string>(),
                "transactionId",
                null,
                new DiscoveryResponse("requestId", HttpStatusCode.OK, "uselessMessage"));
            var gatewayClient = new GatewayClient(httpClient, gatewayConfiguration);
            var definition = new {accessToken = "Whatever", tokenType = "Bearer"};
            var result = JsonConvert.SerializeObject(definition);
            var correlationId = Uuid.Generate().ToString();
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsInOrder(() => Task.FromResult(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent(result)
                }), () => Task.FromResult(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK
                }));

            gatewayClient.SendDataToGateway(PATH_ON_DISCOVER, gatewayDiscoveryRepresentation, "ncg", correlationId);

            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(1),
                ItExpr.Is<HttpRequestMessage>(message => message.Method == HttpMethod.Post
                                                         && message.RequestUri == expectedUri),
                ItExpr.IsAny<CancellationToken>());
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(1),
                ItExpr.Is<HttpRequestMessage>(message => message.Method == HttpMethod.Post
                                                         && message.RequestUri == authenticationUri),
                ItExpr.IsAny<CancellationToken>());
        }

        [Fact]
        private async Task ShouldNotPostDataIfAuthenticationWithGatewayFailed()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            var gatewayConfiguration = new GatewayConfiguration {Url = "http://someUrl"};
            var authenticationUri = new Uri($"{gatewayConfiguration.Url}/{PATH_SESSIONS}");
            var patientDiscoveryRepresentations = new List<PatientDiscoveryRepresentation>
            {
                new PatientDiscoveryRepresentation(
                    "123",
                    "Jack",
                    new List<CareContextRepresentation>
                    {
                        new CareContextRepresentation("ref1","display1")
                    },
                    HiType.Prescription.ToString(),
                    1)
            };
            var gatewayDiscoveryRepresentation = new GatewayDiscoveryRepresentation(
                patientDiscoveryRepresentations,
                new List<string>(),
                "transactionId",
                null,
                new DiscoveryResponse("requestId", HttpStatusCode.OK, "uselessMessage"));
            var gatewayClient = new GatewayClient(httpClient, gatewayConfiguration);
            var correlationId = Uuid.Generate().ToString();
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.BadGateway
                })
                .Verifiable();

            var sent = await gatewayClient.TrySendDataToGateway(PATH_ON_DISCOVER, gatewayDiscoveryRepresentation, "ncg",
                correlationId);

            sent.Succeeded.Should().BeFalse();
            sent.AlreadyLinked.Should().BeFalse();
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(1),
                ItExpr.Is<HttpRequestMessage>(message => message.Method == HttpMethod.Post
                                                         && message.RequestUri == authenticationUri),
                ItExpr.IsAny<CancellationToken>());
        }

        [Fact]
        private async Task ShouldTreatDuplicateHipLinkAsAlreadyLinked()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            var gatewayConfiguration = new GatewayConfiguration {Url = "http://someUrl"};
            var gatewayClient = new GatewayClient(httpClient, gatewayConfiguration);
            var token = JsonConvert.SerializeObject(new {accessToken = "Whatever", tokenType = "Bearer"});
            var duplicateBody = "{\"error\":{\"code\":\"ABDM-9999: \",\"message\":\"Duplicate HIP link request\"}}";
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsInOrder(() => Task.FromResult(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent(token, Encoding.UTF8, MediaTypeNames.Application.Json)
                }), () => Task.FromResult(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.BadRequest,
                    Content = new StringContent(duplicateBody, Encoding.UTF8, MediaTypeNames.Application.Json)
                }));

            var sent = await gatewayClient.TrySendDataToGateway(PATH_ADD_PATIENT_CONTEXTS, new { }, "sbx",
                Uuid.Generate().ToString());

            sent.Succeeded.Should().BeFalse();
            sent.AlreadyLinked.Should().BeTrue();
        }

        [Fact]
        private async Task ShouldSendHipIdHeaderOnSmsNotify()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            var gatewayConfiguration = new GatewayConfiguration {Url = "http://someUrl"};
            var gatewayClient = new GatewayClient(httpClient, gatewayConfiguration);
            var token = JsonConvert.SerializeObject(new {accessToken = "Whatever", tokenType = "Bearer"});
            var expectedUri = new Uri($"{gatewayConfiguration.Url}{PATH_SMS_NOTIFY}");
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsInOrder(() => Task.FromResult(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent(token, Encoding.UTF8, MediaTypeNames.Application.Json)
                }), () => Task.FromResult(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.Accepted,
                    Content = new StringContent(string.Empty)
                }));

            var sent = await gatewayClient.TrySendDataToGateway(PATH_SMS_NOTIFY, new { }, "sbx",
                Uuid.Generate().ToString(), "IN-VISIT");

            sent.Succeeded.Should().BeTrue();
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(1),
                ItExpr.Is<HttpRequestMessage>(message => message.Method == HttpMethod.Post
                                                         && message.RequestUri == expectedUri
                                                         && message.Headers.Contains("X-HIP-ID")
                                                         && string.Join(",", message.Headers.GetValues("X-HIP-ID")) ==
                                                         "IN-VISIT"),
                ItExpr.IsAny<CancellationToken>());
        }

        [Fact]
        private async void ShouldReturnAccessToken()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            const string rootRul = "http://someUrl";
            var expectedUri = new Uri($"{rootRul}/{PATH_SESSIONS}");
            var correlationId = Uuid.Generate().ToString();
            var configuration = new GatewayConfiguration
            {
                Url = rootRul,
                ClientId = TestBuilder.RandomString(),
                ClientSecret = TestBuilder.RandomString()
            };
            var response = JsonConvert.SerializeObject(new {tokenType = "bearer", accessToken = "token"});
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent(response, Encoding.UTF8, MediaTypeNames.Application.Json)
                })
                .Verifiable();

            var client = new GatewayClient(httpClient, configuration);

            var result = await client.Authenticate(correlationId);

            result.HasValue.Should().BeTrue();
            result.MatchSome(token => token.Should().BeEquivalentTo("bearer token"));
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(1),
                ItExpr.Is<HttpRequestMessage>(message => message.Method == HttpMethod.Post
                                                         && message.RequestUri == expectedUri),
                ItExpr.IsAny<CancellationToken>());
        }

        [Theory]
        [InlineData(HttpStatusCode.Unauthorized)]
        [InlineData(HttpStatusCode.InternalServerError)]
        private async void ShouldNotReturnTokenWhenErrorResponse(HttpStatusCode statusCode)
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            const string centralRegistryRootUrl = "http://someUrl";
            var expectedUri = new Uri($"{centralRegistryRootUrl}/{PATH_SESSIONS}");
            var configuration = new GatewayConfiguration
            {
                Url = centralRegistryRootUrl,
                ClientId = TestBuilder.RandomString(),
                ClientSecret = TestBuilder.RandomString()
            };
            var response = JsonConvert.SerializeObject(new {error = "some failure happened"});
            var correlationId = Uuid.Generate().ToString();
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage
                {
                    StatusCode = statusCode,
                    Content = new StringContent(response, Encoding.UTF8, MediaTypeNames.Application.Json)
                })
                .Verifiable();

            var client = new GatewayClient(httpClient, configuration);

            var result = await client.Authenticate(correlationId);

            result.HasValue.Should().BeFalse();
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(1),
                ItExpr.Is<HttpRequestMessage>(message => message.Method == HttpMethod.Post
                                                         && message.RequestUri == expectedUri),
                ItExpr.IsAny<CancellationToken>());
        }

        [Fact]
        public async Task ShouldReuseGatewaySessionTokenUntilRenewalBuffer()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            const string rootUrl = "http://someUrl";
            var expectedUri = new Uri($"{rootUrl}/{PATH_SESSIONS}");
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var clock = now;
            var store = new GatewaySessionTokenStore(TimeSpan.FromMinutes(2), () => clock);
            var configuration = new GatewayConfiguration
            {
                Url = rootUrl,
                ClientId = TestBuilder.RandomString(),
                ClientSecret = TestBuilder.RandomString()
            };
            var response = JsonConvert.SerializeObject(new
            {
                tokenType = "bearer",
                accessToken = "token",
                expiresIn = 1200
            });
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsInOrder(
                    () => Task.FromResult(new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.OK,
                        Content = new StringContent(response, Encoding.UTF8, MediaTypeNames.Application.Json)
                    }),
                    () => Task.FromResult(new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.OK,
                        Content = new StringContent(response, Encoding.UTF8, MediaTypeNames.Application.Json)
                    }));

            var client = new GatewayClient(httpClient, configuration, store);
            var correlationId = Uuid.Generate().ToString();

            var first = await client.Authenticate(correlationId);
            clock = now.AddMinutes(17);
            var second = await client.Authenticate(correlationId);
            clock = now.AddMinutes(18);
            var third = await client.Authenticate(correlationId);

            first.HasValue.Should().BeTrue();
            second.HasValue.Should().BeTrue();
            third.HasValue.Should().BeTrue();
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(2),
                ItExpr.Is<HttpRequestMessage>(message => message.Method == HttpMethod.Post
                                                         && message.RequestUri == expectedUri),
                ItExpr.IsAny<CancellationToken>());
        }

        [Fact]
        public async Task EmptyServerErrorIsRetriedOnceWithAFreshRequest()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            var configuration = new GatewayConfiguration
            {
                Url = "http://someUrl",
                ClientId = TestBuilder.RandomString(),
                ClientSecret = TestBuilder.RandomString(),
                CmSuffix = "abdm"
            };
            var response = JsonConvert.SerializeObject(new
            {
                tokenType = "bearer",
                accessToken = "token",
                expiresIn = 1200
            });
            handlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsInOrder(
                    () => Task.FromResult(new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.InternalServerError
                    }),
                    () => Task.FromResult(new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.Accepted,
                        Content = new StringContent(response, Encoding.UTF8, MediaTypeNames.Application.Json)
                    }));

            var client = new GatewayClient(httpClient, configuration);
            var result = await client.Authenticate(Uuid.Generate().ToString());

            result.HasValue.Should().BeTrue();
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(2),
                ItExpr.Is<HttpRequestMessage>(message =>
                    message.Content.Headers.ContentType.MediaType == MediaTypeNames.Application.Json
                    && message.Content.Headers.ContentType.CharSet == null
                    && message.Headers.Contains("REQUEST-ID")
                    && message.Headers.Contains("TIMESTAMP")
                    && message.Headers.Contains("X-CM-ID")),
                ItExpr.IsAny<CancellationToken>());
        }

        [Fact]
        private async void ShouldNotReturnTokenWhenAnyExceptionHappened()
        {
            var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            var httpClient = new HttpClient(handlerMock.Object);
            var gatewayClient = new GatewayClient(httpClient, null);
            var correlationId = Uuid.Generate().ToString();

            var result = await gatewayClient.Authenticate(correlationId);

            result.HasValue.Should().BeFalse();
            handlerMock.Protected().Verify(
                "SendAsync",
                Times.Exactly(0),
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>());
        }
    }
}