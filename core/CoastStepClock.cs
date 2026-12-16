using System.Diagnostics;

namespace FlightLab;

// One producer and one outstanding task. GetResult synchronizes the worker's
// timestamp with Apply. Only the game thread appends to the list.
internal sealed class CoastStepClock
{
    public readonly record struct Window(int Tick, long Dispatch, long Available, long Apply);
    public List<Window> Windows { get; } = new(880);
    long sent, ready;
    int tick;

    public void Dispatch(int k)
    {
        tick = k;
        sent = Stopwatch.GetTimestamp();
    }

    public void Available() => ready = Stopwatch.GetTimestamp();

    public void Apply(int k)
    {
        long now = Stopwatch.GetTimestamp();
        if (k != tick || k != Windows.Count * 6 || ready < sent || ready > now)
            throw new InvalidDataException("Coastal dispatch or application out of sequence");
        Windows.Add(new(k, sent, ready, now));
    }
}
