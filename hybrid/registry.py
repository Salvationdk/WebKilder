import sqlite3
from contextlib import closing
from dataclasses import dataclass
from resolver import resolve, Resolution
@dataclass(frozen=True)
class Reference:
    provider: str
    key: str
    priority: int=0
class Registry:
    def __init__(self,path):
        self.path=path
        with closing(sqlite3.connect(path)) as db,db:
            db.execute('CREATE TABLE IF NOT EXISTS refs (media TEXT, provider TEXT, ref TEXT, priority INTEGER NOT NULL, PRIMARY KEY(media,provider,ref))')
    def put(self,media,reference):
        if not all(isinstance(x,str) and x.strip() for x in (media,reference.provider,reference.key)): raise ValueError('Missing reference')
        with closing(sqlite3.connect(self.path)) as db,db:
            db.execute('INSERT INTO refs VALUES (?,?,?,?) ON CONFLICT(media,provider,ref) DO UPDATE SET priority=excluded.priority',(media,reference.provider,reference.key,reference.priority))
    def get(self,media):
        with closing(sqlite3.connect(self.path)) as db:
            return [Reference(*row) for row in db.execute('SELECT provider,ref,priority FROM refs WHERE media=? ORDER BY priority,provider,ref',(media,))]
class Playback:
    def __init__(self,registry,adapters,probe):
        self.registry,self.adapters,self.probe=registry,adapters,probe
    def lookup(self,media):
        errors=[]
        for ref in self.registry.get(media):
            adapter=self.adapters.get(ref.provider)
            if adapter is None: errors.append('Provider unavailable'); continue
            try: result=resolve(adapter,ref.key,self.probe)
            except (OSError,ValueError): errors.append('Provider lookup failed'); continue
            errors.extend(result.diagnostics)
            if result.candidate: return Resolution(result.candidate,result.format,tuple(errors))
        return Resolution(None,None,tuple(errors))
