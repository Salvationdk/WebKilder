import argparse,json,sys,os
from api_adapter import JsonMediaAdapter
from registry import Registry,Playback
from resolver import Candidate,HttpProbe
from bridge import dispatch
class DirectAdapter:
    def candidates(self,key): return [Candidate(key,'direct')]
def main():
    p=argparse.ArgumentParser()
    p.add_argument('--db',required=True)
    p.add_argument('--hosts',required=True)
    a=p.parse_args()
    hosts=[h.strip().lower() for h in a.hosts.split(',') if h.strip()]
    adapters={'direct':DirectAdapter()}
    api=os.environ.get('WEBKILDER_MEDIA_API')
    if api: adapters['json-api']=JsonMediaAdapter(api,hosts)
    playback=Playback(Registry(a.db),adapters,HttpProbe(hosts))
    for line in sys.stdin:
        if len(line)>65536:
            print(json.dumps({'ok':False,'error':'Request too large'}),flush=True); continue
        try: print(dispatch(line,playback),flush=True)
        except Exception: print(json.dumps({'ok':False,'error':'Lookup failed'}),flush=True)
if __name__=='__main__': main()
