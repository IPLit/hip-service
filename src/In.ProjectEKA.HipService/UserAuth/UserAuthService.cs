using System;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using In.ProjectEKA.HipLibrary.Patient.Model;
using In.ProjectEKA.HipService.Common;
using In.ProjectEKA.HipService.Common.Model;
using In.ProjectEKA.HipService.DataFlow;
using In.ProjectEKA.HipService.Gateway;
using In.ProjectEKA.HipService.Logger;
using In.ProjectEKA.HipService.UserAuth.Model;
using Microsoft.Extensions.Logging;
using static In.ProjectEKA.HipService.Common.Constants;
using Error = In.ProjectEKA.HipLibrary.Patient.Model.Error;


namespace In.ProjectEKA.HipService.UserAuth
{
    public class UserAuthService : IUserAuthService
    {
        private readonly IUserAuthRepository userAuthRepository;
        private readonly ILogger<UserAuthController> logger;
        private readonly IGatewayClient gatewayClient;
        private readonly BahmniConfiguration bahmniConfiguration;


        public UserAuthService(IUserAuthRepository userAuthRepository, ILogger<UserAuthController> logger, IGatewayClient gatewayClient, BahmniConfiguration bahmniConfiguration)
        {
            this.userAuthRepository = userAuthRepository;
            this.logger = logger;
            this.gatewayClient = gatewayClient;
            this.bahmniConfiguration = bahmniConfiguration;
        }
       
        public Tuple<GatewayFetchModesRequestRepresentation, ErrorRepresentation> FetchModeResponse(
            FetchRequest fetchRequest, BahmniConfiguration bahmniConfiguration)
        {
            var healthId = fetchRequest.healthId;
            if (!(IsValidHealthId(healthId) || IsValidHealthNumber(healthId)))
                return new Tuple<GatewayFetchModesRequestRepresentation, ErrorRepresentation>
                    (null, new ErrorRepresentation(ErrorResponse.InvalidHealthId));
            if (IsValidHealthNumber(healthId))
            {
                healthId = Regex.Replace(healthId, @"^(.{2})(.{4})(.{4})(.{4})$", "$1-$2-$3-$4");
            }

            var requester = new Requester(bahmniConfiguration.Id, HIP);
            var purpose = fetchRequest.purpose;
            var query = purpose != null
                ? new FetchQuery(healthId, purpose, requester)
                : new FetchQuery(healthId, requester);
            var timeStamp = DateTime.Now.ToUniversalTime().ToString(DateTimeFormat);
            var requestId = Guid.NewGuid();
            return new Tuple<GatewayFetchModesRequestRepresentation, ErrorRepresentation>
                (new GatewayFetchModesRequestRepresentation(requestId, timeStamp, query), null);
        }
        
        public async Task<ErrorRepresentation> AuthInit(AuthInitRequest authInitRequest,string correlationId,BahmniConfiguration bahmniConfiguration,GatewayConfiguration gatewayConfiguration)
        {
            var (gatewayAuthInitRequestRepresentation, error) = AuthInitResponse(authInitRequest, bahmniConfiguration);
            if (error != null)
                return error;
            Guid requestId = gatewayAuthInitRequestRepresentation.requestId;
            var cmSuffix = gatewayConfiguration.CmSuffix;

            try
            {
                logger.Log(LogLevel.Information,
                    LogEvents.UserAuth,
                    "Request for auth-init to gateway: {@GatewayResponse}",
                    gatewayAuthInitRequestRepresentation.dump(gatewayAuthInitRequestRepresentation));
                logger.Log(LogLevel.Information, LogEvents.UserAuth, $"cmSuffix: {{cmSuffix}}," +
                                                                     $" correlationId: {{correlationId}}, " +
                                                                     $"healthId: {{healthId}}, requestId: {{requestId}}",
                    cmSuffix, correlationId, gatewayAuthInitRequestRepresentation.query.id, requestId);
                await gatewayClient.SendDataToGateway(PATH_AUTH_INIT, gatewayAuthInitRequestRepresentation, cmSuffix,
                    correlationId);
                var i = 0;
                do
                {
                    Thread.Sleep(gatewayConfiguration.TimeOut);
                    if (UserAuthMap.RequestIdToErrorMessage.TryRemove(requestId, out var gatewayError))
                    {
                        return new ErrorRepresentation(gatewayError);
                    }

                    if (UserAuthMap.RequestIdToTransactionIdMap.TryGetValue(requestId, out var transactionId))
                    {
                        logger.LogInformation(LogEvents.UserAuth,
                            "Response about to be send for requestId: {RequestId} with transactionId: {TransactionId}",
                            requestId, transactionId
                        );
                        UserAuthMap.HealthIdToTransactionId[authInitRequest.healthId] = transactionId;
                        return null;
                    }

                    i++;
                } while (i < gatewayConfiguration.Counter);
            }
            catch (Exception exception)
            {
                logger.LogWarning(LogEvents.UserAuth, exception, "Error happened for requestId: {RequestId} for" +
                                                               " auth-init request", requestId);
            }
            return new ErrorRepresentation(new Error(ErrorCode.GatewayTimedOut, "Gateway timed out"));
        }

