using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using In.ProjectEKA.HipLibrary.Patient;
using In.ProjectEKA.HipLibrary.Patient.Model;
using In.ProjectEKA.HipService.Common;
using In.ProjectEKA.HipService.Common.Model;
using In.ProjectEKA.HipService.Gateway;
using In.ProjectEKA.HipService.Link.Model;
using In.ProjectEKA.HipService.Logger;
using In.ProjectEKA.HipService.UserAuth;
using In.ProjectEKA.HipService.UserAuth.Model;
using Microsoft.Extensions.Options;
using Optional.Unsafe;

namespace In.ProjectEKA.HipService.Link
{
    using static Constants;

    public class CareContextService : ICareContextService
    {
        private readonly HttpClient httpClient;
        private readonly IUserAuthRepository userAuthRepository;
        private readonly IUserAuthService  userAuthService;
        private readonly BahmniConfiguration bahmniConfiguration;
        private readonly ILinkPatientRepository linkPatientRepository;
        private readonly LinkPatient linkPatient;
        private readonly IOptions<HipConfiguration> hipConfiguration;
        private readonly IGatewayClient gatewayClient;
        private readonly GatewayConfiguration gatewayConfiguration;
        private readonly HipFacilityResolver hipFacilityResolver;
        private readonly IPatientRepository patientRepository;
        public CareContextService(HttpClient httpClient, IUserAuthRepository userAuthRepository,
            BahmniConfiguration bahmniConfiguration, ILinkPatientRepository linkPatientRepository, LinkPatient linkPatient, IOptions<HipConfiguration> hipConfiguration, IGatewayClient gatewayClient, GatewayConfiguration gatewayConfiguration,
            IUserAuthService userAuthService, HipFacilityResolver hipFacilityResolver, IPatientRepository patientRepository)
        {
            this.httpClient = httpClient;
            this.userAuthRepository = userAuthRepository;
            this.bahmniConfiguration = bahmniConfiguration;
            this.linkPatientRepository = linkPatientRepository;
            this.linkPatient = linkPatient;
            this.hipConfiguration = hipConfiguration;
            this.gatewayClient = gatewayClient;
            this.gatewayConfiguration = gatewayConfiguration;
            this.userAuthService = userAuthService;
            this.hipFacilityResolver = hipFacilityResolver;
            this.patientRepository = patientRepository;
        }

        private async Task<HfrDetails> ResolveHip(string healthId, string visitUuid)
        {
            var details = await hipFacilityResolver.Resolve(healthId, visitUuid).ConfigureAwait(false);
            return details;
        }

        public async Task<Tuple<GatewayAddContextsRequestRepresentation, ErrorRepresentation>> AddContextsResponse(
            NewContextRequest addContextsRequest, string cmSuffix, Guid requestId)
        {
            var careContexts = addContextsRequest.CareContexts;
            var abhaAddress = addContextsRequest.HealthId;
            var linkReferenceNumber = requestId.ToString();
            
            if (!await linkPatient.SaveInitiatedLinkRequest(requestId.ToString(), null, linkReferenceNumber)
                .ConfigureAwait(false))
                return new Tuple<GatewayAddContextsRequestRepresentation, ErrorRepresentation>
                    (null, new ErrorRepresentation(new Error(ErrorCode.DuplicateRequestId, ErrorMessage.DuplicateRequestId)));
            var careContextReferenceNumbers = addContextsRequest.CareContexts
                .Select(context => context.ReferenceNumber)
                .ToArray();
            var linkConfirmationRepresentations = BuildPatientLinks(
                addContextsRequest.PatientReferenceNumber,
                addContextsRequest.PatientName,
                careContexts);
            var (_, exception1) = await linkPatientRepository.SaveRequestWith(
                    linkReferenceNumber,
                    cmSuffix,
                    abhaAddress,
                    addContextsRequest.PatientReferenceNumber,
                    careContextReferenceNumbers)
                .ConfigureAwait(false);
            if (exception1 != null)
                return new Tuple<GatewayAddContextsRequestRepresentation, ErrorRepresentation>
                (null, new ErrorRepresentation(new Error(ErrorCode.ServerInternalError,
                    ErrorMessage.DatabaseStorageError)));
            return new Tuple<GatewayAddContextsRequestRepresentation, ErrorRepresentation>
                (new GatewayAddContextsRequestRepresentation(
                    abhaAddress,
                    linkConfirmationRepresentations), null);
        }
        
