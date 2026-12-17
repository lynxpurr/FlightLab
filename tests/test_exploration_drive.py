"""Hand calculations and delivery boundaries for the synthetic AF-05 drive."""
import unittest

from exploration_drive import Drive, State, advance, fixtures, replay

MODES = ("Off", "Background", "Novelty", "Habituation")
SAMPLE = ["H", 0, 0, 1, 1, "H", 1, 1]


def trace(mode, symbols):
    return list(replay(mode, (dict(Window=i, Symbol=x) for i, x in enumerate(symbols))))


class DriveTests(unittest.TestCase):
    def test_hand_table(self):
        for mode, slot, expected in (
            ("Off", 0, [0, 8, 8, 8, 8, 0, 8, 8]),
            ("Background", 3, [1, 0, 0, 0, 1, 0, 0, 0]),
            ("Novelty", 4, [0, 8, 0, 8, 0, 0, 8, 0]),
            ("Habituation", 0, [0, 8, 6, 8, 6, 0, 6, 4]),
        ):
            rows = trace(mode, SAMPLE)
            self.assertEqual([r["Stimulus"][slot] for r in rows], expected, mode)
            self.assertEqual([r["After"] for r in rows[:-1]], [r["Before"] for r in rows[1:]])

    def test_unobserved_visible_zero_and_direction(self):
        for x, expected in (("H", (0, 0, 0)), (0, (8, 0, 0)), (1, (8, 4, 0)),
                            (-1, (8, 0, 4)), (2, (8, 8, 0)), (-2, (8, 0, 8))):
            stimulus, after = advance("Off", State(), x)
            self.assertEqual(stimulus, expected + (0, 0))
            self.assertEqual((after.window, after.previous), (1, x))
        self.assertEqual([r["Stimulus"][4] for r in trace("Novelty", [0, 0, "H", 0, -2, 2])],
                         [8, 0, 0, 8, 8, 8])

    def test_gain_precedes_update_and_inactive_counts_decay(self):
        rows = trace("Habituation", [2]*6 + [-1, 2] + ["H"]*3 + [2])
        self.assertEqual([r["Stimulus"][0] for r in rows], [8, 6, 4, 2, 2, 2, 8, 4, 0, 0, 0, 8])
        self.assertEqual(rows[6]["Before"]["Counts"], [0, 0, 0, 0, 3])
        self.assertEqual(rows[6]["After"]["Counts"], [0, 1, 0, 0, 2])
        self.assertEqual(rows[7]["After"]["Counts"], [0, 0, 0, 0, 3])
        self.assertEqual(rows[11]["Before"]["Counts"], [0]*5)

    def test_mirror_exchanges_only_directional_slots_and_counts(self):
        for mode in MODES:
            symbols = [2, 2, 2, -1, -1, "H", 0, -2]
            opposite = ["H" if x == "H" else -x for x in symbols]
            for left, right in zip(trace(mode, symbols), trace(mode, opposite), strict=True):
                p, a, b, bg, n = left["Stimulus"]
                self.assertEqual(right["Stimulus"], [p, b, a, bg, n])
                for key in ("Before", "After"):
                    self.assertEqual(left[key]["Counts"], right[key]["Counts"][::-1])

    def test_bad_input_never_commits(self):
        for mode in (None, "off", "Background+Novelty", ["Off"]):
            with self.assertRaises(ValueError):
                Drive(mode)
        drive = Drive("Habituation")
        for bad in (True, False, 1.0, None, -3, 3, "1", "", "h", [], {}):
            with self.assertRaises(ValueError):
                drive.commit(0, bad)
            self.assertEqual(drive.state, State())
        for frames in ([], [{}], [dict(Window=0)], [dict(Symbol=0)], [None],
                       [dict(Window=0, Symbol=0), dict(Window=2, Symbol=0)]):
            with self.assertRaises(ValueError):
                list(replay("Off", frames))

    def test_duplicate_and_skipped_windows_do_not_advance(self):
        for mode in MODES:
            drive = Drive(mode)
            drive.commit(0, 1)
            state = drive.state
            for bad in (0, 2, -1, True, 1.0, None):
                with self.assertRaises(ValueError):
                    drive.commit(bad, -1)
                self.assertEqual(drive.state, state)
            self.assertEqual(drive.commit(1, 1), trace(mode, [1, 1])[1])

    def test_pause_preview_retry_and_reset(self):
        for mode in MODES:
            drive = Drive(mode)
            for i, row in enumerate(trace(mode, SAMPLE)):
                before = drive.state
                drive.preview(i, -2)
                drive.pause()
                with self.assertRaises(ValueError):
                    drive.commit(i, 2)
                self.assertEqual(drive.state, before)
                drive.resume()
                self.assertEqual(list(drive.preview(i, SAMPLE[i])), row["Stimulus"])
                self.assertEqual(drive.state, before)
                self.assertEqual(drive.commit(i, SAMPLE[i]), row)
            drive.reset()
            self.assertEqual(drive.state, State())
            self.assertEqual(drive.commit(0, 1), trace(mode, [1])[0])

    def test_later_symbols_cannot_change_committed_rows(self):
        for mode in MODES:
            self.assertEqual(trace(mode, SAMPLE)[:5], trace(mode, SAMPLE[:5] + [-2]*3)[:5])

    def test_fixed_pairs_include_unchanged_slots(self):
        cases = fixtures()["Cases"]
        self.assertEqual(len(cases), 10)
        self.assertEqual(sum(len(rows) for c in cases for rows in c["Runs"].values()), 320)
        self.assertEqual(sum(len(c["AgainstOff"]) for c in cases), 30)
        target = next(c for c in cases if c["Symbols"] == SAMPLE)["AgainstOff"]
        self.assertEqual(target["Novelty"]["Slots"]["Novelty"], dict(FirstWindow=1, DifferentWindows=3))
        self.assertEqual(target["Habituation"]["Slots"]["Positive"], dict(FirstWindow=4, DifferentWindows=3))
        self.assertEqual(target["Habituation"]["Slots"]["Presence"], dict(FirstWindow=2, DifferentWindows=4))
        self.assertEqual(target["Background"]["Slots"]["Negative"], dict(FirstWindow=None, DifferentWindows=0))
        alternating = next(c for c in cases if c["Symbols"] == [1, 2]*4)["AgainstOff"]["Habituation"]
        self.assertIsNone(alternating["FirstWindow"])
        self.assertEqual(alternating["DifferentWindows"], 0)
        self.assertEqual(alternating["StateOnlyWindows"], 8)
