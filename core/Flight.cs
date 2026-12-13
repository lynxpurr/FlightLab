using System.Numerics;
using static System.MathF;
using V = System.Numerics.Vector3;

namespace FlightLab;

public enum Lesson { Runway, Approach, Deck, Cobra }
public record struct Controls(float Pitch, float Roll, float Yaw, float Thrust, bool Brake);
public readonly record struct Surface(V Center, V Velocity, float Pitch, float Rate)
{
    public V Normal => new(0, Cos(Pitch), Sin(Pitch));
    public V At(V point) => Velocity + V.Cross(new V(Rate, 0, 0), point - Center);
    public float Height(float z) => Center.Y - Tan(Pitch) * (z - Center.Z);
    public static Surface Deck(float time) => new(new(2300, 15 + 0.65f * Sin(time), -12 * time),
        new(0, 0.65f * Cos(time), -12), 0.006f * Sin(time * .7f), .0042f * Cos(time * .7f));
}

// SI units. The local nose points along -Z and positive pitch rotates around +X.
public sealed class Flight
{
    public const float Rad = PI / 180, StepTime = 1f / 120, Wheel = 1.6f;
    // Wheel contact offsets and landing rectangles shared by Godot and PyChrono.
    public const float MainX = 1.33f, MainZ = 1, NoseZ = -4.35f, WheelRadius = .31f;
    public const float StripZ = -200, StripWidth = 60, StripLength = 2700, DeckWidth = 40, DeckLength = 296;
    public V Pos, Vel, Wind;
    public WindRun? Weather { get; internal set; }
    public float GroundSpeed => new Vector2(Vel.X, Vel.Z).Length();
    public Quaternion Att = Quaternion.Identity;
    public V Nose => V.Transform(-V.UnitZ, Att);
    public V Up => V.Transform(V.UnitY, Att);
    public V Right => V.Transform(V.UnitX, Att);
    public V Air => Vel - Wind;
    public float Speed => Air.Length();
    public float Bank => Atan2(-Right.Y, Up.Y);
    public float Pitch => Asin(Math.Clamp(Nose.Y, -1, 1));
    public float Alpha => Speed < 1 ? 0 : Atan2(-V.Dot(Air, Up), V.Dot(Air, Nose));
    public float Throttle, Power, Time, Peak, Sink, ContactZ, PitchRate, RollRate, YawRate;
    public bool Gear = true, Hook, Captured, Ground, Airborne, Landed, Takeoff, Missed, GoAround;
    public string Failure = "";
    public Lesson Mode;
    public Pilot Auto;
    public Pilot Suspended;
    public bool HookFault;
    public Solver Engine;
    public Flight? Reference;
    public Controls Input;
    public V Omega, Travel;
    // Immutable double-precision worker state, including pending loads for replay.
    internal ReadOnlyMemory<double> ChronoState;
    public float WheelSink;
    public int Contacts => (Travel.X > 0 ? 1 : 0) + (Travel.Y > 0 ? 1 : 0) + (Travel.Z > 0 ? 1 : 0);
    public float Clearance => Pos.Y - Wheel - (OverDeck ? Ship.Height(Pos.Z) : 0);
    public float ApproachHeight => Pos.Y - Wheel - (Mode == Lesson.Deck ? Ship.Center.Y : 0);
    public Surface Ship => Surface.Deck(Time);
    public bool OverDeck => Abs(Pos.X - Ship.Center.X) < DeckWidth / 2 && Abs(Pos.Z - Ship.Center.Z) < DeckLength / 2;
    public bool OnLand => Pos.X < 490;
    public bool Runway => Abs(Pos.X) < StripWidth / 2 && Abs(Pos.Z - StripZ) < StripLength / 2;
    public bool End => Failure != "" || Landed;
    internal bool PastTraffic => Weather?.Profile.Traffic?.Passed(Weather.Tick, Pos.Z) ?? true;
    public bool WindFinished => Weather != null && (End || Auto.Done ||
        (GoAround && !Ground && ApproachHeight > 45 && Vel.Y > 0 && PastTraffic));
    public string WindOutcome => !WindFinished ? "飞行中" :
        Failure != "" || Auto.Phase == Leg.Failed ? "进近未完成" :
        Weather?.Traffic?.FirstLoss != null ? "间隔不足" :
        Landed ? "着陆停稳" : GoAround ? "复飞完成" : "进近未完成";
    public float RelativeSpeed => (Vel - (OverDeck ? Ship.At(Pos) : V.Zero)).Length();
    public const float LandingAimZ = 800;
    public int Score => (int)Math.Clamp(100 - Abs(Sink - 1.4f) * 7 - Abs(ContactZ - (Mode == Lesson.Deck ? 80 : LandingAimZ)) * .045f
        - Abs(Pos.X - (Mode == Lesson.Deck ? 2300 : 0)) * 1.2f, 0, 100);
    float stable, stop, stick, lateral, rudder, climbTime;
    public static Flight Level() => new Flight(Lesson.Cobra) { Mode = Lesson.Runway, Auto = default };
    public Flight(Lesson mode)
    {
        Mode = mode;
        switch (mode)
        {
            case Lesson.Runway: Pos = new(0, Wheel, 1050); Ground = true; break;
            case Lesson.Approach:
            case Lesson.Deck:
                bool deck = mode == Lesson.Deck;
                Pos = deck ? new(2300, Wheel + 15 + 55, 1080) : new(0, Wheel + 59, 2100);
                Vel = new(0, -3.3f, -72);
                Att = Quaternion.CreateFromAxisAngle(V.UnitX, .009f);
                Hook = deck; Airborne = true;
                Power = Throttle = .055f;
                break;
            case Lesson.Cobra:
                Pos = new(0, 600, 0); Vel = new(0, 0, -100);
                Power = Throttle = .0040875f * 10000 * (.033f + .08f * .24f * .24f) / 12;
                Gear = false; Airborne = true; Auto = Pilot.Engage(this); break;
        }
    }