        public async Task SetAccessToken(string healthId, string hipId)
        {
            var demographics = (await userAuthRepository.GetDemographics(healthId).ConfigureAwait(false)).ValueOrDefault();
            if (demographics != null)
                UserAuthMap.UpdateHealthIdToPhoneNumber(demographics.PhoneNumber, healthId);
            var compositeKey = healthId + COMPOSITE_AUTH_KEY_SEPARATOR + hipId;
            if (UserAuthMap.HealthIdToAccessToken.TryGetValue(compositeKey, out var existingLinkToken)
                && !string.IsNullOrEmpty(existingLinkToken))
            {
                var error = userAuthService.CheckAccessToken(existingLinkToken);
                if (error == null)
                    return;
            }
            var (linkTokenFromDb,exception) = await userAuthRepository.GetAccessToken(healthId, hipId);
            if (!string.IsNullOrWhiteSpace(linkTokenFromDb))
            {
                 var error = userAuthService.CheckAccessToken(linkTokenFromDb);
                 if (error == null)
                 {
                     Log.Debug("SetAccessToken: Using existing valid db access token for healthId: {HealthId} and hipId: {HipId} with linkToken: {LinkTokenFromDb}",
                         healthId, hipId, linkTokenFromDb); 
                     UserAuthMap.HealthIdToAccessToken[compositeKey] = linkTokenFromDb;
                     return;
                 }
            }
            var requestId = Guid.NewGuid();
            if (demographics == null
                || string.IsNullOrWhiteSpace(demographics.Gender)
                || string.IsNullOrWhiteSpace(demographics.DateOfBirth))
            {
                Log.Error(
                    "Cannot request a link token for healthId: {healthId} and hipId: {hipId}. Stored access token is empty and patient demographics are missing.",
                    healthId, hipId);
                return;
            }
            Log.Information(
                "No usable link token stored for healthId: {healthId} and hipId: {hipId}. Requesting a new token.",
                healthId, hipId);
            UserAuthMap.RequestIdToHipId[requestId.ToString()] = hipId;
            var generateTokenPayload = new GenerateLinkTokenRequest(demographics.HealthId, demographics.Name,
                demographics.Gender, demographics.DateOfBirth.Split("-").First());

            var tokenRequested = await gatewayClient.TrySendDataToGateway(PATH_GENERATE_TOKEN, generateTokenPayload,
                gatewayConfiguration.CmSuffix, Guid.NewGuid().ToString(), hipId: hipId, requestId: requestId.ToString());
            if (!tokenRequested.Succeeded)
            {
                UserAuthMap.RequestIdToHipId.TryRemove(requestId.ToString(), out _);
                Log.Error(
                    "Failed to request link token from gateway for healthId: {HealthId} and hipId: {HipId}",
                    healthId, hipId);
                return;
            }
            var i = 0;
            do
            {
                await Task.Delay(gatewayConfiguration.TimeOut + 8000).ConfigureAwait(false);
                if (UserAuthMap.RequestIdToErrorMessage.TryRemove(requestId, out _))
                {
                    break;
                }

                if (UserAuthMap.RequestIdToAccessToken.ContainsKey(requestId))
                {
                    Log.Information(
                        "Response about to be send for requestId: {RequestId} and HealthId: {HealthId}",
                        requestId, demographics.HealthId
                    );
                    break;
                }
                i++;
            } while (i < gatewayConfiguration.Counter);
        }

