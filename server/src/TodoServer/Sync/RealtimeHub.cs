using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace TodoServer.Sync;

/// <summary>
/// Fans out change notifications to the user's open GET /realtime streams (in memory, single process).
/// Event: {"Id","RequestId","Operation":"Created|Updated|Deleted","Type":"TaskFolder|Task|Setting|FolderGroup","Payload"}.
/// The app ignores events whose RequestId is its own X-Todo-Request-Id, and syncs on the others.
/// </summary>
public sealed class RealtimeHub
{
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<Guid, Channel<string>>> _subscribers = new();

    public Subscription Subscribe(int userPk)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(100)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        var id = Guid.NewGuid();
        _subscribers.GetOrAdd(userPk, _ => new())[id] = channel;
        return new Subscription(channel.Reader, () =>
        {
            if (_subscribers.TryGetValue(userPk, out var subs))
                subs.TryRemove(id, out _);
        });
    }

    public int Count(int userPk) => _subscribers.TryGetValue(userPk, out var subs) ? subs.Count : 0;

    public void Publish(int userPk, RealtimeEvent e)
    {
        if (!_subscribers.TryGetValue(userPk, out var subs))
            return;
        var line = SyncJson.Serialize(new JsonObject
        {
            ["Id"] = e.Id,
            ["RequestId"] = e.RequestId,
            ["Operation"] = e.Operation,
            ["Type"] = e.Type,
            ["Payload"] = e.Payload?.DeepClone() ?? new JsonObject(),
        });
        foreach (var channel in subs.Values)
            channel.Writer.TryWrite(line);
    }

    public sealed class Subscription(ChannelReader<string> reader, Action dispose) : IDisposable
    {
        public ChannelReader<string> Reader { get; } = reader;
        public void Dispose() => dispose();
    }
}

public sealed record RealtimeEvent(string Id, string? RequestId, string Operation, string Type, JsonObject? Payload);
