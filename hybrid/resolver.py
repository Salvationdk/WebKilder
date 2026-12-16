from dataclasses import dataclass
from urllib.parse import urlsplit
from urllib.request import build_opener, HTTPRedirectHandler, Request, ProxyHandler
from urllib.error import HTTPError, URLError
from engine import classify
@dataclass(frozen=True)
class Candidate:
    url: str
    provider: str
class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self,*args,**kwargs): return None
class HttpProbe:
    def __init__(self,allowed_hosts,timeout=8):
        self.hosts=frozenset(h.lower() for h in allowed_hosts)
        self.timeout=timeout
        self.opener=build_opener(ProxyHandler({}),NoRedirect())
    def __call__(self,candidate):
        u=urlsplit(candidate.url)
        if u.scheme!='https' or u.hostname not in self.hosts or u.username is not None or u.password is not None or u.port not in (None,443): raise ValueError('Endpoint not permitted')
        with self.opener.open(Request(candidate.url,headers={'Range':'bytes=0-4095'}),timeout=self.timeout) as r:
            return classify(r.headers.get('Content-Type',''),r.read(4096))
@dataclass(frozen=True)
class Resolution:
    candidate: Candidate | None
    format: str | None
    diagnostics: tuple[str,...]
def resolve(adapter,media_id,probe):
    errors=[]
    for c in adapter.candidates(media_id):
        try:
            result=probe(c)
            if result.playable_candidate: return Resolution(c,result.format,tuple(errors))
            errors.append(f'{c.provider}: {result.format}')
        except HTTPError as e: errors.append(f'{c.provider}: HTTP {e.code}')
        except (URLError,OSError,ValueError) as e: errors.append(f'{c.provider}: {type(e).__name__}')
    return Resolution(None,None,tuple(errors))