        public async Task<Tuple<GatewayNotificationContextRepresentation, ErrorRepresentation>> NotificationContextResponse(
            NewContextRequest notifyContextRequest, CareContextRepresentation context)
        {
            var id = notifyContextRequest.HealthId;
            var patientReference = notifyContextRequest.PatientReferenceNumber;
            var careContextReference = context.ReferenceNumber;
            var hiTypes = HiTypesOf(context).Select(hiType => hiType.ToString()).ToList();
            // Extract visit UUID from care context reference (format: "patientId:visitUuid")
            var visitUuid = bahmniConfiguration.ExtractVisitUuidFromReference(careContextReference);
            var hfrDetails = await ResolveHip(id, visitUuid).ConfigureAwait(false);
            var hipId = hfrDetails?.HfrId;
            if (string.IsNullOrEmpty(hipId))
                hipId = bahmniConfiguration.GetDefaultHfrId();
            var patient = new NotificationPatientContext(id);
            var careContext = new NotificationCareContext(patientReference, careContextReference);
            var hip = new NotificationContextHip(hipId);
            var date = DateTime.Now.ToUniversalTime().ToString(DateTimeFormat);
            var notification = new NotificationContext(patient, careContext, hiTypes, date, hip);
            return new Tuple<GatewayNotificationContextRepresentation, ErrorRepresentation>
                (new GatewayNotificationContextRepresentation(notification), null);
        }

        public async Task<bool> CallNotifyContext(NewContextRequest newContextRequest, CareContextRepresentation context)
        {
            try
            {
                var (gatewayNotificationContextRepresentation, error) =
                    await NotificationContextResponse(newContextRequest, context).ConfigureAwait(false);
                if (error != null)
                {
                    Log.Information("Notify for Care Context failed with error: {@Error}", error);
                    return false;
                }

                var cmSuffix = gatewayConfiguration.CmSuffix;
                // Extract visit UUID from care context reference
                var visitUuid = bahmniConfiguration.ExtractVisitUuidFromReference(context.ReferenceNumber);
                var hfrDetails = await ResolveHip(newContextRequest.HealthId, visitUuid).ConfigureAwait(false);
                var hipId = hfrDetails?.HfrId;
                if (string.IsNullOrEmpty(hipId))
                    hipId = bahmniConfiguration.GetDefaultHfrId();
                await EnsureDemographics(newContextRequest.HealthId, newContextRequest.PatientReferenceNumber,
                    newContextRequest.PatientName).ConfigureAwait(false);
                await SetAccessToken(newContextRequest.HealthId, hipId).ConfigureAwait(false);
                var compositeKey = newContextRequest.HealthId + COMPOSITE_AUTH_KEY_SEPARATOR + hipId;
                if (!UserAuthMap.HealthIdToAccessToken.TryGetValue(compositeKey, out var linkToken)
                    || string.IsNullOrEmpty(linkToken))
                {
                    Log.Error("Unable to get link token for healthId: {healthId} and hipId: {hipId}. Skipping care context notification for patient {PatientReferenceNumber} and care context {CareContextReference}",
                        newContextRequest.HealthId, hipId, newContextRequest.PatientReferenceNumber, context.ReferenceNumber);
                    return false;
                }
                UserAuthMap.UpdateHealthIdToLatestVisitUuid(newContextRequest.HealthId, visitUuid);
                Log.Information(
                    "Request for notification-contexts to gateway: {@GatewayResponse}",
                    gatewayNotificationContextRepresentation.dump(gatewayNotificationContextRepresentation));
                var sent = await gatewayClient.TrySendDataToGateway(PATH_NOTIFY_PATIENT_CONTEXTS,
                    gatewayNotificationContextRepresentation,
                    cmSuffix, Guid.NewGuid().ToString(), hipId:hipId, linkToken:linkToken, requestId: Guid.NewGuid().ToString());
                if (!sent.Succeeded)
                {
                    Log.Information(
                        "Failed to send care context notification to gateway for patient {PatientReferenceNumber} and care context {CareContextReference}",
                        newContextRequest.PatientReferenceNumber, context.ReferenceNumber);
                    return false;
                }
                return true;
            }
            catch (Exception exception)
            {
                Log.Error("Error happened for notification-care context request for patient {PatientReferenceNumber} and care context {CareContextReference}",
                    newContextRequest?.PatientReferenceNumber, context?.ReferenceNumber);
                return false;
            }
        }

