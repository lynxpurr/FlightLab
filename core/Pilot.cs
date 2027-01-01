using static System.MathF;

namespace FlightLab;

public enum Leg { Off, Roll, Climb, Outbound, TurnOut, Downwind, TurnIn, Final, Flare, Stop, Escape, Entry, Pull, Recover, Level, Complete, Failed }

// Value state travels with each Flight snapshot. Guidance commands only pilot inputs
// and configuration switches; integration, contact and scoring stay in Flight.
public struct Pilot
{
    public Leg Phase;
    public float TargetSpeed, TargetHeight, Offset, Elapsed, Stable;
    public Controls Command;
    public bool TurnedOut, TurnedIn;
    public string? Reason;
    public Avoidance? Avoid;
    public bool Active => Phase is not (Leg.Off or Leg.Complete or Leg.Failed);
    public bool Done => Phase is Leg.Complete or Leg.Failed;
    public string Label => Phase switch
    {
        Leg.Roll => "滑跑加速",
        Leg.Climb => "离地爬升",
        Leg.Outbound => "定高出航",
        Leg.TurnOut => "右转出航",
        Leg.Downwind => "平行返航",
        Leg.TurnIn => "转向跑道",
        Leg.Final => "跟踪下滑线",
        Leg.Flare => "拉平接地",
        Leg.Stop => "减速停稳",
        Leg.Escape => "中止着陆 · 复飞",
        Leg.Entry => "稳定进入",
        Leg.Pull => "抬头增大迎角",
        Leg.Recover => "机头回落",
        Leg.Level => "恢复平飞",
        Leg.Complete => "试飞完成",
        Leg.Failed => "试飞未完成",
        _ => "手动驾驶"
    };
    public static Pilot Engage(Flight f) => f.Suspended.Active && !f.Ground && f.Mode == Lesson.Runway
        ? f.Suspended : new()
        {
            Phase = f.Mode switch
            {
                Lesson.Cobra => f.Peak > .3f ? Leg.Recover : Leg.Entry,
                _ when f.Ground && f.Airborne => Leg.Stop,
                _ when f.Weather?.Escape?.TrafficId != null => Leg.Escape,
                Lesson.Runway => f.Ground ? Leg.Roll : f.Clearance > 60 ? Leg.Outbound : Leg.Climb,
                _ => Leg.Final
            }
        };

