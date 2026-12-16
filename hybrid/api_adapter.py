import json
from urllib.parse import urlsplit,quote
from urllib.request import build_opener,Request,ProxyHandler
from resolver import Candidate,NoRedirect
class JsonMediaAdapter:
    def __init__(self,base,hosts,timeout=8):
        u=urlsplit(base)
        if u.scheme!='https' or u.hostname not in hosts or u.port not in (None,443) or u.username or u.password or u.query or u.fragment: raise ValueError('API endpoint not permitted')
        self.base=base.rstrip('/')
        self.timeout=timeout
        self.opener=build_opener(ProxyHandler({}),NoRedirect())
    def candidates(self,media_id):
        if not media_id or len(media_id)>256 or media_id in ('.','..'): raise ValueError('Invalid media ID')
        with self.opener.open(Request(self.base+'/'+quote(media_id,safe=''),headers={'Accept':'application/json'}),timeout=self.timeout) as response:
            raw=response.read(65537)
        if len(raw)>65536: raise ValueError('API response too large')
        obj=json.loads(raw)
        if not isinstance(obj,dict) or not isinstance(obj.get('sources'),list): raise ValueError('Invalid API response')
        for item in obj['sources'][:32]:
            if isinstance(item,dict) and isinstance(item.get('url'),str): yield Candidate(item['url'],'json-api')
