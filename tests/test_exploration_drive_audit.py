"""Independent AF-05 reproduction, corruptions and causal isolation."""
from copy import deepcopy
from itertools import islice
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from exploration_drive import Drive, compare, fixtures, replay, save
from exploration_drive_audit import audit, reference, sweep, verify_fixtures


MODES = ("Off", "Background", "Novelty", "Habituation")


def frames(symbols):
    return [dict(Window=i, Symbol=x) for i, x in enumerate(symbols)]


class DriveAuditTests(unittest.TestCase):
    def test_independent_fixed_report_and_exclusive_creation(self):
        with TemporaryDirectory() as folder:
            first, second = (Path(folder)/name for name in ("first.json", "second.json"))
            digest = save(fixtures(), first)
            self.assertEqual(digest, save(fixtures(), second))
            self.assertEqual(first.read_bytes(), second.read_bytes())
            with self.assertRaises(FileExistsError):
                save({}, first)
            counts = verify_fixtures(first.read_bytes())
            self.assertEqual((counts["ModeWindows"], counts["Pairs"]), (320, 30))
            self.assertEqual(counts["DifferentWindows"], dict(Background=20, Novelty=29, Habituation=41))
            self.assertEqual(counts["StateOnlyWindows"], dict(Background=0, Novelty=0, Habituation=29))

    def test_reject_corrupt_or_mismatched_evidence(self):
        source = fixtures()
        for change in (
            lambda c: c["Runs"]["Off"][0].update(Stimulus=[8, 0, 0, 0, 0]),
            lambda c: c["Runs"]["Off"][0].update(Stimulus=[False, 0, 0, 0, 0]),
            lambda c: c["Runs"]["Novelty"][1].update(Symbol=0.0),
            lambda c: c["Runs"]["Habituation"][4]["Before"]["Counts"].reverse(),
            lambda c: c["Runs"]["Habituation"][3]["After"].update(Previous="H"),
            lambda c: c["Runs"]["Novelty"].pop(),
            lambda c: c["Runs"]["Off"].insert(2, c["Runs"]["Off"][1]),
            lambda c: c["AgainstOff"]["Background"].update(FirstWindow=1),
            lambda c: c["AgainstOff"]["Novelty"]["Slots"]["Positive"].update(FirstWindow=0),
            lambda c: c["AgainstOff"]["Habituation"].update(StateOnlyWindows=0),
            lambda c: c["AgainstOff"].update(Novelty=source["Cases"][0]["AgainstOff"]["Novelty"]),
            lambda c: c["Runs"].update(Off=source["Cases"][0]["Runs"]["Off"]),
            lambda c: c.update(Symbols=[0]*8),
        ):
            report = deepcopy(source)
            change(report["Cases"][5])
            with self.subTest(line=change.__code__.co_firstlineno):
                self.assertNotEqual(json.dumps(report), json.dumps(source))
                with self.assertRaises(ValueError):
                    verify_fixtures(json.dumps(report).encode())
        with self.assertRaises(ValueError):
            verify_fixtures(b'{"Hz":0,' + json.dumps(source).encode()[1:])

    def test_misaligned_pair_rejected_before_scoring(self):
        off = list(replay("Off", frames([1, 1])))
        for bad in (off[:1], off[::-1], [off[0], dict(off[1], Symbol=True)],
                    list(replay("Novelty", frames([1, -1])))):
            with self.assertRaises(ValueError):
                compare(off, bad)

    def test_no_access_to_future_or_observer_fields(self):
        symbols = ["H", 0, 0, 2, -2, -2, "H", 1]
        for mode in MODES:
            original = list(replay(mode, frames(symbols)))
            for field in ("Map", "Visits", "Score", "PairedCommand", "PeerPrivate", "Geometry", "Future"):
                altered = [dict(row, **{field: {"Hidden": i+1}}) for i, row in enumerate(frames(symbols))]
                self.assertEqual(list(replay(mode, altered)), original)
            for end in range(1, len(symbols)):
                alternate = symbols[:end] + [-1]*(len(symbols)-end)
                self.assertEqual(list(replay(mode, frames(alternate)))[:end], original[:end])

                def limited():
                    yield from frames(symbols[:end])
                    self.fail("read beyond delivered prefix")

                self.assertEqual(list(islice(replay(mode, limited()), end)), original[:end])

    def test_pause_reset_after_distinct_histories_and_snapshot_isolation(self):
        for mode in MODES:
            drive = Drive(mode)
            for history in ([2]*32, [-2, 0, "H"]*8, ["H"]*7):
                for i, symbol in enumerate(history):
                    drive.pause()
                    self.assertEqual(list(drive.preview(i, symbol)), reference(mode, history[:i+1])["Stimulus"])
                    drive.resume()
                    row = drive.commit(i, symbol)
                    self.assertEqual(row, reference(mode, history[:i+1]))
                    row["After"]["Counts"][0] = 99
                drive.pause()
                drive.reset()
                for i, symbol in enumerate([0, 0, 1, "H", 1]):
                    self.assertEqual(drive.commit(i, symbol), reference(mode, [0, 0, 1, "H", 1][:i+1]))
                drive.reset()

    def test_long_saturation_and_release_for_each_symbol(self):
        for value in range(-2, 3):
            symbols = [value]*64 + ["H"]*3 + [value]
            rows = list(replay("Habituation", frames(symbols)))
            self.assertEqual([r["Stimulus"][0] for r in rows[-5:]], [2, 0, 0, 0, 8])
            self.assertEqual([r["After"]["Counts"][value+2] for r in rows[-5:]], [3, 2, 1, 0, 1])
            for i, row in enumerate(rows):
                self.assertEqual(row, reference("Habituation", symbols[:i+1]))

    def test_exhaustive_check_detects_faulty_subject(self):
        def broken(mode, inputs):
            rows = list(replay(mode, inputs))
            if mode == "Novelty":
                rows[2]["Stimulus"][4] = False
            return rows

        result = sweep(broken, [("H",)*5])
        self.assertEqual(result["FailedRuns"], 1)
        self.assertEqual(result["Failures"][0]["Mode"], "Novelty")
        self.assertEqual(result["Failures"][0]["Window"], 2)

    def test_truncated_extra_and_rejected_histories_are_failures(self):
        def broken(mode, inputs):
            if mode == "Off":
                return replay(mode, inputs[:-1])
            if mode == "Background":
                return replay(mode, inputs + [dict(Window=5, Symbol=1)])
            return replay(mode, inputs[:1] + inputs[2:])

        result = sweep(broken, [("H",)*5, (0,)*5])
        self.assertEqual(result["FailedRuns"], 8)
        self.assertEqual([f["Window"] for f in result["Failures"]], [4, 5, 1, 1, 4])

    def test_every_five_window_history(self):
        result = audit(json.dumps(fixtures()).encode(), replay)["Exhaustive"]
        self.assertEqual(result["Failures"], [])
        self.assertEqual(result["FailedRuns"], 0)
        self.assertEqual((result["Histories"], result["ModeWindows"]), (7776, 155520))
        for mode in MODES:
            counts = result["ByMode"][mode]
            self.assertEqual(counts["Windows"], 38880)
            self.assertEqual(counts["Groups"], 30)
            self.assertEqual(counts["HistorySensitive"], 20 if mode in ("Novelty", "Habituation") else 0)
            self.assertEqual(counts["MaxDistinct"], {"Novelty": 2, "Habituation": 4}.get(mode, 1))