        public Tuple<AuthConfirmPatient, ErrorRepresentation> GetPatientDetailsForDirectAuth(
            string healthId, GatewayConfiguration gatewayConfiguration)
        {
                var i = 0;
                do
                {
                    Thread.Sleep(gatewayConfiguration.TimeOut);
                    if (UserAuthMap.HealthIdToTransactionId.TryGetValue(healthId, out var transactionIdValue)
                        && Guid.TryParse(transactionIdValue, out var transactionId))
                    {
                        if (UserAuthMap.TransactionIdToAuthNotifyStatus.TryGetValue(transactionId, out var notifyStatus))
                        {
                            if (notifyStatus == AuthNotifyStatus.GRANTED)
                            {
                                UserAuthMap.TransactionIdToPatientDetails.TryGetValue(transactionId, out var patient);
                                return new Tuple<AuthConfirmPatient, ErrorRepresentation>(patient, null);
                            }
                            if (notifyStatus == AuthNotifyStatus.DENIED)
                            {
                                return new Tuple<AuthConfirmPatient, ErrorRepresentation>(null,
                                    new ErrorRepresentation(new Error(ErrorCode.ConsentNotGranted, "Consent Denied")));
                            }
                        }
                    }
                    i++;
                } while (i < gatewayConfiguration.Counter);
                return new Tuple<AuthConfirmPatient, ErrorRepresentation>(null,
                new ErrorRepresentation(new Error(ErrorCode.ConsentNotGranted, "Consent Not Approved")));
        }


        private Tuple<GatewayAuthInitRequestRepresentation, ErrorRepresentation> AuthInitResponse(
            AuthInitRequest authInitRequest, BahmniConfiguration bahmniConfiguration)
        {
            var healthId = authInitRequest.healthId;
            if (!(IsValidHealthId(healthId) || IsValidHealthNumber(healthId)))
                return new Tuple<GatewayAuthInitRequestRepresentation, ErrorRepresentation>
                    (null, new ErrorRepresentation(ErrorResponse.InvalidHealthId));
            if (IsValidHealthNumber(healthId))
            {
                healthId = Regex.Replace(healthId, @"^(.{2})(.{4})(.{4})(.{4})$", "$1-$2-$3-$4");
            }

            var timeStamp = DateTime.Now.ToUniversalTime().ToString(DateTimeFormat);
            var requestId = Guid.NewGuid();
            var requester = new Requester(bahmniConfiguration.Id, HIP);
            var purpose = authInitRequest.purpose;
            var authInitQuery = purpose != null
                ? new AuthInitQuery(healthId, purpose, authInitRequest.authMode, requester)
                : new AuthInitQuery(healthId, authInitRequest.authMode, requester);
            return new Tuple<GatewayAuthInitRequestRepresentation, ErrorRepresentation>
                (new GatewayAuthInitRequestRepresentation(requestId, timeStamp, authInitQuery), null);
        }
        