    public Flight Copy()
    {
        var snapshot = (Flight)MemberwiseClone();
        snapshot.Reference = Reference?.Copy();
        return snapshot;
    }
    static float Approach(float a, float b, float step) => a + Math.Clamp(b - a, -step, step);
    internal void PrepareWind(float dt)
    {
        if (Weather == null) return;
        if (dt != StepTime) throw new InvalidOperationException("Wind profiles require 120 Hz");
        Wind = Weather.Profile.At(Weather.Tick + 1);
    }
    public void Advance(Controls input, float dt = StepTime)
    {
        if (End) return;
        if (Engine != Solver.Native) throw new InvalidOperationException("Use the bound solver");
        PrepareWind(dt);
        bool guided = Auto.Active;
        if (guided) input = Auto.Guide(this, dt);
        var start = Pos;
        Integrate(input, dt, guided, null);
        FinishStep(start, null, guided, dt);
    }
    internal void FinishStep(V start, V? referenceStart, bool guided, float dt)
    {
        if (Weather != null)
        {
            Weather = Weather.Commit(this, start, referenceStart);
            if (Weather.Traffic?.ContactTick != null) Failure = "接触通勤机";
        }
        if (guided) Auto.Evaluate(this, dt);
    }
    internal void Integrate(Controls input, float dt, bool guided, ChronoPipe? chrono)
    {
        Input = input;
        var before = Pos;
        var oldDeck = Ship;
        Time += dt;
        bool demo = Mode == Lesson.Cobra;
        Throttle = Math.Clamp(Throttle + input.Thrust * dt * .42f, 0, 1);
        Power = Approach(Power, Throttle, dt * .72f);
        stick = Approach(stick, input.Pitch, dt * 4);
        lateral = Approach(lateral, input.Roll, dt * 4);
        rudder = Approach(rudder, input.Yaw, dt * 4);
        float speed = Speed, alpha = Alpha, q = .0040875f * speed * speed;
        float gamma = Atan2(Air.Y, Sqrt(Air.X * Air.X + Air.Z * Air.Z));
        float trim = Math.Clamp((9.81f / Max(q, 1) - .24f) / 4, -.04f, .19f);
        float desired = trim + Math.Clamp(gamma, -.33f, .33f) + stick * .17f;
        // Assisted approach holds a shallow descent until the player flares.
        if (Gear && Airborne && !Ground && Throttle < .25f)
            desired = trim - .046f + stick * .13f;
        if (Ground) desired = Captured ? 0 : Max(0, stick) * Math.Clamp((speed - 43) / 20, 0, 1) * .17f;
        if (demo && guided) desired = input.Pitch * 1.84f;
        float torque = demo ? 23 : 12;
        PitchRate += dt * (torque * (desired - Pitch) - (demo ? 7.5f : 6) * PitchRate);
        if (demo && Nose.Z > 0) PitchRate += dt * torque * (2 * Pitch - PI);
        RollRate += dt * (Ground ? -10 * RollRate : 7 * (lateral * 1.55f - RollRate) - Bank * 1.4f);
        YawRate = Approach(YawRate, Ground ? rudder * .34f * Min(speed / 8, 1) :
            (rudder * .28f + 9.81f * Tan(Math.Clamp(Bank, -1.25f, 1.25f)) / Max(speed, 30)), dt * 1.4f);
        // At vertical pitch the Euler bank discontinuity must not drive the lateral controller.
        if (demo && (guided || Nose.Z > 0)) RollRate = YawRate = 0;
        var rate = new V(PitchRate, 0, -RollRate) + V.Transform(-V.UnitY * YawRate, Quaternion.Conjugate(Att));
        if (chrono == null)
        {
            Omega = rate;
            Att = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(V.UnitY, -YawRate * dt) * Att *
                Quaternion.CreateFromYawPitchRoll(0, PitchRate * dt, -RollRate * dt));
        }
        alpha = Alpha;
        Peak = Max(Peak, Abs(alpha));
        var dir = speed > 0.01f ? Air / speed : Nose;
        float cl = .24f + 4 * alpha;
        if (Abs(alpha) > .26f)
        {
            float edge = .24f + 4 * CopySign(.26f, alpha);
            cl = float.Lerp(edge, .72f * Sin(2 * alpha), Math.Clamp((Abs(alpha) - .26f) / .32f, 0, 1));
        }
        float cd = .033f + .08f * cl * cl + (Gear ? .014f : 0) + 1.1f * Pow(Sin(alpha), 2);
        var lift = V.Cross(Right, dir);
        var forcePerMass = 12 * Power * Nose + q * (cl * lift - cd * dir) - Right * V.Dot(Air, Right) * 1.1f;
        if (chrono == null)
        {
            Vel += (forcePerMass - 9.81f * V.UnitY) * dt;
            Pos += Vel * dt;
        }
        else chrono.Advance(this, dt, forcePerMass, rate, oldDeck, input.Brake);
        bool deck = OverDeck;
        var surface = deck ? Ship : new Surface();
        float floor = surface.Height(Pos.Z) + Wheel;
        bool contact = chrono != null ? Contacts > 0 : Pos.Y <= floor && (deck || OnLand);
        if (chrono != null && (deck || OnLand) && Pos.Y <= floor)
        {
            if (!Gear) Failure = "机体触地 · 检查起落架及姿态";
            else if (!deck && !Runway) Failure = "偏出跑道";
        }
        if (!deck && !OnLand && Pos.Y < Wheel) Failure = "落入海面";
        if (deck && oldDeck.Center.Z + 148 < before.Z && Pos.Y < floor - 1.5f) Failure = "低于甲板边缘";
        if (contact)
        {
            var baseVelocity = surface.At(Pos);
            var relative = Vel - baseVelocity;
            float sink = chrono == null ? -V.Dot(relative, surface.Normal) : WheelSink;
            if (!Gear || Abs(Bank) > .32f || Abs(Pitch) > .39f) Failure = "机体触地 · 检查起落架及姿态";
            else if (!deck && !Runway) Failure = "偏出跑道";
            else if (sink > 6.5f) Failure = "接地下沉过快";
            if (Airborne && !Ground) { Sink = sink; ContactZ = Pos.Z - surface.Center.Z; }
            if (deck && Hook && !Captured && Abs(Pos.X - surface.Center.X) < 15)
            {
                float from = before.Z - oldDeck.Center.Z + 5, to = Pos.Z - surface.Center.Z + 5;
                for (int cable = 38; cable <= 98; cable += 20)
                    if (from >= cable && to <= cable) Captured = true;
            }
            if (chrono == null)
            {
                Pos.Y = floor;
                relative += sink * surface.Normal;
                var along = V.Normalize(V.Cross(surface.Normal, Right));
                float forward = V.Dot(relative, along);
                float decel = Captured ? 22 : input.Brake ? 9.5f : .3f;
                Vel = baseVelocity + along * Approach(forward, 0, dt * decel);
            }
            if (Airborne && RelativeSpeed < .6f && (!deck || Captured)) stop += dt;
            else stop = 0;
            if (stop > .7f && Failure == "") Landed = true;
        }
        else
        {
            stop = 0;
            if (Clearance > 2) Airborne = true;
        }
        if (Mode == Lesson.Deck && Pos.Z - Ship.Center.Z < -148 && !Captured) Missed = true;
        if ((Mode == Lesson.Approach || Mode == Lesson.Deck || Auto.Phase == Leg.Escape) && !contact && Vel.Y > 1 && Throttle > .5f)
            climbTime += dt;
        else climbTime = 0;
        if (climbTime > 2 && ApproachHeight > 25) GoAround = true;
        Ground = contact;
        if (Mode == Lesson.Runway && Airborne && Clearance > 40 && !Gear && Vel.Y > 0) stable += dt;
        else stable = 0;
        if (stable >= 3) Takeoff = true;
    }
}
