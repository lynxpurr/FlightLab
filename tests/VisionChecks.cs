using FlightLab;
using System.Numerics;
using static FlightLab.VisualSensor;

static class VisionChecks
{
    public static int Run()
    {
        int passed = 0;
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidDataException("AF-03 failed: " + name);
            Console.WriteLine("PASS AF-03 " + name);
            passed++;
        }
        void Reject(string name, Action invalid)
        {
            try { invalid(); }
            catch (InvalidDataException) { Check(name, true); return; }
            throw new InvalidDataException("Accepted " + name);
        }
        static Exposure Frame(int tick, float x = 0, float y = 0, float depth = Focal, bool mask = false)
            => Capture(tick, Vector3.Zero, Quaternion.Identity, new(x, y, -depth), 2, mask);
        var start = Frame(0);
        var still = Read(Frame(6), start);
        Check("stationary stereo disparity and zero flow", still.Left is { X: 49, Y: 32, Flow: { X: 0, Y: 0 } } &&
            still.Right is { X: 47, Y: 32, Flow: { X: 0, Y: 0 }, AreaChange: 0 });
        var shifted = Frame(6, 3, -2);
        var view = Read(shifted, start);
        Check("known translation from rendered pixels in both eyes",
            view.Left?.Flow == new PixelShift(3, 2) && view.Right?.Flow == new PixelShift(3, 2));
        var reflected = Frame(6, -3, -2);
        var mirror = Read(reflected, start);
        Check("horizontal reflection exchanges eyes and reverses horizontal motion",
            mirror.Right?.Flow == new PixelShift(-3, 2) && mirror.Left?.Flow == new PixelShift(-3, 2) &&
            Enumerable.Range(0, Width).All(x => Enumerable.Range(0, Height).All(y =>
                reflected.Right!.Pixel(Width - 1 - x, y) == shifted.Left!.Pixel(x, y))));
        var hidden = Frame(6, mask: true);
        Check("occlusion clears the track and reappearance has no stale motion",
            Read(hidden, start) is { Left: null, Right: null } &&
            Read(Frame(12), hidden).Left is { Flow: null, AreaChange: null });
        Check("objects behind the camera and outside both eyes leave no trace",
            Frame(0, depth: -1) == Frame(0, 100) && Frame(0, 100) == Frame(0, mask: true));
        Check("monocular edge keeps the missing eye null", Read(Frame(0, 50), null) is { Left: null, Right: not null });
        Check("apparent area increases during approach", Read(Frame(6, depth: 24), start).Left?.AreaChange > 0);
        Check("no displacement inferred from a flat image or lost patch",
            Read(Frame(6, depth: 2), Frame(0, depth: 2)).Left?.Flow == null &&
            Read(Frame(6, 21), start).Left is { Flow: null });
        var solid = Frame(0, depth: 2).Left!;
        var point = new EyeImage(48, 32, 1, 1, [255]);
        Check("separate flat templates, lost patches and search outside the raster",
            Match(solid, solid, 48, 32).Status == MatchStatus.Flat &&
            Match(point, point with { X = 70 }, 48, 32).Status == MatchStatus.ExcessCost &&
            Match(point, point, 7, 32).Status == MatchStatus.Outside);
        var repeated = new EyeImage(43, 32, 11, 1, [255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255]);
        Check("two exact matches are ambiguous, a unique stationary match is measured",
            Match(point, repeated, 48, 32) == (null, MatchStatus.Ambiguous) &&
            Match(point, point, 48, 32) == (new PixelShift(0, 0), MatchStatus.Measured));
        var sensor = new DelayedVision();
        Check("first exposure not delivered early", sensor.Push(start) == null);
        Reject("skipped exposure", () => sensor.Push(Frame(12)));
        Check("exact one-window delay after rejected update", sensor.Push(shifted) == Read(start, null));
        Reject("duplicate exposure", () => sensor.Push(shifted));
        Check("hidden next frame cannot change an earlier reading", sensor.Push(Frame(12, mask: true)) == view);
        Check("new session cannot see the old image", new DelayedVision().Push(start) == null);
        Reject("nonconsecutive optical flow", () => Read(Frame(12), start));
        return passed;
    }
}