        public async Task<bool> CallAddContext(NewContextRequest newContextRequest)
        {
            try
            {
                var abhaAddress = newContextRequest.HealthId.Trim();
                // Extract visit UUID from first care context (if available)
                var visitUuid = newContextRequest.CareContexts?.First() != null
                    ? bahmniConfiguration.ExtractVisitUuidFromReference(newContextRequest.CareContexts.First().ReferenceNumber)
                    : null;
                UserAuthMap.UpdateHealthIdToLatestVisitUuid(abhaAddress, visitUuid);
                // Seed phone→healthId early so concurrent SMS notify can resolve facility without racing SetAccessToken.
                var demographics = (await userAuthRepository.GetDemographics(abhaAddress).ConfigureAwait(false)).ValueOrDefault();
                if (demographics != null)
                    UserAuthMap.UpdateHealthIdToPhoneNumber(demographics.PhoneNumber, abhaAddress);
                var hfrDetails = await ResolveHip(abhaAddress, visitUuid).ConfigureAwait(false);
                var hipId = hfrDetails?.HfrId;
                if (string.IsNullOrEmpty(hipId))
                    hipId = bahmniConfiguration.GetDefaultHfrId();
                await EnsureDemographics(abhaAddress, newContextRequest.PatientReferenceNumber,
                    newContextRequest.PatientName).ConfigureAwait(false);
                await SetAccessToken(abhaAddress, hipId).ConfigureAwait(false);
                var compositeKey = abhaAddress + COMPOSITE_AUTH_KEY_SEPARATOR + hipId;
                if (!UserAuthMap.HealthIdToAccessToken.TryGetValue(compositeKey, out var linkToken)
                    || string.IsNullOrEmpty(linkToken))
                {
                    Log.Error(
                        "Unable to get link token: {linkToken} for healthId: {healthId} and hipId: {hipId}. Skipping add-care context for patient {PatientReferenceNumber}",
                        linkToken, abhaAddress, hipId, newContextRequest.PatientReferenceNumber);
                    return false;
                }
                var cmSuffix = gatewayConfiguration.CmSuffix;
                var requestId = Guid.NewGuid();
                var (gatewayAddContextsRequestRepresentation, error) =
                    await AddContextsResponse(newContextRequest, cmSuffix, requestId);
                if (error != null)
                {
                    Log.Error("Linking Care Context failed with error: {@Error}", error);
                    return false;
                }
                Log.Information(
                    "Request for add-context to gateway: {@GatewayResponse}",
                    gatewayAddContextsRequestRepresentation.dump(gatewayAddContextsRequestRepresentation));
                var sent = await gatewayClient.TrySendDataToGateway(PATH_ADD_PATIENT_CONTEXTS,
                    gatewayAddContextsRequestRepresentation,
                    cmSuffix, Guid.NewGuid().ToString(), hipId:hipId, linkToken:linkToken, requestId: requestId.ToString());
                if (sent.AlreadyLinked)
                {
                    Log.Information(
                        "Care context already linked at gateway for patient {PatientReferenceNumber}. Recording it locally and sending context notify.",
                        newContextRequest.PatientReferenceNumber);
                    await RememberLinkedCareContexts(newContextRequest, requestId.ToString()).ConfigureAwait(false);
                    var notified = true;
                    foreach (var context in newContextRequest.CareContexts)
                    {
                        if (!await CallNotifyContext(newContextRequest, context).ConfigureAwait(false))
                            notified = false;
                    }
                    return notified;
                }

                if (!sent.Succeeded)
                {
                    Log.Information(
                        "Failed to send add-care context request to gateway for patient {PatientReferenceNumber}",
                        newContextRequest.PatientReferenceNumber);
                    return false;
                }
                await RememberLinkedCareContexts(newContextRequest, requestId.ToString()).ConfigureAwait(false);
                return true;
            }
            catch (Exception exception)
            {
                Log.Error("Error happened for add-care context request for patient {PatientReferenceNumber}",
                    newContextRequest?.PatientReferenceNumber);
                return false;
            }
        }

