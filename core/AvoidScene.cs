using System.Numerics;
using static FlightLab.Exploration;

namespace FlightLab;

internal enum ViewMode { Blind, Image, Full }
internal sealed record AvoidLayout(string Name, float Right, float Forward, float Drift, float Speed, float Radius)
{
    public const int Steps = 12 * 120;
    public static readonly AvoidLayout[] All =
    [
        new("Empty", 0, 0, 0, 0, 0),
        new("Post", 9, 650, 0, 0, 14),
        new("Offset", 46, 760, 0, 0, 16),
        new("Opposite", 8, 930, 0, -55, 8),
        new("Crossing", -210, 600, 35, 0, 8)
    ];

    public VisualObstacle? Place(int heading)
    {
        if (Radius == 0) return null;
        var start = Start(heading);
        Vector3 Offset(float x, float z) => start.Right * (Math.Sign(heading) * x) + start.Nose * z;
        return new(Name, start.Pos + Offset(Right, Forward), Offset(Drift, Speed), Radius);
    }
}

internal sealed record OpenState(int Tick, Vector3 Position, Vector3 Velocity, Quaternion Attitude,
    Vector3 BodyRate, float Throttle, float Power, Controls Applied, OpenEnd? End)
{
    public static OpenState Snapshot(int tick, Flight f, OpenEnd? end) =>
        new(tick, f.Pos, f.Vel, f.Att, f.Omega, f.Throttle, f.Power, f.Input, end);
}

internal sealed record AvoidFrame(OpenState Aircraft, Vector3? Centre, CoastGap? Gap);
internal sealed record AvoidDecision(OpenRequest Request, Exposure Captured, VisualReading? Delivered,
    double[] Signal, int[] Pulses, LandmarkBrain.Response? Brain, Steering Lateral, Controls Raw, Controls Applied);

// The viewer gets the pixels behind the delivered reading, never the
// current capture still in the delay line.
internal sealed record AvoidInput(OpenRequest Request, Exposure Captured, Exposure? Pixels,
    VisualReading? Delivered, double[] Signal, int[] Pulses)
{
    public static AvoidInput Capture(OpenRequest request, Flight plane, VisualObstacle? obstacle,
        ViewMode view, DelayedVision camera, VisualVariant variant = VisualVariant.Original)
    {
        var tick = request.Tick;
        var image = VisualSensor.Capture(tick, plane.Pos, plane.Att, obstacle?.At(tick),
            obstacle?.Radius ?? 0, view == ViewMode.Blind);
        var delivered = camera.Push(image);
        var signal = VisualAvoidance.Encode(request.Sense, delivered, view == ViewMode.Full, variant);
        return new(request, image, camera.DeliveredImage, delivered, signal, LandmarkControl.Stimulus(signal));
    }

    public AvoidDecision Decide(Steering lateral, LandmarkBrain.Response? brain)
    {
        var (raw, applied) = LandmarkControl.Combine(Request.Sense, lateral);
        return new(Request, Captured, Delivered, Signal, Pulses, brain, lateral, raw, applied);
    }
}
