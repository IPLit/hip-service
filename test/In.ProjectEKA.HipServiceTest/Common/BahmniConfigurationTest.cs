using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using In.ProjectEKA.HipService.Common.Model;
using In.ProjectEKA.HipService.OpenMrs;
using Moq;
using Xunit;

namespace In.ProjectEKA.HipServiceTest.Common
{
    public class BahmniConfigurationTest
    {
        [Fact]
        public async Task GetHfrDetailsByVisitUuid_reads_hfr_when_location_is_retired_not_voided()
        {
            var visitUuid = "d787100d-974e-472c-8fe5-4b250e32052b";
            var locationUuid = "1973e910-160e-42ef-9daf-3f020f62c4cf";
            var openMrsClient = new Mock<IOpenMrsClient>();
            openMrsClient.Setup(client => client.GetAsync($"ws/rest/v1/visit/{visitUuid}"))
                .ReturnsAsync(JsonResponse(
                    $@"{{ ""voided"": false, ""location"": {{ ""uuid"": ""{locationUuid}"" }} }}"));
            openMrsClient.Setup(client => client.GetAsync($"ws/rest/v1/location/{locationUuid}?v=full"))
                .ReturnsAsync(JsonResponse($@"{{
                    ""retired"": false,
                    ""attributes"": [
                        {{
                            ""attributeType"": {{ ""display"": ""ABDM HFR ID"" }},
                            ""value"": ""IN2710001820""
                        }},
                        {{
                            ""attributeType"": {{ ""display"": ""ABDM HFR Name"" }},
                            ""value"": ""IPLit Wellness Clinic""
                        }}
                    ]
                }}"));

            var configuration = new BahmniConfiguration(openMrsClient.Object)
            {
                Id = "DEFAULT",
                Name = "Default Facility"
            };

            var details = await configuration.GetHfrDetailsByVisitUuid(visitUuid);

            details.HfrId.Should().Be("IN2710001820");
            details.HfrName.Should().Be("IPLit Wellness Clinic");
        }

        private static HttpResponseMessage JsonResponse(string json)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
