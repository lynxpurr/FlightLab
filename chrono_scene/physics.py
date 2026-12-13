"""Chrono-powered coastal flight. SI units, X right, Y up, Z forward."""

from math import asin, atan2, cos, degrees, sin
import pychrono as ch

V = ch.ChVector3d
MASS, G, AREA = 1500.0, 9.81, 18.0
INERTIA = (3900.0, 5200.0, 2100.0)
GEAR = ((-1.38, -1.4, -0.72), (1.38, -1.4, -0.72), (0.0, -1.4, 2.88))
RUNWAYS = ((0, -100, 1120), (220, 3280, 4650))
DT = 1 / 240


def clamp(n, low, high):
    return max(low, min(n, high))


def route(z):
    # Smoothly change track between parallel runways. Derivative gives heading feedforward.
    u = clamp((z - 640) / 1660, 0, 1)
    return 220 * u * u * (3 - 2 * u), 1320 * u * (1 - u) / 1660


class Scene:
    def __init__(self):
        self.system = ch.ChSystemNSC()
        self.system.SetGravitationalAcceleration(V(0, -G, 0))
        self.plane = ch.ChBody()
        self.plane.SetMass(MASS)
        self.plane.SetInertiaXX(V(*INERTIA))
        self.system.AddBody(self.plane)
        self.acc = self.plane.AddAccumulator()
        self.reset()

    def reset(self):
        self.system.SetChTime(0.0)
        self.plane.SetPos(V(0, 1.3632, 0))
        self.plane.SetRot(ch.QuatFromAngleX(0))
        self.plane.SetPosDt(V(0, 0, 0))
        self.plane.SetAngVelLocal(V(0, 0, 0))
        self.plane.EmptyAccumulator(self.acc)
        self.t = self.lift = self.drag = self.thrust = self.sink = 0.0
        self.top = self.max_bank = self.touch_z = self.hold = 0.0
        self.contacts = 3
        self.airborne = self.braking = self.complete = False
        self.failure = ""
        self.phase = "roll"
        self.read()

    def read(self):
        b = self.plane
        self.p, self.v, self.q = b.GetPos(), b.GetPosDt(), b.GetRot()
        self.nose, self.up = self.q.Rotate(V(0, 0, 1)), self.q.Rotate(V(0, 1, 0))
        self.local = self.q.RotateBack(self.v)
        self.pitch = asin(clamp(self.nose.y, -1, 1))
        self.yaw = atan2(self.nose.x, self.nose.z)
        self.bank = atan2(-self.q.Rotate(V(1, 0, 0)).y, self.up.y)
        self.speed = self.v.Length()
        self.alpha = atan2(-self.local.y, self.local.z) if self.speed > 3 else 0.0
        self.height = self.p.y - 1.3632

    def gear_loads(self):
        b = self.plane
        self.contacts = 0
        for i, point in enumerate(GEAR):
            arm = V(*point)
            pos = b.TransformPointLocalToParent(arm)
            if pos.y >= 0:
                continue
            if not any(
                abs(pos.x - x) < 24 and start < pos.z < end for x, start, end in RUNWAYS
            ):
                self.failure = "off runway"
                return
            self.contacts += 1
            vel = b.PointSpeedLocalToParent(arm)
            # Main wheels take 40% of static load each, nose wheel 20%.
            weight = 1 if i < 2 else 0.5
            normal = max(0, -160000 * pos.y - 14500 * vel.y) * weight
            mu = 0.37 if self.braking else 0.016
            fx = -normal * 0.45 * clamp(vel.x / 2, -1, 1)
            fz = -normal * mu * clamp(vel.z / 0.55, -1, 1)
            b.AccumulateForce(self.acc, V(fx, normal, fz), pos, False)

    def guidance(self, dynamic):
        z, h = self.p.z, self.height
        target, slope = route(z)
        desired_yaw = atan2(slope, 1) + clamp((target - self.p.x) * 0.006, -0.24, 0.24)
        turn = clamp((desired_yaw - self.yaw) * 1.1, -0.16, 0.16)
        bank = clamp(atan2(turn * self.speed, G), -0.49, 0.49)
        if self.braking:
            self.phase = "stop" if self.speed < 0.2 else "brake"
            return 0.0, 0.0, 0.0, 0.0
        if not self.airborne and self.speed < 43:
            self.phase = "roll"
            return 0.0, 0.0, 0.0, 9300.0
        if z < 2160:
            self.phase = "climb" if h < 89 else "coast"
            vertical = clamp((96 - h) * 0.39, -4, 7)
            speed = 57
        else:
            self.phase = "approach"
            vertical = clamp(
                -0.064 * self.v.z + (0.064 * (3660 - z) - h) * 0.36, -6, -1.7
            )
            speed = 48
            if h < 5:
                self.phase = "flare"
                vertical = -1.05
        trim = clamp(
            (MASS * G / (max(8000, dynamic) * cos(bank)) - 0.27) / 4.8, -0.03, 0.16
        )
        pitch = (
            trim + atan2(vertical, max(40, self.speed)) + 0.009 * (vertical - self.v.y)
        )
        if not self.airborne:
            pitch = 0.16
        thrust = self.drag + MASS * (
            G * vertical / max(40, self.speed) + 0.65 * (speed - self.speed)
        )
        return clamp(pitch, -0.07, 0.24), bank, turn, clamp(thrust, 0, 9300)

    def step(self, dt=DT):
        if self.complete or self.failure:
            return
        b = self.plane
        b.EmptyAccumulator(self.acc)
        self.gear_loads()
        if self.airborne and self.contacts and not self.braking:
            self.braking = True
            self.sink, self.touch_z = -self.v.y, self.p.z
            if self.sink > 5:
                self.failure = "hard landing"
        qS = 0.5 * 1.225 * AREA * self.speed**2
        cl = clamp(0.27 + 4.8 * self.alpha, -1.1, 1.48)
        if abs(self.alpha) > 0.26:
            cl *= max(0.25, 1 - 2.4 * (abs(self.alpha) - 0.26))
        self.lift = qS * cl
        self.drag = qS * (0.044 + 0.065 * cl**2 + 0.4 * sin(self.alpha) ** 2)
        pitch, bank, turn, self.thrust = self.guidance(qS)
        # Wind axes in the body frame. All aerodynamic loads act at the centre of mass.
        along = self.local * (1 / max(0.01, self.speed))
        lift_dir = V(0, along.z, -along.y)
        force = (
            lift_dir * self.lift
            - along * self.drag
            + V(-MASS * 1.7 * self.local.x, 0, self.thrust)
        )
        b.AccumulateForce(self.acc, force, V(0, 0, 0), True)
        w = b.GetAngVelLocal()
        # Virtual control moments, bounded angular accelerations. Never overwrite pose in flight.
        tx = clamp(19 * (self.pitch - pitch) - 7 * w.x, -4, 4)
        ty = clamp(5 * (turn * cos(self.bank) - w.y), -2, 2)
        tz = clamp(12 * (self.bank - bank) - 6 * w.z, -3, 3)
        b.AccumulateTorque(
            self.acc, V(tx * INERTIA[0], ty * INERTIA[1], tz * INERTIA[2]), True
        )
        self.system.DoStepDynamics(dt)
        self.t += dt
        self.read()
        self.top = max(self.top, self.height)
        self.max_bank = max(self.max_bank, abs(degrees(self.bank)))
        if not self.contacts and self.height > 1:
            self.airborne = True
        if self.braking and self.contacts == 3 and self.speed < 0.1:
            self.hold += dt
            self.complete = self.hold > 0.6
        else:
            self.hold = 0
        if self.t > 105 or self.height < -1:
            self.failure = "outside flight envelope"

    def values(self):
        return (
            self.t,
            self.phase,
            self.p.x,
            self.height,
            self.p.z,
            self.speed,
            self.v.y,
            degrees(self.pitch),
            degrees(self.bank),
            degrees(self.alpha),
            self.lift,
            self.drag,
            self.thrust,
            self.contacts,
        )
