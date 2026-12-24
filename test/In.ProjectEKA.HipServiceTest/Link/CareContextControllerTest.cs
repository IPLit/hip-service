using System;
using System.Collections.Generic;
using Hl7.Fhir.Model;
using In.ProjectEKA.HipLibrary.Patient.Model;
using In.ProjectEKA.HipService.Gateway;
using In.ProjectEKA.HipService.Link;
using In.ProjectEKA.HipService.Link.Model;
using In.ProjectEKA.HipService.UserAuth.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using static In.ProjectEKA.HipService.Common.Constants;
using Task = System.Threading.Tasks.Task;


namespace In.ProjectEKA.HipServiceTest.Link
{
    public class CareContextControllerTest
    {
        private readonly CareContextController careContextController;

        private readonly Mock<ILogger<CareContextController>> logger =
            new Mock<ILogger<CareContextController>>();

        private readonly Mock<GatewayClient> gatewayClient = new Mock<GatewayClient>(MockBehavior.Strict, null, null);
        private readonly Mock<ICareContextService> careContextService = new Mock<ICareContextService>();
        private readonly Mock<ILinkPatientRepository> linkPatientRepository = new Mock<ILinkPatientRepository>();
        
        public CareContextControllerTest()
        {
            careContextController =
                new CareContextController(careContextService.Object, linkPatientRepository.Object, null, null);
        }

        [Fact]
        private void ShouldAddContext()
        {
            var requestId = Guid.NewGuid();
            var cmSuffix = "sbx";
            var careContextRepresentation = new CareContextRepresentation("anc", "xyz");
            var careContexts = new List<CareContextRepresentation>();
            careContexts.Add(careContextRepresentation);
            var error = new Error(ErrorCode.GatewayTimedOut, "Gateway timed out");
            var resp = new Resp("123");
            var correlationId = Uuid.Generate().ToString();
            var linkConfirmationRepresentation =
                new LinkConfirmationRepresentation("1234", "qwqwqw", careContexts, "Prescription", 1);

            var gatewayAddContextsRequestRepresentation =
                new GatewayAddContextsRequestRepresentation("doctest@sbx",new List<LinkConfirmationRepresentation>(){linkConfirmationRepresentation});

            var onAddContextRequest =
                new HipLinkContextConfirmation( "doctest@sbx","Successfully Linked care context", error,
                    resp);
            var addContextRequest = new NewContextRequest("abc", "pqr", careContexts, "abcd@sbx");

            careContextService.Setup(a => a.AddContextsResponse(addContextRequest,"sbx",requestId))
                .Returns(Task.FromResult(new Tuple<GatewayAddContextsRequestRepresentation, ErrorRepresentation>
                    (gatewayAddContextsRequestRepresentation, null)));

            gatewayClient.Setup(
                    client =>
                        client.SendDataToGateway(PATH_ADD_PATIENT_CONTEXTS,
                            gatewayAddContextsRequestRepresentation, cmSuffix, correlationId,null,null,null))
                .Returns(Task.CompletedTask)
                .Callback<string, GatewayAddContextsRequestRepresentation, string, string,string, string,string>
                ((path, gr, suffix, corId,hipId,requestId,linkToken)
                    => careContextController.Accepted(onAddContextRequest));
        }

