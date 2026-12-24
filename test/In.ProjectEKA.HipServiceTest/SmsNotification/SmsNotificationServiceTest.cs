using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using In.ProjectEKA.HipService.Common.Model;
using In.ProjectEKA.HipService.OpenMrs;
using In.ProjectEKA.HipService.SmsNotification;
using In.ProjectEKA.HipService.SmsNotification.Model;
using In.ProjectEKA.HipService.UserAuth;
using Moq;
using Xunit;

namespace In.ProjectEKA.HipServiceTest.SmsNotification
{
    public class SmsNotificationServiceTest
    {
        public SmsNotificationServiceTest()
        {
            // UserAuthMap.PhoneNumberToHealthId.Clear();
            // UserAuthMap.HealthIdToLatestVisitUuid.Clear();
        }

        [Fact]
        public async Task SmsNotifyRequest_should_use_latest_healthId_for_phone_to_resolve_visit_facility()
        {
            var healthId = "patient@sbx";
            var visitUuid = "visit-uuid-123";
            var phoneNo = "+919876543210";

            UserAuthMap.UpdateHealthIdToPhoneNumber(phoneNo, healthId);
            UserAuthMap.HealthIdToLatestVisitUuid[healthId] = visitUuid;

            var openMrsClient = new Mock<IOpenMrsClient>();
            openMrsClient.Setup(client => client.GetAsync(It.IsAny<string>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NotFound));
            var bahmniConfiguration = new BahmniConfiguration(openMrsClient.Object)
            {
                Id = "IN0000000001",
                Name = "Default Facility"
            };
            var smsNotificationService = new SmsNotificationService(
                null, new HipFacilityResolver(null, bahmniConfiguration));

            var result = await smsNotificationService.SmsNotifyRequest(
                new SmsNotifyRequest(phoneNo),
                bahmniConfiguration);

            result.Item1.Should().NotBeNull();
            result.Item2.Should().BeNull();
            result.Item1.notification.phoneNo.Should().Be("9876543210");
        }

        [Fact]
        public async Task SmsNotifyRequest_should_fall_back_to_default_facility_when_visit_mapping_missing()
        {
            var healthId = "patient-fallback@sbx";
            var phoneNo = "+919999988877";

            UserAuthMap.UpdateHealthIdToPhoneNumber(phoneNo, healthId);
            UserAuthMap.HealthIdToLatestVisitUuid.TryRemove(healthId, out _);

            var openMrsClient = new Mock<IOpenMrsClient>();
            var bahmniConfiguration = new BahmniConfiguration(openMrsClient.Object)
            {
                Id = "IN0000000001",
                Name = "Default Facility"
            };
            var smsNotificationService = new SmsNotificationService(
                null, new HipFacilityResolver(null, bahmniConfiguration));

            var result = await smsNotificationService.SmsNotifyRequest(
                new SmsNotifyRequest(phoneNo),
                bahmniConfiguration);

            result.Item1.Should().NotBeNull();
            result.Item2.Should().BeNull();
            result.Item1.notification.hip.id.Should().Be("IN0000000001");
            result.Item1.notification.hip.name.Should().Be("Default%20Facility");
            result.Item1.HipId.Should().Be("IN0000000001");
            result.Item1.dump(result.Item1).Should().NotContain("HipId");
        }

        [Fact]
        public async Task SmsNotifyRequest_should_resolve_healthId_from_demographics_when_memory_misses()
        {
            var phoneNo = "917000000001";
            var healthId = "db-patient@sbx";
            UserAuthMap.PhoneNumberToHealthId.TryRemove(UserAuthMap.NormalizePhoneNumber(phoneNo), out _);

            var userAuthRepository = new Mock<IUserAuthRepository>();
            userAuthRepository.Setup(repository => repository.GetHealthIdByPhoneNumber(phoneNo))
                .ReturnsAsync(healthId);
            userAuthRepository.Setup(repository => repository.GetAuthDetailsByHealthId(healthId, "IN0000000001"))
                .ReturnsAsync(new Tuple<AuthConfirm, Exception>(null, null));

            var openMrsClient = new Mock<IOpenMrsClient>();
            var bahmniConfiguration = new BahmniConfiguration(openMrsClient.Object)
            {
                Id = "IN0000000001",
                Name = "Default Facility"
            };
            var smsNotificationService = new SmsNotificationService(
                userAuthRepository.Object, new HipFacilityResolver(userAuthRepository.Object, bahmniConfiguration));

            var result = await smsNotificationService.SmsNotifyRequest(
                new SmsNotifyRequest(phoneNo),
                bahmniConfiguration);

            result.Item2.Should().BeNull();
            result.Item1.Should().NotBeNull();
            UserAuthMap.GetHealthIdByPhoneNumber(phoneNo).Should().Be(healthId);
        }

