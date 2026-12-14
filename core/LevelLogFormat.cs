using FlightLab;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

// Shared by Godot and offline replay. A state includes the actual command sent to the solver.
static partial class LevelLog
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    internal const string Header = "tick,x,y,z,vx,vy,vz,qx,qy,qz,qw,wx,wy,wz,wind_x,wind_y,wind_z,throttle,power," +
        "pitch,roll,yaw,thrust,brake,gear,hook,auto,group,ground,landed,travel_x,travel_y,travel_z,fault,height_error_m,speed_error_mps,heading_error_deg,bank_error_deg";

    internal static string State(int tick, Flight f, string group, LevelAxes e) => string.Create(CultureInfo.InvariantCulture,
        $"{tick},{f.Pos.X},{f.Pos.Y},{f.Pos.Z},{f.Vel.X},{f.Vel.Y},{f.Vel.Z},{f.Att.X},{f.Att.Y},{f.Att.Z},{f.Att.W}," +
        $"{f.Omega.X},{f.Omega.Y},{f.Omega.Z},{f.Wind.X},{f.Wind.Y},{f.Wind.Z},{f.Throttle},{f.Power}," +
        $"{f.Input.Pitch},{f.Input.Roll},{f.Input.Yaw},{f.Input.Thrust},{f.Input.Brake},{f.Gear},{f.Hook},{f.Auto.Active}," +
        $"{group},{f.Ground},{f.Landed},{f.Travel.X},{f.Travel.Y},{f.Travel.Z},{f.Failure != ""},{e.HeightM},{e.AirspeedMps},{e.HeadingDeg},{e.BankDeg}");
}
