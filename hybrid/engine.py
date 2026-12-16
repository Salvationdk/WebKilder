from dataclasses import dataclass
@dataclass(frozen=True)
class Result:
    format: str
    playable_candidate: bool
def classify(content_type, prefix):
    body=prefix.lstrip(b'\xef\xbb\xbf \r\n\t')
    if body.lower().startswith((b'<!doctype html',b'<html')): return Result('html',False)
    if body.startswith(b'#EXTM3U'): return Result('hls',True)
    if b'<MPD' in body[:4096] and body.startswith((b'<?xml',b'<MPD')): return Result('dash',True)
    if len(prefix)>=12 and prefix[4:8]==b'ftyp': return Result('mp4',True)
    return Result('unknown',False)