        [Fact]
        public async Task SmsNotifyRequest_should_use_default_facility_when_phone_is_not_mapped()
        {
            var phoneNo = "919928974138";
            UserAuthMap.PhoneNumberToHealthId.TryRemove(UserAuthMap.NormalizePhoneNumber(phoneNo), out _);

            var userAuthRepository = new Mock<IUserAuthRepository>();
            userAuthRepository.Setup(repository => repository.GetHealthIdByPhoneNumber(phoneNo))
                .ReturnsAsync((string)null);

            var bahmniConfiguration = new BahmniConfiguration(new Mock<IOpenMrsClient>().Object)
            {
                Id = "IN0000000001",
                Name = "Default Facility"
            };
            var smsNotificationService = new SmsNotificationService(
                userAuthRepository.Object, new HipFacilityResolver(userAuthRepository.Object, bahmniConfiguration));

            var result = await smsNotificationService.SmsNotifyRequest(
                new SmsNotifyRequest(phoneNo),
                bahmniConfiguration);

            result.Item2.Should().BeNull();
            result.Item1.notification.phoneNo.Should().Be("9928974138");
            result.Item1.notification.hip.id.Should().Be("IN0000000001");
            result.Item1.notification.hip.name.Should().Be("Default%20Facility");
        }

        [Fact]
        public async Task SmsNotifyRequest_should_prefer_visit_location_hfr_over_hip_stored_for_healthId()
        {
            var phoneNo = "919900000088";
            var healthId = "visit-patient@sbx";
            var visitUuid = "visit-at-clinic";
            var locationUuid = "location-uuid-1";
            UserAuthMap.UpdateHealthIdToPhoneNumber(phoneNo, healthId);
            UserAuthMap.HealthIdToLatestVisitUuid[healthId] = visitUuid;

            var userAuthRepository = new Mock<IUserAuthRepository>();
            userAuthRepository.Setup(repository => repository.GetAuthDetailsByHealthId(healthId, "IN0000000001"))
                .ReturnsAsync(new Tuple<AuthConfirm, Exception>(
                    new AuthConfirm(healthId, "IN-STORED", "token", "Stored Facility"), null));

            var openMrsClient = new Mock<IOpenMrsClient>();
            openMrsClient.Setup(client => client.GetAsync($"ws/rest/v1/visit/{visitUuid}"))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"location\":{{\"uuid\":\"{locationUuid}\"}}}}",
                        Encoding.UTF8,
                        "application/json")
                });
            var bahmniConfiguration = new BahmniConfiguration(openMrsClient.Object)
            {
                Id = "IN0000000001",
                Name = "Default Facility"
            };
            bahmniConfiguration.SetHfrIdForLocation(locationUuid, "IN-VISIT");
            bahmniConfiguration.SetFacilityNameForLocation(locationUuid, "Visit Facility");
            var resolver = new HipFacilityResolver(userAuthRepository.Object, bahmniConfiguration);
            var smsNotificationService = new SmsNotificationService(userAuthRepository.Object, resolver);

            var result = await smsNotificationService.SmsNotifyRequest(
                new SmsNotifyRequest(phoneNo),
                bahmniConfiguration);

            result.Item2.Should().BeNull();
            result.Item1.notification.hip.id.Should().Be("IN-VISIT");
            result.Item1.notification.hip.name.Should().Be("Visit%20Facility");
            result.Item1.HipId.Should().Be("IN-VISIT");
        }

        [Fact]
        public async Task SmsNotifyRequest_should_use_hip_stored_for_healthId_when_visit_has_no_hfr()
        {
            var phoneNo = "919900000099";
            var healthId = "stored-patient@sbx";
            UserAuthMap.UpdateHealthIdToPhoneNumber(phoneNo, healthId);
            UserAuthMap.HealthIdToLatestVisitUuid[healthId] = "visit-without-facility";

            var userAuthRepository = new Mock<IUserAuthRepository>();
            userAuthRepository.Setup(repository => repository.GetAuthDetailsByHealthId(healthId, "IN0000000001"))
                .ReturnsAsync(new Tuple<AuthConfirm, Exception>(
                    new AuthConfirm(healthId, "IN-STORED", "token", "Stored Facility"), null));
            var bahmniConfiguration = new BahmniConfiguration(new Mock<IOpenMrsClient>().Object)
            {
                Id = "IN0000000001",
                Name = "Default Facility"
            };
            var resolver = new HipFacilityResolver(userAuthRepository.Object, bahmniConfiguration);
            var smsNotificationService = new SmsNotificationService(userAuthRepository.Object, resolver);

            var result = await smsNotificationService.SmsNotifyRequest(
                new SmsNotifyRequest(phoneNo),
                bahmniConfiguration);

            result.Item2.Should().BeNull();
            result.Item1.notification.hip.id.Should().Be("IN-STORED");
            result.Item1.notification.hip.name.Should().Be("Stored%20Facility");
        }

    }
}