        [Fact]
        private void ShouldNotify()
        {
            var error = new Error(ErrorCode.GatewayTimedOut, "Gateway timed out");
            var resp = new Resp("123");
            var careContextRepresentation = new CareContextRepresentation("anc", "xyz","VISIT",new List<HiType>(){HiType.Prescription});

            var hiTypes = new List<string>();
            hiTypes.Add("Prescription");
            var notifyContextRequest = new NewContextRequest("abc", "swjs", new List<CareContextRepresentation>(){careContextRepresentation},"doctest@sbx");
            var onNotifyContextRequest =
                new HipLinkContextConfirmation("doctest@sbx", "Successfully Linked care context", error,
                    resp);
            var patient = new NotificationPatientContext("12");
            var notificationCareContext = new NotificationCareContext("abc", "qqwq");
            var hipReference = new NotificationContextHip("1212");
            var gatewayNotificationContextsRequestRepresentation =
                new GatewayNotificationContextRepresentation(
                    new NotificationContext(patient, notificationCareContext, hiTypes, new DateTime().ToString(DateTimeFormat), hipReference));

            careContextService.Setup(a => a.NotificationContextResponse(notifyContextRequest, careContextRepresentation))
                .ReturnsAsync(new Tuple<GatewayNotificationContextRepresentation, ErrorRepresentation>
                    (gatewayNotificationContextsRequestRepresentation, null));

            var cmSuffix = "sbx";
            var correlationId = Uuid.Generate().ToString();


            gatewayClient.Setup(
                    client =>
                        client.SendDataToGateway(PATH_NOTIFY_PATIENT_CONTEXTS,
                            gatewayNotificationContextsRequestRepresentation, cmSuffix, correlationId,null,null,null))
                .Returns(Task.CompletedTask)
                .Callback<string, GatewayNotificationContextRepresentation, string, string,string, string,string>
                ((path, gr, suffix, corId,hipId,requestId,linkToken)
                    => careContextController.Accepted(onNotifyContextRequest));
        }

        [Fact]
        private async Task ShouldCallAddContextApi()
        {
            var careContexts = new List<CareContextRepresentation>
            {
                new CareContextRepresentation("3", "IPD")
            };
            var newContextRequest = new NewContextRequest("GAN204041", "some",
                careContexts, "hinapatel@sbx");
            var linkedCareContexts = new List<string> {"OPD", "Special OPD"};

            linkPatientRepository.Setup(e => e.GetLinkedCareContextsOfPatient(newContextRequest.PatientReferenceNumber))
                .ReturnsAsync(new Tuple<List<string>, Exception>(linkedCareContexts, null));
            careContextService.Setup(e => e.IsLinkedContext(linkedCareContexts, careContexts[0].ReferenceNumber))
                .Returns(false);
            careContextService.Setup(e => e.CallAddContext(newContextRequest)).ReturnsAsync(true);
            await careContextController.PassContext(newContextRequest);

            careContextService.Verify(a => a.CallAddContext(newContextRequest), Times.Exactly(1));
            careContextService.Verify(a => a.CallNotifyContext(
                It.IsAny<NewContextRequest>(), It.IsAny<CareContextRepresentation>()), Times.Never);
        }

        [Fact]
        private async Task ShouldNotifyWhenCareContextIsAlreadyLinked()
        {
            var careContext = new CareContextRepresentation("VISIT:already-linked", "OPD");
            var newContextRequest = new NewContextRequest("GAN204041", "some",
                new List<CareContextRepresentation> {careContext}, "hinapatel@sbx");
            var linkedCareContexts = new List<string> {"VISIT:already-linked"};

            linkPatientRepository.Setup(e => e.GetLinkedCareContextsOfPatient(newContextRequest.PatientReferenceNumber))
                .ReturnsAsync(new Tuple<List<string>, Exception>(linkedCareContexts, null));
            careContextService.Setup(e => e.IsLinkedContext(linkedCareContexts, careContext.ReferenceNumber))
                .Returns(true);
            careContextService.Setup(e => e.CallNotifyContext(newContextRequest, careContext)).ReturnsAsync(true);

            await careContextController.PassContext(newContextRequest);

            careContextService.Verify(a => a.CallNotifyContext(newContextRequest, careContext), Times.Once);
            careContextService.Verify(a => a.CallAddContext(It.IsAny<NewContextRequest>()), Times.Never);
        }

