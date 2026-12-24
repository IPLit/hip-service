using System;
using Newtonsoft.Json;

namespace In.ProjectEKA.HipService.SmsNotification.Model
{
    public class GatewaySmsNotifyRequestRepresentation
    {
        public SmsNotification notification { get; }

        [JsonIgnore]
        public string HipId { get; }

        public GatewaySmsNotifyRequestRepresentation(SmsNotification notification, string hipId = null)
        {
            this.notification = notification;
            HipId = hipId;
        }

        public string dump(Object o)
        {
            return JsonConvert.SerializeObject(o);
        }
    }
}