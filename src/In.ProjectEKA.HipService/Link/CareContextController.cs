using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using In.ProjectEKA.HipLibrary.Patient.Model;
using In.ProjectEKA.HipService.Common;
using In.ProjectEKA.HipService.Common.Model;
using In.ProjectEKA.HipService.Link.Model;
using In.ProjectEKA.HipService.Logger;
using In.ProjectEKA.HipService.OpenMrs;
using In.ProjectEKA.HipService.UserAuth.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace In.ProjectEKA.HipService.Link
{
    using static Constants;

    [ApiController]
    public class CareContextController : Controller
    {
        private readonly ICareContextService careContextService;
        private readonly ILinkPatientRepository linkPatientRepository;
        private readonly IOpenMrsClient openMrsClient;
        private BahmniConfiguration bahmniConfiguration;
        private readonly HipFacilityResolver hipFacilityResolver;
        
        public CareContextController(
            ICareContextService careContextService,
            ILinkPatientRepository linkPatientRepository,
            IOpenMrsClient openMrsClient,
            BahmniConfiguration bahmniConfiguration,
            HipFacilityResolver hipFacilityResolver = null
        )
        {
            this.careContextService = careContextService;
            this.linkPatientRepository = linkPatientRepository;
            this.openMrsClient = openMrsClient;
            this.bahmniConfiguration = bahmniConfiguration;
            this.hipFacilityResolver = hipFacilityResolver;
        }
        
        [Authorize]
        [HttpPost(PATH_ON_NOTIFY_CONTEXTS)]
        public AcceptedResult HipLinkOnNotifyContexts(HipLinkOnNotifyConfirmation confirmation)
        {
            Log.Information("Link on-notify context received.");
            if (confirmation.Error != null)
                Log.Information($" Error Code:{confirmation.Error.Code}," +
                                $" Error Message:{confirmation.Error.Message}");
            else if (confirmation.Acknowledgement != null)
                Log.Information($" Acknowledgment Status:{confirmation.Acknowledgement.Status}");
            Log.Information($" Resp RequestId:{confirmation.Response.RequestId}");
            return Accepted();
        }

        [Route(PATH_NEW_CARECONTEXT)]
        public async Task<ActionResult> PassContext([FromBody] NewContextRequest newContextRequest)
        {
            try
            {
                var (careContexts, exception) =
                    await linkPatientRepository.GetLinkedCareContextsOfPatient(newContextRequest.PatientReferenceNumber);
                if (exception != null)
                {
                    Log.Information("Failed to load linked care contexts for patient {PatientReferenceNumber}",
                        newContextRequest.PatientReferenceNumber);
                }
                var contextsToLink = new List<CareContextRepresentation>();
                var gatewayCallFailed = false;
                foreach (var context in newContextRequest.CareContexts)
                {
                    try
                    {
                        Log.Information("Processing care context for patient: " + newContextRequest.PatientReferenceNumber);
                        Log.Information($"context.ReferenceNumber: {context.ReferenceNumber} context.display: {context.Display}");
                        if (careContexts != null && careContextService.IsLinkedContext(careContexts, context.ReferenceNumber))
                        {
                            if (!await careContextService.CallNotifyContext(newContextRequest, context).ConfigureAwait(false))
                                gatewayCallFailed = true;
                            continue;
                        }

                        var visitUuid = context.ReferenceNumber!=null && context.ReferenceNumber.Split(":").Length >= 2
                            ? context.ReferenceNumber.Split(":")[1] : null;
                        if (!string.IsNullOrEmpty(visitUuid) && (hipFacilityResolver != null || bahmniConfiguration != null))
                        {
                            var hfrDetails = hipFacilityResolver != null
                                ? await hipFacilityResolver.Resolve(newContextRequest.HealthId, visitUuid).ConfigureAwait(false)
                                : await bahmniConfiguration.GetHfrDetailsByVisitUuid(visitUuid).ConfigureAwait(false);
                            var hipId = hfrDetails?.HfrId;
                            if (string.IsNullOrEmpty(hipId) && bahmniConfiguration != null)
                                hipId = bahmniConfiguration.GetDefaultHfrId();
                            Log.Information($"PassContext: HFR ID {hipId} for visit UUID {visitUuid}");
                        }
                        contextsToLink.Add(context);
                    }
                    catch (Exception contextException)
                    {
                        gatewayCallFailed = true;
                        Log.Error("PassContext failed for patient {PatientReferenceNumber} and care context {CareContextReference}",
                            newContextRequest.PatientReferenceNumber, context?.ReferenceNumber);
                    }
                }

                if (contextsToLink.Count > 0)
                {
                    try
                    {
                        var addRequest = contextsToLink.Count == newContextRequest.CareContexts.Count
                            ? newContextRequest
                            : new NewContextRequest(
                                newContextRequest.PatientReferenceNumber,
                                newContextRequest.PatientName,
                                contextsToLink,
                                newContextRequest.HealthId);
                        if (!await careContextService.CallAddContext(addRequest).ConfigureAwait(false))
                            gatewayCallFailed = true;
                    }
                    catch (Exception addException)
                    {
                        gatewayCallFailed = true;
                        Log.Error("PassContext add-context failed for patient {PatientReferenceNumber}",
                            newContextRequest.PatientReferenceNumber);
                    }
                }
                if (gatewayCallFailed)
                {
                    return StatusCode(StatusCodes.Status502BadGateway,
                        new ErrorRepresentation(new Error(ErrorCode.GatewayTimedOut,
                            "New care context linking to gateway failed for patient " +
                        newContextRequest.PatientReferenceNumber)));
                }
                return StatusCode(StatusCodes.Status200OK);
            }
            catch (Exception ex)
            {
                Log.Error("PassContext failed for patient {PatientReferenceNumber}",
                    newContextRequest?.PatientReferenceNumber);
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }
    }
}