         public async Task<Tuple<AuthConfirmResponse, ErrorRepresentation>> AuthConfirm(AuthConfirmRequest authConfirmRequest,string correlationId,GatewayConfiguration gatewayConfiguration)
        {
            var (gatewayAuthConfirmRequestRepresentation, error) = AuthConfirmResponse(authConfirmRequest);
            if (error != null)
                return new Tuple<AuthConfirmResponse, ErrorRepresentation>(null, new ErrorRepresentation(new Error(ErrorCode.BadRequest,error.Error.Message)));
            var requestId = gatewayAuthConfirmRequestRepresentation.requestId;
            var cmSuffix = gatewayConfiguration.CmSuffix;

            try
            {
                logger.Log(LogLevel.Information,
                    LogEvents.UserAuth,
                    "Request for auth-confirm to gateway: {@GatewayResponse}",
                    gatewayAuthConfirmRequestRepresentation.dump(gatewayAuthConfirmRequestRepresentation));
                logger.Log(LogLevel.Information,
                    LogEvents.UserAuth, $" : {{cmSuffix}}, correlationId: {{correlationId}}," +
                                        $" authCode: {{authCode}}, transactionId: {{transactionId}} requestId: {{requestId}}",
                    cmSuffix, correlationId, gatewayAuthConfirmRequestRepresentation.credential.authCode,
                    gatewayAuthConfirmRequestRepresentation.transactionId, requestId);
                await gatewayClient.SendDataToGateway(PATH_AUTH_CONFIRM, gatewayAuthConfirmRequestRepresentation
                    , cmSuffix, correlationId);
                var i = 0;
                do
                {
                    Thread.Sleep(gatewayConfiguration.TimeOut + 8000);
                    if (UserAuthMap.RequestIdToErrorMessage.TryRemove(requestId, out var gatewayError))
                    {
                        return new Tuple<AuthConfirmResponse, ErrorRepresentation>(null, new ErrorRepresentation(gatewayError));
                    }

                    if (UserAuthMap.RequestIdToAccessToken.ContainsKey(requestId) &&
                        UserAuthMap.RequestIdToPatientDetails.ContainsKey(requestId))
                    {
                        logger.LogInformation(LogEvents.UserAuth,
                            "Response about to be send for requestId: {RequestId} with accessToken: {AccessToken}",
                            requestId, UserAuthMap.RequestIdToAccessToken[requestId]
                        );
                        return new Tuple<AuthConfirmResponse, ErrorRepresentation>(new AuthConfirmResponse(UserAuthMap.RequestIdToPatientDetails[requestId]), null);
                    }

                    i++;
                } while (i < gatewayConfiguration.Counter);
            }
            catch (Exception exception)
            {
                logger.LogWarning(LogEvents.UserAuth, exception, "Error happened for requestId: {RequestId}", requestId);
            }

            return new Tuple<AuthConfirmResponse, ErrorRepresentation>(null, new ErrorRepresentation(new Error(ErrorCode.GatewayTimedOut, "Gateway timed out")));

        }

        private Tuple<GatewayAuthConfirmRequestRepresentation, ErrorRepresentation> AuthConfirmResponse(
            AuthConfirmRequest authConfirmRequest)
        {
            var healthId = authConfirmRequest.healthId;
            if (!((IsValidHealthId(healthId) || IsValidHealthNumber(healthId)) && IsPresentInMap(healthId)))
                return new Tuple<GatewayAuthConfirmRequestRepresentation, ErrorRepresentation>
                    (null, new ErrorRepresentation(new Error(ErrorCode.InvalidHealthId, "HealthId is invalid")));
            var credential = authConfirmRequest.Demographic == null
                ? new AuthConfirmCredential(GetDecodedOtp(authConfirmRequest.authCode), null)
                : new AuthConfirmCredential(null, authConfirmRequest.Demographic);

            var transactionId = UserAuthMap.HealthIdToTransactionId[healthId];
            var timeStamp = DateTime.Now.ToUniversalTime().ToString(DateTimeFormat);
            var requestId = Guid.NewGuid();
            return new Tuple<GatewayAuthConfirmRequestRepresentation, ErrorRepresentation>
            (new GatewayAuthConfirmRequestRepresentation(requestId, timeStamp, transactionId, credential),
                null);
        }

        private static bool IsValidHealthId(string healthId)
        {
            string pattern = @"^[a-zA-Z]+(([a-zA-Z.0-9]+){2})[a-zA-Z0-9]+@[a-zA-Z]+$";
            return Regex.Match(healthId, pattern).Success;
        }

