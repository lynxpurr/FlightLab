"""Procedural scenery and aircraft, all attached to Chrono visual models."""

import math
import random
import pychrono as ch
from physics import V, GEAR, RUNWAYS

RX, RY, RZ = ch.QuatFromAngleX, ch.QuatFromAngleY, ch.QuatFromAngleZ
HALF = math.pi / 2


def color(rgb):
    return ch.ChColor(*(n / 255 for n in bytes.fromhex(rgb)))


class Model:
    def __init__(self, body):
        self.body = body

    def shape(self, obj, pos, rgb, rot=None):
        mat = ch.ChVisualMaterial()
        c = color(rgb)
        mat.SetAmbientColor(c)
        mat.SetDiffuseColor(c)
        mat.SetSpecularColor(color("030303"))
        mat.SetEmissiveColor(ch.ChColor(c.R * 0.32, c.G * 0.32, c.B * 0.32))
        obj.AddMaterial(mat)
        self.body.AddVisualShape(obj, ch.ChFramed(V(*pos), rot or RX(0)))

    def box(self, pos, size, rgb, rot=None):
        self.shape(ch.ChVisualShapeBox(*size), pos, rgb, rot)

    def oval(self, pos, radii, rgb):
        self.shape(ch.ChVisualShapeEllipsoid(*(2 * r for r in radii)), pos, rgb)

    def cylinder(self, pos, radius, height, rgb, rot=None):
        self.shape(ch.ChVisualShapeCylinder(radius, height), pos, rgb, rot or RX(-HALF))

    def panel(self, points, rgb, thickness=(0, 0.065, 0)):
        mesh = ch.ChTriangleMeshConnected()
        top = [V(*x) for x in points]
        bottom = [p - V(*thickness) for p in top]
        for i in range(1, len(top) - 1):
            mesh.AddTriangle(top[0], top[i], top[i + 1])
            mesh.AddTriangle(bottom[0], bottom[i + 1], bottom[i])
        for i in range(len(top)):
            mesh.AddTriangle(top[i - 1], bottom[i - 1], top[i])
            mesh.AddTriangle(bottom[i - 1], bottom[i], top[i])
        skin = ch.ChVisualShapeTriangleMesh()
        skin.SetMesh(mesh, False)
        skin.SetDoubleFaced(True)
        self.shape(skin, (0, 0, 0), rgb)


def aircraft(body):
    m = Model(body)
    ivory, blue, orange, dark = "bdcdd0", "12496d", "ff7029", "152537"
    m.oval((0, 0, 0), (0.68, 0.72, 4.95), ivory)
    m.oval((0, 0.49, 0.52), (0.54, 0.60, 1.75), blue)
    m.oval((0, 0.55, 0.55), (0.51, 0.57, 1.53), "296483")
    m.oval((0, 0.03, 4.02), (0.48, 0.51, 0.95), orange)
    m.oval((0, 0.05, -4.12), (0.33, 0.39, 0.81), blue)
    for s in (-1, 1):

        def wing(x):
            return [(s * x, 0.04, 1.42 - 0.25 * x), (s * x, 0.04, -1.42 - 0.067 * x)]

        for x1, x2, paint in [
            (0, 3.65, ivory),
            (3.65, 4.08, orange),
            (4.08, 4.26, ivory),
            (4.26, 5.72, blue),
            (5.72, 6.05, orange),
        ]:
            a, b = wing(x1)
            c, d = wing(x2)
            m.panel([a, b, d, c] if s == -1 else [a, c, d, b], paint, (0, 0.16, 0))
        m.box((s * 2.7, 0.047, -1.20), (3.3, 0.02, 0.055), "7392a1", RY(s * 0.067))
        m.oval((s * 0.55, -0.02, 0.37), (0.16, 0.14, 2.66), orange)
        m.box((s * 1.36, 0.15, -3.98), (2.57, 0.1, 1.07), blue, RY(s * 0.14))
        m.box((s * 2.60, 0.154, -4.15), (0.24, 0.12, 1.06), orange, RY(s * 0.14))
        m.oval(
            (s * 6.01, 0.044, -0.81),
            (0.10, 0.09, 0.15),
            "ff452a" if s < 0 else "50f6c5",
        )
    m.panel(
        [
            (0.07, 0.16, -4.77),
            (0.07, 2.03, -4.62),
            (0.07, 2.03, -3.91),
            (0.07, 0.16, -2.28),
        ],
        blue,
        (0.14, 0, 0),
    )
    m.box((0, 2.04, -4.26), (0.16, 0.22, 0.76), orange)
    for x, y, z in GEAR:
        m.cylinder((x, -0.58, z), 0.058, 1.15, "b1bfcb")
        m.cylinder((x, -1.12, z), 0.28, 0.23, dark, RY(HALF))
        m.cylinder((x, -1.12, z), 0.13, 0.245, "aebac4", RY(HALF))


