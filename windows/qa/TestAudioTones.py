"""Regression cases for the dual-tone checker. No device access."""
import unittest
from pathlib import Path
import tempfile
import wave

import numpy as np

from CheckAudioTones import measures


class ContinuousSignalTest(unittest.TestCase):
    def signal(self, first=0, missing=0):
        # A long enough clip for every deliberate gap to pass the old
        # whole-file average. Include a partial second at the end.
        count = 12 * 48000 + 1600
        stereo = np.repeat((15000 * np.sin(2 * np.pi * 440 * np.arange(count) / 48000)).astype("<i2"), 2)
        stereo[2*first:2*(first+missing)] = 0
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "mic.wav"
            with wave.open(str(path), "wb") as dest:
                dest.setparams((2, 2, 48000, count, "NONE", "not compressed"))
                dest.writeframes(stereo.tobytes())
            return measures(path, 440, count / 48000)

    def test_continuous(self):
        self.assertEqual(self.signal(), 12 * 48000 + 1600)

    def test_missing_start(self):
        with self.assertRaisesRegex(ValueError, "first 50 ms"):
            self.signal(0, 2400)

    def test_gap_across_blocks(self):
        with self.assertRaisesRegex(ValueError, "100 ms"):
            self.signal(48000 - 2400, 4800)

    def test_gap_including_partial_tail(self):
        with self.assertRaisesRegex(ValueError, "100 ms"):
            self.signal(12 * 48000 - 3200, 4800)


if __name__ == "__main__":
    unittest.main()
