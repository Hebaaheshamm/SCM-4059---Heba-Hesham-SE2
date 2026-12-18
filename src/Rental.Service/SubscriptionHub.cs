using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace Scm4059.Rental.Service;

public sealed class SubscriptionHub
{
    private readonly ConcurrentDictionary<Guid, Subscriber> _subscribers = new();

    public Guid Add(WebSocket socket)
    {
        var id = Guid.NewGuid();
        _subscribers[id] = new Subscriber(socket);
        return id;
    }

    public void Subscribe(Guid id, string resourceId)
    {
        if (_subscribers.TryGetValue(id, out var subscriber)) subscriber.Resources.TryAdd(resourceId, 0);
    }

    public void Remove(Guid id) => _subscribers.TryRemove(id, out _);

    public Task SendDirectAsync(Guid id, object message, CancellationToken cancellationToken) =>
        _subscribers.TryGetValue(id, out var subscriber)
            ? SendAsync(subscriber, message, cancellationToken)
            : Task.CompletedTask;

    public async Task PublishAsync(string transactionId, string resourceId, string eventType,
        int remainingCapacity, CancellationToken cancellationToken)
    {
        var message = new
        {
            transactionId,
            resourceId,
            eventType,
            remainingCapacity
        };
        var targets = _subscribers.Values.Where(s => s.Resources.ContainsKey(resourceId)).ToArray();
        await Task.WhenAll(targets.Select(s => SendAsync(s, message, cancellationToken)));
    }

    private static async Task SendAsync(Subscriber subscriber, object message, CancellationToken cancellationToken)
    {
        if (subscriber.Socket.State != WebSocketState.Open) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        await subscriber.SendGate.WaitAsync(cancellationToken);
        try
        {
            if (subscriber.Socket.State == WebSocketState.Open)
                await subscriber.Socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, cancellationToken);
        }
        catch (WebSocketException)
        {
            // A disconnected subscriber must not make an already committed REST operation fail.
        }
        finally { subscriber.SendGate.Release(); }
    }

    private sealed class Subscriber(WebSocket socket)
    {
        public WebSocket Socket { get; } = socket;
        public ConcurrentDictionary<string, byte> Resources { get; } = new(StringComparer.Ordinal);
        public SemaphoreSlim SendGate { get; } = new(1, 1);
    }
}
