using Grpc.Core;
using Scm4059.Contracts;

namespace Scm4059.Availability.Service;

public sealed class AvailabilityGrpcService(CapacityStore store, ILogger<AvailabilityGrpcService> logger)
    : global::Scm4059.Contracts.Availability.AvailabilityBase
{
    public override Task<AvailabilityReply> GetAvailability(AvailabilityRequest request, ServerCallContext context) =>
        Run(() => store.Get(request.ResourceId));

    public override Task<ChangeReply> Reserve(ReservationChange request, ServerCallContext context) =>
        Run(() => store.Reserve(request.TransactionId, request.ResourceId, request.Credits));

    public override Task<ChangeReply> Adjust(ReservationChange request, ServerCallContext context) =>
        Run(() => store.Adjust(request.TransactionId, request.ResourceId, request.Credits));

    public override Task<ChangeReply> Release(ReleaseRequest request, ServerCallContext context) =>
        Run(() => store.Release(request.TransactionId));

    public override Task<ResetReply> Reset(ResetRequest request, ServerCallContext context)
    {
        if (!request.Confirm) throw new RpcException(new Status(StatusCode.InvalidArgument, "Set confirm=true to reset."));
        store.Reset();
        return Task.FromResult(new ResetReply { Reset = true });
    }

    private Task<T> Run<T>(Func<T> action)
    {
        try { return Task.FromResult(action()); }
        catch (CapacityRuleException ex) { throw new RpcException(new Status(ex.Code, ex.Message)); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected availability service failure");
            throw new RpcException(new Status(StatusCode.Internal, "Availability operation failed."));
        }
    }
}