        private static string GetDecodedOtp(String authCode)
        {
            if (authCode == null) return null;
            var decodedOtp = Convert.FromBase64String(authCode);
            var otp = Encoding.UTF8.GetString(decodedOtp);
            return otp;
        }

        private static bool IsValidHealthNumber(string healthId)
        {
            string pattern = @"^(\d{14})$|^([0-9]{2}[-][0-9]{4}[-][0-9]{4}[-][0-9]{4})$";
            return Regex.Match(healthId, pattern).Success;
        }

        private static bool IsPresentInMap(string healthId)
        {
            return UserAuthMap.HealthIdToTransactionId.ContainsKey(healthId);
        }

        private string getHealthId(string accessToken)
        {
            var token = new JwtSecurityTokenHandler().ReadToken(accessToken) as JwtSecurityToken;
            if (token != null)
            {
                return token.Claims.First(c => c.Type == "abhaAddress").Value;
            }
            return null;
        }

        public async Task<Tuple<AuthConfirm, ErrorRepresentation>> OnAuthConfirmResponse(
            OnAuthConfirmRequest onAuthConfirmRequest)
        {
            var accessToken = onAuthConfirmRequest.auth.accessToken;
            var tokenError = CheckAccessToken(accessToken);
            if (tokenError != null)
            {
                return new Tuple<AuthConfirm, ErrorRepresentation>(null,
                    new ErrorRepresentation(tokenError));
            }
            var healthId = onAuthConfirmRequest.auth.patient != null ? onAuthConfirmRequest.auth.patient.id : null;
            if(healthId == null)
            {
                healthId = getHealthId(onAuthConfirmRequest.auth.accessToken);
            }
            var requestId = Guid.Parse(onAuthConfirmRequest.resp.RequestId);
            var hipId = bahmniConfiguration.GetDefaultHfrId();
            var token = new JwtSecurityTokenHandler().ReadToken(accessToken) as JwtSecurityToken;
            hipId = token?.Claims.First(c => c.Type == "hipId").Value;
            if (UserAuthMap.RequestIdToHipId.ContainsKey(requestId.ToString()))
            {
                if (hipId==null)
                    hipId = UserAuthMap.RequestIdToHipId[requestId.ToString()];
            }
            var authConfirmResponse = await SaveAuthConfirm(healthId, accessToken, hipId).ConfigureAwait(false);
            if (authConfirmResponse.Item2 != null)
                return authConfirmResponse;
            var authConfirm = authConfirmResponse.Item1;

            UserAuthMap.HealthIdToTransactionId.TryRemove(healthId, out _);
            UserAuthMap.RequestIdToAccessToken[requestId] = accessToken;
            var compositeKey = healthId + COMPOSITE_AUTH_KEY_SEPARATOR + hipId;
            UserAuthMap.HealthIdToAccessToken[compositeKey] = accessToken;

            UserAuthMap.RequestIdToPatientDetails[requestId] = onAuthConfirmRequest.auth.patient;
            return new Tuple<AuthConfirm, ErrorRepresentation>(authConfirm, null);
        }

        public async Task<ErrorRepresentation> AuthNotify(AuthNotifyRequest request)
        {
            var transactionId = Guid.Parse(request.auth.transactionId);
            if (!UserAuthMap.TransactionIdToAuthNotifyStatus.TryAdd(transactionId, request.auth.status))
            {
                return new ErrorRepresentation(new Error(ErrorCode.BadRequest, "Duplicate Transaction Id"));
            }
            if (request.auth.status == AuthNotifyStatus.GRANTED)
            {
                string hipId = null;
                if (UserAuthMap.RequestIdToHipId.ContainsKey(request.requestId.ToString()))
                {
                    hipId = UserAuthMap.RequestIdToHipId[request.requestId.ToString()];
                }
                UserAuthMap.TransactionIdToPatientDetails[transactionId] = request.auth.patient;
                var healthId = request.auth.patient.id;
                await SaveAuthConfirm(healthId, request.auth.accessToken, hipId).ConfigureAwait(false);
            }

            return null;
        }

