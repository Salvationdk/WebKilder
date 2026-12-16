import json
from registry import Reference
from uuid import UUID
from urllib.parse import urlsplit
def dispatch(line,playback):
    try:
        req=json.loads(line)
        if isinstance(req,dict) and req.get('op')=='register':
            media=req.get('media_id')
            if not isinstance(media,str) or UUID(media).hex!=media: raise ValueError('Invalid ID')
            provider=req.get('provider')
            key=req.get('key')
            if provider not in playback.adapters or not isinstance(key,str) or not key or len(key)>4096: raise ValueError('Invalid reference')
            if provider=='direct':
                u=urlsplit(key)
                if u.scheme!='https' or u.hostname not in playback.probe.hosts or u.username or u.password or u.port not in (None,443): raise ValueError('Invalid endpoint')
            playback.registry.put(media,Reference(provider,key))
            return json.dumps({'ok':True})
        if not isinstance(req,dict) or req.get('op')!='resolve' or not isinstance(req.get('media_id'),str) or not req['media_id'].strip(): raise ValueError('Invalid request')
        result=playback.lookup(req['media_id'])
        return json.dumps({'ok':result.candidate is not None,'url':result.candidate.url if result.candidate else None,'format':result.format,'diagnostics':result.diagnostics})
    except (ValueError,TypeError): return json.dumps({'ok':False,'error':'Invalid request'})
