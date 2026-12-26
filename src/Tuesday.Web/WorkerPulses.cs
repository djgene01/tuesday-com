using System.Collections.Concurrent;

namespace Tuesday.Web;

public record WorkerStatus(string Name, int IntervalSeconds, DateTimeOffset? LastPoll, string State);

// Process-local liveness only. A poll is not evidence that a tenant job succeeded.
public sealed class WorkerPulses
{
    private readonly ConcurrentDictionary<string, Pulse> workers = new();
    public Pulse Register(string name, TimeSpan interval) =>
        workers.GetOrAdd(name, _ => new Pulse(name, interval));

    public WorkerStatus[] Read(DateTimeOffset now) =>
        workers.Values.Select(x => x.Read(now)).OrderBy(x => x.Name).ToArray();

    public sealed class Pulse(string name, TimeSpan interval)
    {
        private readonly DateTimeOffset registered = DateTimeOffset.UtcNow;
        private long ticks;
        public void Tick() => Interlocked.Exchange(ref ticks, DateTimeOffset.UtcNow.UtcTicks);

        internal WorkerStatus Read(DateTimeOffset now)
        {
            var value = Interlocked.Read(ref ticks);
            DateTimeOffset? last = value == 0 ? null : new DateTimeOffset(value, TimeSpan.Zero);
            var grace = TimeSpan.FromSeconds(Math.Max(180, interval.TotalSeconds * 3));
            var state = now - (last ?? registered) > grace ? "Delayed" : last == null ? "Starting" : "Polling";
            return new(name, (int)interval.TotalSeconds, last, state);
        }
    }
}
