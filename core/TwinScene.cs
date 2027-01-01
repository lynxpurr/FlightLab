using System.Numerics;

namespace FlightLab;

// A and B perceive only the other aircraft's AF-02 marker, with no station,
// range, action, worker identity or communications channel in their input.
internal sealed record TwinScene(bool SeeA, bool SeeB, bool Swap) : IPairScene
{
    public const int Steps = 420;
    public const int Offset = 370, Stagger = 50, Heading = 40;
    public Flight Start(Seat seat)
    {
        bool left = (seat == Seat.A) != Swap;
        var f = Flight.Level();
        f.Pos.X = left ? -Offset : Offset;
        f.Pos.Z = left ? 0 : -Stagger;
        f.Att = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, (left ? -Heading : Heading) * Flight.Rad));
        f.Vel = 100 * f.Nose;
        return f;
    }

    public PairSense Observe(Seat seat, PairPose self, PairPose other)
    {
        var marker = (seat == Seat.A ? SeeA : SeeB)
            ? LandmarkScene.Project(self.Position, self.Attitude, other.Position) : default;
        return new(self.Local, new(marker.Visible, marker.Azimuth, marker.Elevation, 0), PairSignal.None);
    }
}
