using Scm4059.Contracts;
using Grpc.Core;

namespace Scm4059.Availability.Service;

public sealed class CapacityStore(AssignmentConfig assignment)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ResourceState> _resources = assignment.Resources
        .ToDictionary(r => r.Id, r => new ResourceState(r.Id, r.Name, r.Capacity), StringComparer.Ordinal);
    private readonly Dictionary<string, ReservationState> _reservations = new(StringComparer.Ordinal);

    public AvailabilityReply Get(string resourceId)
    {
        lock (_gate)
        {
            var resource = Find(resourceId);
            return Snapshot(resource);
        }
    }

    public ChangeReply Reserve(string transactionId, string resourceId, int credits)
    {
        lock (_gate)
        {
            RequirePositive(credits);
            var resource = Find(resourceId);
            if (_reservations.ContainsKey(transactionId))
                throw new CapacityRuleException(StatusCode.AlreadyExists, "Transaction already has a reservation.");
            EnsureAvailable(resource, credits);
            resource.Used += credits;
            _reservations.Add(transactionId, new ReservationState(resourceId, credits));
            return Change(resource);
        }
    }

    public ChangeReply Adjust(string transactionId, string resourceId, int newCredits)
    {
        lock (_gate)
        {
            RequirePositive(newCredits);
            if (!_reservations.TryGetValue(transactionId, out var reservation))
                throw new CapacityRuleException(StatusCode.NotFound, "Reservation was not found.");
            if (reservation.Released)
                throw new CapacityRuleException(StatusCode.FailedPrecondition, "Reservation was already released.");
            if (!StringComparer.Ordinal.Equals(resourceId, reservation.ResourceId))
                throw new CapacityRuleException(StatusCode.InvalidArgument, "A reservation cannot move between resources.");
            var resource = Find(resourceId);
            var delta = newCredits - reservation.Credits;
            if (delta > 0) EnsureAvailable(resource, delta);
            resource.Used += delta;
            reservation.Credits = newCredits;
            return Change(resource);
        }
    }

    public ChangeReply Release(string transactionId)
    {
        lock (_gate)
        {
            if (!_reservations.TryGetValue(transactionId, out var reservation))
                throw new CapacityRuleException(StatusCode.NotFound, "Reservation was not found.");
            if (reservation.Released)
                throw new CapacityRuleException(StatusCode.AlreadyExists, "Reservation has already been released.");
            var resource = Find(reservation.ResourceId);
            resource.Used -= reservation.Credits;
            reservation.Released = true;
            return Change(resource);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            foreach (var resource in _resources.Values) resource.Used = 0;
            _reservations.Clear();
        }
    }

    private ResourceState Find(string resourceId) =>
        _resources.TryGetValue(resourceId, out var resource)
            ? resource
            : throw new CapacityRuleException(StatusCode.NotFound, $"Resource '{resourceId}' was not found.");

    private static void RequirePositive(int credits)
    {
        if (credits <= 0) throw new CapacityRuleException(StatusCode.InvalidArgument, "Credits must be positive.");
    }

    private static void EnsureAvailable(ResourceState resource, int credits)
    {
        if (resource.Capacity - resource.Used < credits)
            throw new CapacityRuleException(StatusCode.FailedPrecondition, "Insufficient rental credits.");
    }

    private static AvailabilityReply Snapshot(ResourceState resource) => new()
    {
        ResourceId = resource.Id,
        ResourceName = resource.Name,
        Capacity = resource.Capacity,
        RemainingCapacity = resource.Capacity - resource.Used
    };

    private static ChangeReply Change(ResourceState resource) => new()
    {
        ResourceId = resource.Id,
        RemainingCapacity = resource.Capacity - resource.Used
    };

    private sealed class ResourceState(string id, string name, int capacity)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public int Capacity { get; } = capacity;
        public int Used { get; set; }
    }

    private sealed class ReservationState(string resourceId, int credits)
    {
        public string ResourceId { get; } = resourceId;
        public int Credits { get; set; } = credits;
        public bool Released { get; set; }
    }
}

public sealed class CapacityRuleException(StatusCode code, string message) : Exception(message)
{
    public StatusCode Code { get; } = code;
}