        public static List<LinkConfirmationRepresentation> BuildPatientLinks(
            string patientReferenceNumber,
            string patientName,
            IEnumerable<CareContextRepresentation> careContexts)
        {
            return (careContexts ?? Enumerable.Empty<CareContextRepresentation>())
                .SelectMany(careContext => HiTypesOf(careContext)
                    .Select(hiType => new { HiType = hiType, CareContext = careContext }))
                .GroupBy(item => item.HiType)
                .Select(group => new LinkConfirmationRepresentation(
                    patientReferenceNumber,
                    patientName,
                    group.Select(item => new CareContextRepresentation(
                            item.CareContext.ReferenceNumber,
                            item.CareContext.Display))
                        .ToList(),
                    group.Key.ToString(),
                    group.Count()))
                .ToList();
        }

        private static IEnumerable<HiType> HiTypesOf(CareContextRepresentation careContext)
        {
            if (careContext?.HiTypes != null && careContext.HiTypes.Any())
                return careContext.HiTypes;

            return new[] { HiType.OPConsultation };
        }

        public bool IsLinkedContext(List<string> careContexts, string context)
        {
            return careContexts.Any(careContext => careContext.Equals(context, StringComparison.OrdinalIgnoreCase));
        }

        private async Task EnsureDemographics(string healthId, string patientReferenceNumber, string patientName)
        {
            if (string.IsNullOrWhiteSpace(healthId))
                return;

            var existing = (await userAuthRepository.GetDemographics(healthId).ConfigureAwait(false)).ValueOrDefault();
            if (existing != null
                && !string.IsNullOrWhiteSpace(existing.Gender)
                && !string.IsNullOrWhiteSpace(existing.DateOfBirth))
                return;

            if (patientRepository == null || string.IsNullOrWhiteSpace(patientReferenceNumber))
                return;

            try
            {
                var patient = (await patientRepository.PatientR4WithAsync(patientReferenceNumber).ConfigureAwait(false))
                    .ValueOrDefault();
                if (patient?.Gender == null || string.IsNullOrWhiteSpace(patient.DateOfBirth))
                {
                    Log.Error(
                        "Cannot build demographics for healthId {healthId} from patient {patientReferenceNumber}",
                        healthId, patientReferenceNumber);
                    return;
                }

                var name = !string.IsNullOrWhiteSpace(patient.Name) ? patient.Name : patientName;
                await userAuthService.Dump(new NdhmDemographics(
                    healthId,
                    name,
                    patient.Gender.ToString(),
                    patient.DateOfBirth,
                    UserAuthMap.NormalizePhoneNumber(patient.PhoneNumber))).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Log.Error("Failed to load demographics for healthId {healthId}. {error}", healthId, exception.Message);
            }
        }

        private async Task RememberLinkedCareContexts(NewContextRequest newContextRequest, string linkReferenceNumber)
        {
            var referenceNumbers = newContextRequest.CareContexts?
                .Select(context => context.ReferenceNumber)
                .Where(reference => !string.IsNullOrEmpty(reference))
                .Distinct()
                .ToList();
            if (referenceNumbers == null || referenceNumbers.Count == 0)
                return;

            var saved = await linkPatientRepository.Save(
                    newContextRequest.HealthId,
                    newContextRequest.PatientReferenceNumber,
                    linkReferenceNumber,
                    referenceNumbers,
                    Guid.Empty)
                .ConfigureAwait(false);
            if (!saved.HasValue)
            {
                Log.Error(
                    "Failed to record linked care contexts for patient {PatientReferenceNumber}",
                    newContextRequest.PatientReferenceNumber);
            }
        }

    }
}