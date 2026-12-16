import json
def dispatch(line,playback):
    try:
        req=json.loads(line)
        if not isinstance(req,dict) or req.get('op')!='resolve' or not isinstance(req.get('media_id'),str) or not req['media_id'].strip(): raise ValueError('Invalid request')
        result=playback.lookup(req['media_id'])
        return json.dumps({'ok':result.candidate is not None,'url':result.candidate.url if result.candidate else None,'format':result.format,'diagnostics':result.diagnostics})
    except (ValueError,TypeError): return json.dumps({'ok':False,'error':'Invalid request'})
