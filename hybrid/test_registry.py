import json
import tempfile
import unittest
from pathlib import Path
from registry import Registry, Reference, Playback
from resolver import Candidate
from engine import classify
from bridge import dispatch

class Fixture:
    def candidates(self,key):
        return [Candidate("https://fixture.invalid/"+key+"/bad","fixture"),
                Candidate("https://fixture.invalid/"+key+"/good","fixture")]

def probe(candidate):
    return classify("", b"#EXTM3U\n" if candidate.url.endswith("/good") else b"<html>")

class RegistryTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.path=str(Path(self.temp.name)/"registry.db")
        self.registry=Registry(self.path)
        self.registry.put("film",Reference("fixture","one"))
    def test_restart(self):
        self.assertEqual(Registry(self.path).get("film"),[Reference("fixture","one")])
    def test_upsert(self):
        self.registry.put("film",Reference("fixture","one",2))
        self.assertEqual(self.registry.get("film"),[Reference("fixture","one",2)])
    def test_isolation(self):
        self.assertEqual(self.registry.get("other"),[])
    def test_fallback(self):
        result=Playback(self.registry,{"fixture":Fixture()},probe).lookup("film")
        self.assertEqual(result.format,"hls")
        self.assertEqual(result.diagnostics,("fixture: html",))
    def test_protocol(self):
        result=json.loads(dispatch('{"op":"resolve","media_id":"film"}',Playback(self.registry,{"fixture":Fixture()},probe)))
        self.assertTrue(result["ok"])
        self.assertEqual(result["format"],"hls")
    def test_missing(self):
        result=Playback(self.registry,{},probe).lookup("film")
        self.assertIsNone(result.candidate)
        self.assertEqual(len(self.registry.get("film")),1)
    def test_invalid_request(self):
        self.assertFalse(json.loads(dispatch('{}',None))["ok"])
