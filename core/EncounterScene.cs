namespace FlightLab;

// MA-02: mirror both the starting geometry and the seat assignment. The focal
// aircraft carries a spire marker on its companion, with no actual static beacon.
internal sealed record EncounterScene(int Heading, bool Masked) : IPairScene
{
    public const int Side = 680, Forward = 220;
    public Seat Pilot => Heading > 0 ? Seat.A : Seat.B;
    public Seat Npc => PairClock.Peer(Pilot);

    public Flight Start(Seat seat)
    {
        if (seat == Pilot) return Exploration.Start(Heading);
        var npc = Flight.Level();
        npc.Pos.X = Math.Sign(Heading) * Side;
        npc.Pos.Z = -Forward;
        return npc;
    }

    public PairSense Observe(Seat seat, PairPose self, PairPose other)
    {
        if (seat == Npc) return PairClock.Observe(self, other, PairSignal.None);
        var marker = Masked ? default : LandmarkScene.Project(self.Position, self.Attitude, other.Position);
        return new(self.Local, new(marker.Visible, marker.Azimuth, marker.Elevation, 0), PairSignal.None);
    }

    public static Panorama View(PairSense local)
    {
        var slot = local.Other;
        if (slot.Range != 0 || local.Received != PairSignal.None || !slot.Visible && slot != default)
            throw new InvalidDataException("Unexpected MA-02 sensory channel");
        return new(new(slot.Visible, slot.Azimuth, slot.Elevation), default);
    }
}