def landscape(system):
    terrain = ch.ChBody()
    terrain.SetFixed(True)
    system.AddBody(terrain)
    m = Model(terrain)
    rand = random.Random(18)
    white = "fffae2"
    m.box((0, -4, 2300), (17000, 2, 17000), "33a1be")
    for x, a, b in RUNWAYS:
        mid = (a + b) / 2
        m.box((x - 760, -1.55, mid), (1940, 3, b - a + 380), "64834e")
        m.box((x + 220, -2.05, mid), (44, 1, b - a + 379), "dbc78a")
        m.box((x, -0.1, mid), (48, 0.2, b - a), "495463")
        m.box((x - 91, -0.04, mid), (22, 0.10, b - a - 110), "747b7f")
        for z in range(a + 80, b - 20, 38):
            m.box((x, 0.024, z), (1.1, 0.04, 17), white)
        for side in (-1, 1):
            m.box((x + side * 22, 0.028, mid), (0.52, 0.04, b - a), white)
            for z in range(a + 10, b, 42):
                m.box((x + side * 25, 0.25, z), (0.5, 0.54, 0.5), "ff913d")
            for j in range(5):
                m.box(
                    (x + side * (3 + j * 3.6), 0.025, a + 32), (1.68, 0.04, 26), white
                )
            for j in range(3):
                m.box(
                    (x + side * 10, 0.025, a + 150 + j * 120),
                    (5 if not j else 2, 0.04, 23),
                    white,
                )
        for j in range(6):
            z = a + 175 + j * 166
            m.box((x - 141, 7, z), (50, 14, 68), "c8caba")
            m.box((x - 141, 14.5, z), (54, 2, 71), "466486" if j % 2 else "ad5740")
            m.box((x - 115, 6, z), (2, 12, 52), "395367")
            m.box((x - 53, -0.01, z), (58, 0.04, 18), "737577")
        m.cylinder((x - 68, 15, a + 375), 4, 30, "c6d4ce")
        m.cylinder((x - 68, 32, a + 375), 9, 5, "234356")
        m.cylinder((x - 68, 35, a + 375), 9.6, 1.4, "f08741")
        m.cylinder((x - 68, 40, a + 375), 0.33, 10, white)
        for j in range(76):
            px = x + rand.choice([rand.uniform(42, 191), rand.uniform(-590, -190)])
            z = rand.uniform(a - 100, b + 100)
            m.shape(
                ch.ChVisualShapeCone(rand.uniform(2, 5), rand.uniform(8, 15)),
                (px, 4, z),
                rand.choice(["39795b", "356553", "497a54"]),
                RX(-HALF),
            )
    # Low islands along the coast and a red-and-white lighthouse.
    for i in range(54):
        x, z = rand.uniform(-2000, -590), rand.uniform(-400, 6200)
        m.oval(
            (x, -75, z),
            (rand.uniform(220, 540), rand.uniform(110, 430), rand.uniform(230, 670)),
            rand.choice(["567d79", "58856a", "557575"]),
        )
    for x, z, r in [
        (380, 1750, 97),
        (-155, 2430, 109),
        (640, 2920, 203),
        (880, 2300, 148),
        (1170, 1900, 215),
    ]:
        m.oval((x, -19, z), (r, 25, 1.45 * r), "dec88a")
        m.oval((x, -26, z), (r * 0.83, 39, 1.23 * r), "79a969")
    for i in range(6):
        m.cylinder(
            (380, 12 + i * 7, 1750), 7 - 0.45 * i, 7, white if i % 2 == 0 else "d54c38"
        )
    m.cylinder((380, 52, 1750), 6, 2, "22394b")
    m.cylinder((380, 56, 1750), 3, 6, "ffc569")
    m.cylinder((380, 60, 1750), 5, 2, "b74334")
    for j in range(480):
        x, z = rand.uniform(-300, 1400), rand.uniform(0, 5300)
        m.box(
            (x, -2.93, z), (rand.uniform(4, 50), 0.16, rand.uniform(0.6, 2.4)), "367a89"
        )
    return terrain
