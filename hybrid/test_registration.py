import unittest,json,tempfile
from pathlib import Path
from registry import Registry,Playback
from resolver import HttpProbe
from worker import DirectAdapter
from bridge import dispatch
class Registration(unittest.TestCase):
    def test_registration(self):
        with tempfile.TemporaryDirectory() as d:
            path=str(Path(d)/'db')
            p=Playback(Registry(path),{'direct':DirectAdapter()},HttpProbe(['fixture.invalid']))
            req={'op':'register','media_id':'a'*32,'provider':'direct','key':'https://fixture.invalid/movie.mp4'}
            self.assertTrue(json.loads(dispatch(json.dumps(req),p))['ok'])
            self.assertEqual(Registry(path).get('a'*32)[0].key,req['key'])
            req['key']='https://other.invalid/movie.mp4'
            self.assertFalse(json.loads(dispatch(json.dumps(req),p))['ok'])
