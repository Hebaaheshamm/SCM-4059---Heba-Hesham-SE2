using CoreWCF;
using System.Runtime.Serialization;

namespace Scm4059.Rental.Service.Services;

[ServiceContract(Namespace = "urn:scm:4059:equipment")]
public interface IAvailabilitySoap
{
    [OperationContract(Action = "urn:scm:4059:equipment/IAvailabilitySoap/GetAvailability", ReplyAction = "*")]
    Task<AvailabilitySoapReply> GetAvailability(string resourceId);
}

[DataContract(Namespace = "urn:scm:4059:equipment")]
public sealed class AvailabilitySoapReply
{
    [DataMember(Order = 1)] public string ResourceId { get; set; } = "";
    [DataMember(Order = 2)] public string ResourceName { get; set; } = "";
    [DataMember(Order = 3)] public int Capacity { get; set; }
    [DataMember(Order = 4)] public int RemainingCapacity { get; set; }
}
