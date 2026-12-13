"""FlightLab physics worker. Binary stdin/stdout only. Godot frame: +Y up, -Z forward."""

import math
import struct
import sys
import pychrono as ch

V = ch.ChVector3d
MASS = 6400.0
INERTIA = (89000.0, 113000.0, 42000.0)
REQUEST = struct.Struct("<16d")
LOADS = struct.Struct("<6d")
REPLY = struct.Struct("<24d")
# Same wheel centres as the scene, radius 0.31 m. Static load fractions
# balance the pitching moment with a nose wheel 4.35 m ahead of the CG.
GEOMETRY = struct.Struct("<9d")


def xyz(v):
    return v.x, v.y, v.z


def clamp(x, limit):
    return min(limit, max(-limit, x))


class World:
    def __init__(self, geometry):
        (
            x,
            z,
            nose,
            h,
            center,
            self.width,
            self.length,
            self.deck_width,
            self.deck_length,
        ) = geometry
        rear = -nose / (2 * (z - nose))
        self.wheels = [
            (V(-x, -h, z), rear),
            (V(x, -h, z), rear),
            (V(0, -h, nose), 1 - 2 * rear),
        ]
        self.system = ch.ChSystemNSC()
        self.system.SetGravitationalAcceleration(V(0, -9.81, 0))
        self.jet = self.body()
        self.jet.SetMass(MASS)
        self.jet.SetInertiaXX(V(*INERTIA))
        self.loads = self.jet.AddAccumulator()
        self.pending = None
        self.runway = self.body(True)
        self.runway.SetPos(V(0, 0, center))
        self.deck = self.body(True)
        self.steps = 0

    def body(self, fixed=False):
        b = ch.ChBody()
        b.SetFixed(fixed)
        self.system.AddBody(b)
        return b

    def reset(self, a):
        b = self.jet
        b.SetPos(V(*a[1:4]))
        b.SetPosDt(V(*a[4:7]))
        b.SetRot(ch.ChQuaterniond(a[10], *a[7:10]).GetNormalized())
        b.SetAngVelLocal(V(*a[11:14]))
        self.system.SetChTime(a[14])
        self.steps = 0
        return self.reply([0.0, 0.0, 0.0], 0.0)

    def reply(self, compression, sink):
        b = self.jet
        q = b.GetRot()
        return REPLY.pack(
            *xyz(b.GetPos()),
            *xyz(b.GetPosDt()),
            q.e1,
            q.e2,
            q.e3,
            q.e0,
            *xyz(b.GetAngVelLocal()),
            *compression,
            sink,
            self.steps,
            *xyz(b.GetAccumulatedForce(self.loads)),
            *xyz(b.GetAccumulatedTorque(self.loads)),
        )

    def set_loads(self, force, torque):
        b = self.jet
        b.EmptyAccumulator(self.loads)
        b.AccumulateForce(self.loads, force, b.GetPos(), False)
        b.AccumulateTorque(self.loads, torque, True)  # accumulator torque is body-local

    def step(self, a):
        flags, dt = int(a[0]), a[1]
        if not 0 < dt <= 0.02:
            raise ValueError("invalid step")
        b = self.jet
        self.deck.SetPos(V(*a[8:11]))
        self.deck.SetRot(ch.QuatFromAngleX(a[14]))
        deck_vel = V(*a[11:14])
        deck_spin = V(a[15], 0, 0)
        # Air loads are shared with the native controller. The rate servo
        # supplies moments, including compensation for angular momentum coupling.
        b.EmptyAccumulator(self.loads)
        b.AccumulateForce(self.loads, V(*a[2:5]) * MASS, b.GetPos(), False)
        omega = b.GetAngVelLocal()
        inertia_omega = V(*(w * j for w, j in zip(xyz(omega), INERTIA)))
        gain = min(60.0, 1 / dt)
        moment = V(
            *(gain * j * (goal - w) for goal, w, j in zip(a[5:8], xyz(omega), INERTIA))
        )
        b.AccumulateTorque(self.loads, moment + omega.Cross(inertia_omega), True)
        travel = [0.0, 0.0, 0.0]
        sink = 0.0
        if flags & 1 and b.GetPos().y < max(0.0, a[9]) + 8:
            for i, (point, share) in enumerate(self.wheels):
                p = b.TransformPointLocalToParent(point)
                v = b.PointSpeedLocalToParent(point)
                offset = p - self.deck.GetPos()
                if (
                    abs(offset.x) < self.deck_width / 2
                    and abs(offset.z) < self.deck_length / 2
                ):
                    normal = self.deck.GetRot().Rotate(V(0, 1, 0))
                    depth = -offset.Dot(normal)
                    v -= deck_vel + deck_spin.Cross(offset)
                else:
                    local = self.runway.TransformPointParentToLocal(p)
                    if (
                        abs(local.x) >= self.width / 2
                        or abs(local.z) >= self.length / 2
                    ):
                        continue
                    normal = V(0, 1, 0)
                    depth = -local.y
                if depth < -1e-6:
                    continue
                depth = max(depth, 1e-7)
                travel[i] = depth
                closing = -v.Dot(normal)
                sink = max(sink, closing)
                load = share * MASS * max(0.0, 180 * depth + 23 * closing)
                right = b.GetRot().Rotate(V(1, 0, 0))
                forward = normal.Cross(right).GetNormalized()
                lateral = forward.Cross(normal)
                mu = 0.99 if flags & 2 else 0.031
                drag = clamp(v.Dot(forward) * 5.0, mu)
                side = clamp(v.Dot(lateral) * 4.0, 0.7)
                b.AccumulateForce(
                    self.loads,
                    (normal - forward * drag - lateral * side) * load,
                    p,
                    False,
                )
        if flags & 4:
            # Simplified cable tension in the tangential direction of the moving deck.
            axis = self.deck.GetRot().Rotate(V(0, 0, -1))
            rel = (
                b.GetPosDt()
                - deck_vel
                - deck_spin.Cross(b.GetPos() - self.deck.GetPos())
            )
            b.AccumulateForce(
                self.loads,
                axis * (-MASS * clamp(rel.Dot(axis) * 9.0, 22)),
                b.GetPos(),
                False,
            )
        # A fresh NSC system reads the accumulator on its first step. A running
        # system consumes the load cached at the previous update. On a branch,
        # preserve that load and queue the new one without an extra integration.
        if self.pending is not None:
            # The bindings return views into the accumulator. Copy before clearing.
            force = V(b.GetAccumulatedForce(self.loads))
            torque = V(b.GetAccumulatedTorque(self.loads))
            self.set_loads(V(*self.pending[:3]), V(*self.pending[3:]))
        self.system.DoStepDynamics(dt)
        if self.pending is not None:
            self.set_loads(force, torque)
            self.system.Update()
            self.pending = None
        self.steps += 1
        return self.reply(travel, sink)


def main():
    output = sys.stdout.buffer
    output.write(b"FLCH0003")
    output.flush()
    geometry = GEOMETRY.unpack(sys.stdin.buffer.read(GEOMETRY.size))
    world = None
    while data := sys.stdin.buffer.read(REQUEST.size):
        a = REQUEST.unpack(data)
        if not all(map(math.isfinite, a)):
            raise ValueError("nonfinite request")
        if a[0] == -1:
            # A new initial condition must not inherit a solver warm start or
            # the previous body's pending wrench. Keep Python and its DLLs hot.
            world = World(geometry)
            if a[15]:
                world.pending = LOADS.unpack(sys.stdin.buffer.read(LOADS.size))
                if not all(map(math.isfinite, world.pending)):
                    raise ValueError("nonfinite replay load")
            output.write(world.reset(a))
        elif world is None:
            raise RuntimeError("Flight must be initialized before stepping")
        else:
            output.write(world.step(a))
        output.flush()


if __name__ == "__main__":
    main()