        public async Task Dump(NdhmDemographics ndhmDemographics)
        {
            await userAuthRepository.AddDemographics(ndhmDemographics).ConfigureAwait(false);
            UserAuthMap.UpdateHealthIdToPhoneNumber(ndhmDemographics.PhoneNumber, ndhmDemographics.HealthId);
        }

        public async Task<Tuple<AuthConfirm, ErrorRepresentation>> HandleOnGenerateLinkToken(OnGenerateTokenRequest onGenerateTokenRequest)
        {
            var accessToken = onGenerateTokenRequest.LinkToken;
            var tokenError = CheckAccessToken(accessToken);
            if (tokenError != null)
            {
                return new Tuple<AuthConfirm, ErrorRepresentation>(null,
                    new ErrorRepresentation(tokenError));
                   
            }
            var healthId = onGenerateTokenRequest.AbhaAddress;
            if(string.IsNullOrEmpty(healthId))
            {
                healthId = getHealthId(accessToken);
            }
            var token = new JwtSecurityTokenHandler().ReadToken(accessToken) as JwtSecurityToken;
            var hipId = token?.Claims.First(c => c.Type == "hipId").Value;
            if (UserAuthMap.RequestIdToHipId.ContainsKey(onGenerateTokenRequest.Response.RequestId))
            {
                if (string.IsNullOrEmpty(hipId))
                    hipId = UserAuthMap.RequestIdToHipId[onGenerateTokenRequest.Response.RequestId];
            }
            Tuple<AuthConfirm, ErrorRepresentation> authConfirmResponse = await updateAuthConfirmRepository(healthId, accessToken, hipId);
            if (authConfirmResponse.Item2 != null)
            {
                return authConfirmResponse;
            }
            var requestId = Guid.Parse(onGenerateTokenRequest.Response.RequestId);
            updateUserAuthMaps(accessToken, healthId, requestId, hipId);
            return authConfirmResponse;
        }

        public Error CheckAccessToken(string accessToken)
        {
            Log.Debug($"accessToken: {{accessToken}}", accessToken);
            if (accessToken != null)
            {
                var token = new JwtSecurityTokenHandler().ReadToken(accessToken) as JwtSecurityToken;
                if (token?.Claims.First(c => c.Type == "abhaAddress").Value == null)
                    return new Error(ErrorCode.BadRequest, "Invalid Access token");
                var expInUnixTimeStamp = token?.Claims.First(c => c.Type == "exp").Value;
                var exp = DateTimeOffset
                    .FromUnixTimeSeconds(long.Parse(expInUnixTimeStamp ?? throw new InvalidOperationException()))
                    .LocalDateTime;
                if (DateTime.Compare(exp, DateTime.Now.ToLocalTime()) < 0)
                    return new Error(ErrorCode.BadRequest, "Invalid Access token");
                return null;
            }
            return new Error(ErrorCode.BadRequest,
                "Access token should not be null");

        }

        private void updateUserAuthMaps(string accessToken, string healthId, Guid requestId, string hipId)
        {
            if (hipId == null)
            {
                hipId = bahmniConfiguration.GetDefaultHfrId();
                var token = new JwtSecurityTokenHandler().ReadToken(accessToken) as JwtSecurityToken;
                if (token != null)
                {
                    hipId = token.Claims.First(c => c.Type == "hipId").Value;
                }
                if (string.IsNullOrEmpty(hipId) && UserAuthMap.RequestIdToHipId.ContainsKey(requestId.ToString()))
                {
                    hipId = UserAuthMap.RequestIdToHipId[requestId.ToString()];
                }
            }
            var compositeKey = healthId + COMPOSITE_AUTH_KEY_SEPARATOR + hipId;
            UserAuthMap.RequestIdToAccessToken[requestId] = accessToken;
            UserAuthMap.HealthIdToAccessToken[compositeKey] = accessToken;
        }

        private async Task<Tuple<AuthConfirm, ErrorRepresentation>> updateAuthConfirmRepository(string healthId, string accessToken, string hipId)
        {
            return await SaveAuthConfirm(healthId, accessToken, hipId).ConfigureAwait(false);
        }