    public const float Radius = 700, Far = -650, Near = 3200, Height = 112;
    static float Limit(float x, float max = 1) => Math.Clamp(x, -max, max);
    static float Wrap(float x) => Atan2(Sin(x), Cos(x));
    public Controls Guide(Flight f, float dt)
    {
        Elapsed += dt;
        if (f.Mode == Lesson.Cobra) return Command = Acrobatics(f, dt);

        bool deck = f.Mode == Lesson.Deck;
        float h = f.Pos.Y - Flight.Wheel;
        float x = f.Pos.X - (deck ? f.Ship.Center.X : 0);
        float z = f.Pos.Z - (deck ? f.Ship.Center.Z : 0);
        float heading = Atan2(f.Nose.X, -f.Nose.Z);
        float course = 0, bank = 0;
        TargetSpeed = 78; TargetHeight = Height; Offset = x;
        if (Phase == Leg.Roll && !f.Ground) Phase = Leg.Climb;
        if (Phase == Leg.Climb && (f.Takeoff || h > 100)) Phase = Leg.Outbound;
        if (Phase == Leg.Outbound && z <= Far) Phase = Leg.TurnOut;
        if (Phase == Leg.TurnOut && x > Radius && z >= Far) { TurnedOut = true; Phase = Leg.Downwind; }
        if (Phase == Leg.Downwind && z >= Near) Phase = Leg.TurnIn;
        if (Phase == Leg.TurnIn && x < Radius && z <= Near) { TurnedIn = true; Phase = Leg.Final; }

        if (Phase == Leg.Roll)
        {
            return Command = new(f.Speed >= 60 ? 1 : 0, 0, Limit(-heading * 3 - x * .03f), 1, false);
        }
        if (Phase is Leg.TurnOut or Leg.TurnIn)
        {
            float dz = z - (Phase == Leg.TurnOut ? Far : Near);
            Offset = Sqrt((x - Radius) * (x - Radius) + dz * dz) - Radius;
            course = Atan2(-dz, Radius - x) + Atan(Offset / 150);
            bank = Atan(f.Speed * f.Speed / (9.81f * Radius));
        }
        else if (Phase == Leg.Downwind)
        {
            Offset = x - 2 * Radius;
            course = PI + Atan(Offset / 175);
        }
        else course = -Atan(x / 175);

        bool landing = Phase is Leg.Final or Leg.Flare or Leg.Stop;
        if (landing && !f.Ground)
        {
            f.Gear = true; f.Hook = deck && !f.HookFault;
        }
        if (landing && f.Ground) Phase = Leg.Stop;
        if (landing && !f.Captured && (
            (!f.Ground && f.Weather?.Traffic?.Conflict == true) ||
            (deck && z < 32) || (deck && !f.Hook && z < 400) ||
            (!f.Ground && z < (deck ? 340 : 1180) && Abs(x) > (deck ? 10 : 22)) ||
            (!deck && !f.Ground && z < 0)))
            Phase = Leg.Escape;
        if (Phase == Leg.Escape && f.Weather is { Traffic.Group: { } group } weather)
        {
            Avoid ??= weather.Avoid;
            if (Avoid == null && weather.Escape is { } escape)
            {
                var threat = group.Aircraft.Where(a => a.Id != escape.TrafficId && a.State.Conflict)
                    .MinBy(a => a.State.Forecast.Gap.Metres);
                if (threat != null)
                {
                    var plan = weather.Profile.Traffic!;
                    double dtToPass = threat.State.Forecast.Gap.Fraction * plan.LookaheadSeconds;
                    int at = weather.Tick + (int)Math.Round(dtToPass * WindConfig.Hz);
                    double otherX = threat.Id == plan.Id ? plan.XAt(at) :
                        plan.Turns!.Single(t => t.Spec.Id == threat.Id).At(at).X;
                    int side = f.Pos.X + f.Vel.X * dtToPass < otherX ? -1 : 1;
                    Avoid = new(weather.Tick + 1, threat.Id, side * 105);
                }
            }
            if (Avoid is { } turn) course = Atan((turn.TargetX - x) / 120);
        }
        float crosswind = f.Wind.X * Cos(course) + f.Wind.Z * Sin(course);
        if (!f.Ground) course -= Asin(Limit(crosswind / Max(40, f.Speed), .4f));
        float yaw = Wrap(course - heading);
        float roll = Limit(2.1f * (Limit(bank + 1.2f * yaw, .93f) - f.Bank) - .15f * f.RollRate);
        float rudder = Limit(1.7f * yaw);
        if (Phase == Leg.Stop)
        {
            TargetSpeed = TargetHeight = 0;
            return Command = new(0, 0, Limit(-3 * heading - .02f * x), -1, true);
        }
        if (Phase is Leg.Final or Leg.Flare)
        {
            TargetSpeed = 70;
            float slope = deck ? .055f : .046f;
            float distance = z - (deck ? 84 : 840);
            float runway = deck ? 15 : 0;
            TargetHeight = runway + Max(0, slope * distance);
            float closure = -f.Vel.Z + (deck ? f.Ship.Velocity.Z : 0);
            float vertical = -slope * closure + Limit((TargetHeight - h) * .45f, 3);
            if (!deck && h < 4.6f)
            {
                Phase = Leg.Flare;
                vertical = -1.25f;
            }
            // Convert path demand to the low-throttle approach assist's stick scale.
            float stick = (.046f + vertical / Max(40, f.Speed)) / .13f;
            float power = Math.Clamp(.08f + (TargetSpeed - f.Speed) * .032f, 0, .20f);
            return Command = new(Limit(stick), roll, rudder, Limit(5 * (power - f.Throttle)), false);
        }

        if (h > 9 && !f.Ground) f.Gear = false;
        if (Phase == Leg.Escape)
        {
            f.Hook = false;
            if (h < 42) return Command = new(.9f, roll, rudder, 1, false);
        }
        float climb = Limit((Height - h) * .34f, 12);
        float load = 1 / Max(.55f, Cos(f.Bank));
        float extraAlpha = 9.81f * (load - 1) / Max(10, .01635f * f.Speed * f.Speed);
        float pitch = Limit((climb - f.Vel.Y) * .054f + extraAlpha / .17f);
        float thrust = .091f + .013f * climb + .043f * (TargetSpeed - f.Speed) + .07f * (load - 1);
        return Command = new(pitch, roll, rudder, Limit(5 * (thrust - f.Throttle)), false);
    }

    Controls Acrobatics(Flight f, float dt)
    {
        TargetSpeed = 100; TargetHeight = 600;
        if (Phase == Leg.Entry)
        {
            Stable = Abs(f.Alpha) < .08f && Abs(f.Vel.Y) < 1 && f.Speed > 94 ? Stable + dt : 0;
            if (Stable >= 2) { Phase = Leg.Pull; Stable = 0; }
        }
        if (Phase == Leg.Pull && f.Alpha > 102 * Flight.Rad) Phase = Leg.Recover;
        if (Phase == Leg.Recover && f.Nose.Z < 0 && Abs(f.Alpha) < .16f && Abs(f.PitchRate) < .45f) Phase = Leg.Level;
        float trim = Math.Clamp((9.81f / Max(1, .0040875f * f.Speed * f.Speed) - .24f) / 4, -.04f, .19f);
        float pitch = Phase switch
        {
            Leg.Pull => 1.84f,
            Leg.Recover => .04f,
            _ => trim - Limit(f.Vel.Y / Max(f.Speed, 1), .17f) * .6f
        };
        float throttle = Phase == Leg.Level ? .56f : .128f;
        return new(pitch / 1.84f, 0, 0, Limit(4 * (throttle - f.Throttle)), false);
    }

    public void Evaluate(Flight f, float dt)
    {
        if (f.Failure != "") { Phase = Leg.Failed; Reason = f.Failure; return; }
        if (Phase == Leg.Level)
        {
            Stable = Abs(f.Alpha) < .18f && Abs(f.Vel.Y) < 1 && f.Speed > 65 ? Stable + dt : 0;
            if (Stable >= 3 && f.Peak > 90 * Flight.Rad) Phase = Leg.Complete;
        }
        if (Phase == Leg.Escape && f.GoAround && f.ApproachHeight > 45 && f.PastTraffic) { Phase = Leg.Complete; Reason = "已复飞"; }
        if (f.Landed) Phase = Leg.Complete;
        if (Active && Elapsed > (f.Mode == Lesson.Runway ? 260 : 55)) { Phase = Leg.Failed; Reason = "超出试飞时限"; }
    }
}
