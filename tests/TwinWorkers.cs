using FlightLab;
using static FlightLab.Exploration;
using static ExplorationBatch;

static partial class TwinBatch
{
    // Only the processes created by this batch are counted and stopped.
    internal sealed class Workers(string root, Baseline model) : IDisposable
    {
        readonly List<LandmarkBrain> owned = new();
        public int Started { get; private set; }
        public int Launchers { get; private set; }
        public int Closed { get; private set; }
        public int Stopped { get; private set; }
        public int Alive => owned.Count(w => !w.Exited);

        public LandmarkBrain Start(bool stall = false)
        {
            var w = new LandmarkBrain(root, twin: true, stallTest: stall);
            Started++;
            if (w.HasLauncher) Launchers++;
            owned.Add(w);
            if (w.Profile != model.Network || owned.Select(x => x.Worker.Id).Distinct().Count() != owned.Count)
                throw new InvalidDataException("MA-03 network identity or process isolation");
            return w;
        }

        public void Finish(bool force)
        {
            foreach (var w in owned)
            {
                if (force) { w.Stop(); Stopped++; }
                else { w.Close(); Closed++; }
            }
            if (Alive != 0) throw new IOException("Live MA-03 worker after shutdown");
            Dispose();
        }

        public void Dispose()
        {
            List<Exception>? errors = null;
            foreach (var w in owned)
            {
                try { w.Dispose(); }
                catch (Exception error) { (errors ??= new()).Add(error); }
            }
            owned.Clear();
            if (errors != null) throw new AggregateException(errors);
        }

        public void Fault(bool takeover)
        {
            var left = Start();
            var right = Start(stall: true);
            using var clock = new PairClock(root, PairSteps, scene: Scene(Trial.Both));
            left.Reset(clock.Session(Seat.A).ToString("N"));
            right.Reset(clock.Session(Seat.B).ToString("N"));
            (PairRequest Request, Task<Answer> Task, Pending Input) Send(Seat seat, LandmarkBrain brain)
            {
                var req = clock.Request(seat)!.Value;
                var view = EncounterScene.View(req.Sense);
                var signal = LandmarkControl.Encode(req.Sense.Own, view);
                var p = new Pending(new(req.Session, req.Window, req.Tick, req.Sense.Own), view, signal,
                    LandmarkControl.Stimulus(signal), null);
                return (req, Ask(p, brain, true), p);
            }
            void Receive((PairRequest Request, Task<Answer> Task, Pending Input) item)
            {
                var sample = Decode(item.Input, item.Task.GetAwaiter().GetResult(), model);
                if (!clock.Reply(item.Request.Seat, item.Request, new(sample.Applied, PairSignal.None)))
                    throw new InvalidDataException("MA-03 diagnostic rejected a valid response");
            }
            var first = Send(Seat.A, left);
            var second = Send(Seat.B, right);
            Receive(first);
            Receive(second);
            for (int i = 0; i < WindowSteps; i++)
                if (!clock.TryStep()) throw new InvalidDataException("MA-03 diagnostic did not commit");
            var before = clock.Frame;
            first = Send(Seat.A, left);
            second = Send(Seat.B, right);
            Receive(first);
            if (clock.TryStep()) throw new InvalidDataException("MA-03 advanced with a missing worker");
            clock.Paused = takeover;
            // The diagnostic shim has already advanced the network. It holds the
            // second reply in the child, not in the scheduler's response cache.
            try
            {
                second.Task.WaitAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
                throw new InvalidDataException("MA-03 stall was not injected");
            }
            catch (TimeoutException)
            {
                if (takeover) clock.Interrupt(OpenEnd.Takeover);
                else clock.Timeout(second.Request);
            }
            clock.Paused = false;
            if (clock.Tick != WindowSteps || clock.Frame != before || clock.TryStep() ||
                clock.End != (takeover ? OpenEnd.Takeover : OpenEnd.Fault) ||
                clock.Reply(Seat.B, second.Request, default) || clock.Request(Seat.A) != null)
                throw new InvalidDataException("MA-03 failed to freeze both aircraft");
            Finish(force: true);
            try { second.Task.GetAwaiter().GetResult(); throw new InvalidDataException("Late reply accepted"); }
            catch (IOException) { }
            if (!right.ErrorOutput.Contains("MA03_STALLED", StringComparison.Ordinal))
                throw new InvalidDataException("MA-03 stall evidence missing");
            Console.WriteLine($"PASS MA-03 {(takeover ? "paused takeover" : "worker timeout")} at tick {before.Tick}, 0 workers");
        }
    }
}