        private async Task<bool> RememberHipDetails(string healthId, string hipId, string hipName, string accessToken,
            bool replaceExisting)
        {
            if (userAuthRepository == null || string.IsNullOrWhiteSpace(healthId) || string.IsNullOrWhiteSpace(hipId))
                return false;

            var current = await userAuthRepository.GetAuthDetailsByHealthId(healthId, hipId).ConfigureAwait(false);
            var existing = current != null && current.Item2 == null ? current.Item1 : null;
            var incomingToken = string.IsNullOrWhiteSpace(accessToken) ? null : accessToken;
            if (existing != null && !string.IsNullOrEmpty(existing.HipId) &&
                existing.HipId.Equals(hipId, StringComparison.OrdinalIgnoreCase))
            {
                var name = string.IsNullOrEmpty(hipName) ? existing.HipName : hipName;
                var storedToken = string.IsNullOrWhiteSpace(existing.AccessToken) ? null : existing.AccessToken;
                var token = incomingToken ?? storedToken;
                var nameUnchanged = string.Equals(name, existing.HipName, StringComparison.OrdinalIgnoreCase);
                var tokenUnchanged = string.Equals(token, storedToken);
                if (nameUnchanged && tokenUnchanged)
                    return true;
                var tokenToStore = string.IsNullOrWhiteSpace(token) ? existing.AccessToken : token;
                return userAuthRepository.Update(new AuthConfirm(healthId, hipId, tokenToStore, name));
            }

            if (existing != null && !replaceExisting)
                return true;

            if (incomingToken == null)
                return false;

            var nameNew = NameForStoredHip(hipId, hipName);
            var added = await userAuthRepository.Add(new AuthConfirm(healthId, hipId, incomingToken, nameNew))
                .ConfigureAwait(false);
            return added.HasValue;
        }

        private async Task<string> LookupHipName(string healthId, string hipId)
        {
            if (!string.IsNullOrEmpty(healthId)
                && UserAuthMap.HealthIdToLatestVisitUuid.TryGetValue(healthId, out var visitUuid)
                && !string.IsNullOrEmpty(visitUuid))
            {
                var details = await bahmniConfiguration.GetHfrDetailsByVisitUuid(visitUuid).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(details?.HfrName)
                    && string.Equals(details.HfrId, hipId, StringComparison.OrdinalIgnoreCase))
                    return details.HfrName;
            }

            if (string.Equals(hipId, bahmniConfiguration.GetDefaultHfrId(), StringComparison.OrdinalIgnoreCase))
                return bahmniConfiguration.GetDefaultFacilityName();
            return null;
        }

        private async Task<Tuple<AuthConfirm, ErrorRepresentation>> SaveAuthConfirm(string healthId, string accessToken, string hipId = null)
        {
            string hipName = "";
            if (!string.IsNullOrWhiteSpace(healthId) && !string.IsNullOrWhiteSpace(accessToken) && userAuthRepository != null)
            {
                if (string.IsNullOrWhiteSpace(hipId))
                {
                    hipId = bahmniConfiguration.GetDefaultHfrId();
                    var token = new JwtSecurityTokenHandler().ReadToken(accessToken) as JwtSecurityToken;
                    if (token != null)
                    {
                        hipId = token.Claims.First(c => c.Type == "hipId").Value;
                    }
                }
                var authDetails = await userAuthRepository.GetAuthDetailsByHealthId(healthId, hipId).ConfigureAwait(false);
                var stored = authDetails != null && authDetails.Item2 == null ? authDetails.Item1 : null;
                if (stored != null)
                    hipName = NameForStoredHip(stored.HipId, stored.HipName);
                else
                    hipName = await LookupHipName(healthId, hipId).ConfigureAwait(false)
                              ?? NameForStoredHip(hipId, null);

                await RememberHipDetails(healthId, hipId, hipName, accessToken, true).ConfigureAwait(false);
            }

            return new Tuple<AuthConfirm, ErrorRepresentation>(
                new AuthConfirm(healthId, hipId, accessToken, hipName), null);
        }

        private string NameForStoredHip(string hipId, string hipName)
        {
            if (!string.IsNullOrEmpty(hipName))
                return hipName;
            if (string.Equals(hipId, bahmniConfiguration.GetDefaultHfrId(), StringComparison.OrdinalIgnoreCase))
                return bahmniConfiguration.GetDefaultFacilityName();
            return hipId;
        }
    }
}