        [Fact]
        private async Task ShouldAddUnlinkedContextsOnce()
        {
            var careContexts = new List<CareContextRepresentation>
            {
                new CareContextRepresentation("visit-1", "OPD"),
                new CareContextRepresentation("visit-2", "IPD")
            };
            var newContextRequest = new NewContextRequest("GAN204041", "some",
                careContexts, "hinapatel@sbx");

            linkPatientRepository.Setup(e => e.GetLinkedCareContextsOfPatient(newContextRequest.PatientReferenceNumber))
                .ReturnsAsync(new Tuple<List<string>, Exception>(null, null));
            careContextService.Setup(e => e.CallAddContext(newContextRequest)).ReturnsAsync(true);

            await careContextController.PassContext(newContextRequest);

            careContextService.Verify(a => a.CallAddContext(newContextRequest), Times.Once);
            careContextService.Verify(a => a.CallNotifyContext(
                It.IsAny<NewContextRequest>(), It.IsAny<CareContextRepresentation>()), Times.Never);
        }

        [Fact]
        public async Task ContinuesWithRemainingContextsWhenNotifyFails()
        {
            var linked = new CareContextRepresentation("visit-linked", "OPD");
            var unlinked = new CareContextRepresentation("visit-new", "IPD");
            var newContextRequest = new NewContextRequest("GAN204041", "some",
                new List<CareContextRepresentation> { linked, unlinked }, "hinapatel@sbx");

            linkPatientRepository.Setup(e => e.GetLinkedCareContextsOfPatient(newContextRequest.PatientReferenceNumber))
                .ReturnsAsync(new Tuple<List<string>, Exception>(new List<string> { "visit-linked" }, null));
            careContextService.Setup(e => e.IsLinkedContext(It.IsAny<List<string>>(), linked.ReferenceNumber))
                .Returns(true);
            careContextService.Setup(e => e.CallNotifyContext(newContextRequest, linked))
                .ThrowsAsync(new InvalidOperationException("notify failed"));
            careContextService.Setup(e => e.CallAddContext(It.IsAny<NewContextRequest>())).ReturnsAsync(true);

            var result = await careContextController.PassContext(newContextRequest);

            var errorResult = Assert.IsType<ObjectResult>(result);
            Assert.Equal(StatusCodes.Status502BadGateway, errorResult.StatusCode);
            careContextService.Verify(a => a.CallAddContext(It.Is<NewContextRequest>(request =>
                request.CareContexts.Count == 1 &&
                request.CareContexts[0].ReferenceNumber == unlinked.ReferenceNumber)), Times.Once);
        }

        [Fact]
        public async Task ReturnsErrorWhenAddContextFails()
        {
            var careContexts = new List<CareContextRepresentation>
            {
                new CareContextRepresentation("visit-1", "OPD")
            };
            var newContextRequest = new NewContextRequest("GAN204041", "some",
                careContexts, "hinapatel@sbx");

            linkPatientRepository.Setup(e => e.GetLinkedCareContextsOfPatient(newContextRequest.PatientReferenceNumber))
                .ReturnsAsync(new Tuple<List<string>, Exception>(null, null));
            careContextService.Setup(e => e.CallAddContext(It.IsAny<NewContextRequest>()))
                .ThrowsAsync(new InvalidOperationException("add failed"));

            var result = await careContextController.PassContext(newContextRequest);

            var errorResult = Assert.IsType<ObjectResult>(result);
            Assert.Equal(StatusCodes.Status502BadGateway, errorResult.StatusCode);
        }

        [Fact]
        public async Task ReturnsErrorWhenAddContextReturnsFalse()
        {
            var careContexts = new List<CareContextRepresentation>
            {
                new CareContextRepresentation("visit-1", "OPD")
            };
            var newContextRequest = new NewContextRequest("GAN204041", "some",
                careContexts, "hinapatel@sbx");

            linkPatientRepository.Setup(e => e.GetLinkedCareContextsOfPatient(newContextRequest.PatientReferenceNumber))
                .ReturnsAsync(new Tuple<List<string>, Exception>(null, null));
            careContextService.Setup(e => e.CallAddContext(It.IsAny<NewContextRequest>()))
                .ReturnsAsync(false);

            var result = await careContextController.PassContext(newContextRequest);

            var errorResult = Assert.IsType<ObjectResult>(result);
            Assert.Equal(StatusCodes.Status502BadGateway, errorResult.StatusCode);
        }
    }
}