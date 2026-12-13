"""Irrlicht window for the live Chrono flight."""

from pathlib import Path
import ctypes
import math
import os
import time
import pychrono as ch
import pychrono.irrlicht as irr
from physics import V, DT, Scene
from render_io import render_workspace, save_frame
from visuals import aircraft, landscape, color

TITLE = "FlightLab  |  Project Chrono   -   Coastal Flight"
ROOT = Path(__file__).resolve().parent
W, H = 1280, 760


class Buttons:
    """Handle shortcuts only when this process owns the foreground window."""

    def __init__(self):
        self.api = ctypes.windll.user32
        self.api.GetForegroundWindow.restype = ctypes.c_void_p
        self.api.GetWindowThreadProcessId.argtypes = [
            ctypes.c_void_p,
            ctypes.POINTER(ctypes.c_ulong),
        ]
        self.previous = set()

    def pressed(self):
        owner = ctypes.c_ulong()
        self.api.GetWindowThreadProcessId(
            self.api.GetForegroundWindow(), ctypes.byref(owner)
        )
        down = set()
        if owner.value == os.getpid():
            down = {
                key
                for key in (27, 32, 67, 82, 86)
                if self.api.GetAsyncKeyState(key) & 0x8000
            }
        pressed = down - self.previous
        self.previous = down
        return pressed


class Display:
    def __init__(self, scene):
        self.s = scene
        aircraft(scene.plane)
        self.land = landscape(scene.system)
        # Irrlicht's Python wrapper cannot construct io::path. Bind one hidden
        # textured shape and pick its newly loaded font atlas by identity.
        tile = ch.ChVisualShapeBox(0.1, 0.1, 0.1)
        tile.SetTexture("instruments.png")

        self.vis = vis = irr.ChVisualSystemIrrlicht()
        vis.AttachSystem(scene.system)
        vis.SetWindowSize(W, H)
        vis.SetWindowTitle(TITLE)
        vis.SetAntialias(True)
        vis.Initialize()
        vis.ShowInfoPanel(False)
        vis.SetBackgroundColor(color("8dc8eb"))
        vis.AddCamera(V(0, 6, -20), V(0, 2, 0))
        vis.GetActiveCamera().setNearValue(0.28)
        vis.GetActiveCamera().setFarValue(7500)
        self.driver = vis.GetVideoDriver()

        def textures():
            return [
                self.driver.getTextureByIndex(i)
                for i in range(self.driver.getTextureCount())
            ]

        old = {int(t) for t in textures()}
        board = ch.ChBody()
        board.SetFixed(True)
        board.SetPos(V(0, -20, 0))
        board.AddVisualShape(tile)
        scene.system.AddBody(board)
        vis.BindItem(board)
        loaded = [t for t in textures() if int(t) not in old]
        if len(loaded) != 1:
            raise RuntimeError(
                f"Expected one instrument texture, got {len(loaded)}. "
                f"Rebuild {ROOT / 'instruments.png'} with lettering.ps1 and check "
                "that FLIGHTLAB_RENDER_TEMP points to a writable ASCII directory."
            )
        self.sheet = loaded[0]
        vis.AddSkyBox()
        vis.GetSceneManager().setAmbientLight(irr.SColorf(0.24, 0.26, 0.31))
        vis.AddLight(V(2400, 4200, 1100), 8700, color("7a7064"))
        vis.AddLight(V(-2200, 3500, 4000), 7500, color("424b50"))
        self.view = 0
        self.paused = False
        self.rate = 1

    def camera(self):
        s = self.s
        right = V(math.cos(s.yaw), 0, -math.sin(s.yaw))
        heading = V(math.sin(s.yaw), 0, math.cos(s.yaw))
        if self.view == 0:
            eye = s.p - heading * 16 + V(0, 5.6, 0)
            look = s.p + heading * 10 + V(0, 1.1, 0)
        elif self.view == 1:
            eye, look = s.p + right * 13 + V(0, 2.6, 0), s.p + heading * 1.2
        else:
            eye, look = s.p + right * 9 - heading * 11 + V(0, 6, 0), s.p + heading * 2
        self.vis.SetCameraPosition(eye)
        self.vis.SetCameraTarget(look)

    def rect(self, x, y, w, h, rgba=(226, 9, 30, 47)):
        self.driver.draw2DRectangle(irr.SColor(*rgba), irr.recti(x, y, x + w, y + h))

    def glyph(self, x, y, u, v, w, h):
        self.driver.draw2DImage(
            self.sheet,
            irr.recti(x, y, x + w, y + h),
            irr.recti(u, v, u + w, v + h),
            None,
            None,
            True,
        )

    def label(self, idx, x, y):
        self.glyph(x, y, 510 if idx >= 24 else 0, 40 + 40 * (idx % 24), 510, 36)

    def number(self, text, x, y):
        for i, c in enumerate(text):
            self.glyph(x + 15 * i, y, 32 * "0123456789.-+/:".index(c), 0, 27, 36)

    def hud(self):
        s = self.s
        mint = (84, 235, 213)
        self.rect(24, 20, 350, 60)
        self.rect(24, 20, 5, 60, (255, *mint))
        self.label(0, 44, 34)
        self.rect(440, 20, 400, 60)
        self.label(30, 455, 38)
        phase = ["roll", "climb", "coast", "approach", "flare", "brake", "stop"].index(
            s.phase
        ) + 2
        self.label(10 if s.failure else 9 if self.paused else phase, 696, 33)
        self.rect(947, 20, 309, 60)
        self.label(19 + self.view, 965, 37)
        self.label(22 + [1, 2, 4].index(self.rate), 1070, 37)
        self.number(f"{int(s.t) // 60:02}:{int(s.t) % 60:02}", 1150, 33)
        self.rect(24, 620, 1232, 116)
        values = [
            s.speed,
            s.height,
            s.v.y,
            math.degrees(s.alpha),
            math.degrees(s.bank),
            s.lift / 1000,
        ]
        for i, v in enumerate(values):
            x = 46 + i * 176
            self.label(11 + i, x, 631)
            self.number(f"{v if abs(v) > 0.049 else 0:.1f}", x, 659)
        self.label(17, 1100, 631)
        self.number(f"{s.contacts}/3", 1100, 659)
        self.label(25, 46, 702)
        self.label(32, 640, 701)
        self.label(33, 1165, 701)
        self.rect(724, 711, 410, 4, (255, 70, 99, 117))
        self.rect(724, 711, max(1, min(410, int(410 * s.p.z / 4100))), 4, (255, *mint))
        if s.complete:
            self.rect(411, 100, 458, 79)
            self.label(28, 436, 109)
            self.number(f"{s.sink:.2f}", 719, 103)
            self.label(29, 436, 141)

    def handle(self, keys):
        if 32 in keys:
            self.paused = not self.paused
        if 67 in keys:
            self.view = (self.view + 1) % 3
        if 86 in keys:
            self.rate = 1 if self.rate == 4 else self.rate * 2
        if 82 in keys:
            self.s.reset()
            self.paused = False

    def render(self, filename=None):
        self.camera()
        self.vis.BeginScene()
        self.vis.Render()
        self.hud()
        self.vis.EndScene()
        if filename:
            save_frame(self.vis.WriteImageToFile, filename)


