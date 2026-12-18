using CoreWCF;
using Grpc.Core;
using Scm4059.Contracts;

namespace Scm4059.Rental.Service.Services;

public sealed class AvailabilitySoapService(Availability.AvailabilityClient availability) : IAvailabilitySoap
{
    public async Task<AvailabilitySoapReply> GetAvailability(string resourceId)
    {
        try
        {
            var result = await availability.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = resourceId }).ResponseAsync;
            return new AvailabilitySoapReply
            {
                ResourceId = result.ResourceId,
                ResourceName = result.ResourceName,
                Capacity = result.Capacity,
                RemainingCapacity = result.RemainingCapacity
            };
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            throw new FaultException("Invalid resource ID.");
        }
        catch (RpcException)
        {
            throw new FaultException("Availability service is unavailable.");
        }
    }
}
