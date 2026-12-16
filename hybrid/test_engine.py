import unittest
from engine import classify
class Formats(unittest.TestCase):
    def test_hls(self): self.assertEqual(classify('',b'#EXTM3U\n').format,'hls')
    def test_html(self): self.assertFalse(classify('',b'<html>').playable_candidate)
    def test_mp4(self): self.assertEqual(classify('',b'0000ftyp0000').format,'mp4')
    def test_dash(self): self.assertEqual(classify('',b'<MPD>').format,'dash')