def show(frames=0, captures=False):
    with render_workspace(ROOT / "instruments.png"):
        _run(frames, captures)


def _run(frames, captures):
    scene = Scene()
    display = Display(scene)
    if captures:
        folder = ROOT.parent / "captures"
        folder.mkdir(exist_ok=True)
        for sec, name, view in [
            (2, "runway", 0),
            (20, "climb", 0),
            (26, "side", 1),
            (31, "coast", 2),
            (63, "approach", 0),
            (91, "stop", 2),
        ]:
            display.view = view
            while scene.t < sec and not scene.complete and not scene.failure:
                scene.step()
            for i in range(4):
                if not display.vis.Run():
                    raise RuntimeError("Viewer closed during capture")
                display.render(folder / f"chrono-{name}.png" if i == 3 else None)
        if not scene.complete:
            raise RuntimeError(scene.failure or "Flight unfinished")
        display.handle({82})
        if scene.t or scene.complete:
            raise RuntimeError("Reset failed")
        return
    buttons = Buttons()
    last = time.perf_counter()
    n = 0
    remaining = 0
    while display.vis.Run():
        now = time.perf_counter()
        keys = buttons.pressed()
        if 27 in keys:
            return
        display.handle(keys)
        if not display.paused:
            remaining += min(0.1, now - last) * display.rate
        last = now
        while remaining >= DT:
            scene.step()
            remaining -= DT
        display.render()
        n += 1
        if n == frames:
            print(f"Rendered {n} frames")
            return
        time.sleep(max(0, now + 1 / 60 - time.perf_counter()))
    if frames:
        raise RuntimeError("Window closed early")
