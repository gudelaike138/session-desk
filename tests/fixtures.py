"""Generate synthetic Antigravity databases inside the test runner's empty folder."""
from pathlib import Path
import sqlite3
from datetime import datetime, timezone
import time
import sys
from uuid import UUID

folder = Path(sys.argv[1])
now = int(time.time())
def uid(n):
    return str(UUID(int=n))
def make(path):
    path.parent.mkdir(parents=True, exist_ok=True)
    assert not path.exists()
    return sqlite3.connect(path)

def field(n, content):
    assert len(content)<128
    tag = n*8+2
    return (bytes([tag]) if tag<128 else bytes([tag%128+128,tag>>7]))+bytes([len(content)])+content

for cli in (True,False):
    root = folder / ('antigravity-cli' if cli else 'antigravity')
    with make(root/'conversation_summaries.db') as s:
        s.execute("create table conversation_summaries(conversation_id,title,preview,last_modified_time,workspace_uris,status,not_fully_idle,killed,source,step_count,last_user_input_time,nesting_depth,parent_conversation_id)")
        for n in ([101,102,103] if cli else [101,104,105,106,107]):
            tid=uid(n)
            stamp=datetime.fromtimestamp(now-4,tz=timezone.utc).isoformat(' ')
            status={103:'RUNNING',105:'WAITING',106:'FAILED'}.get(n,'IDLE')
            uri='["file:///C:/Temp/mcp-agents-example"]' if n==102 else '[]'
            s.execute("insert into conversation_summaries values(?,?,?,?,?,?,?,?,?,?,?,?,?)",
                (tid,'演示','首句',stamp,uri,'CASCADE_RUN_STATUS_'+status,0,0,'',2,stamp,0,''))
            with make(root/'conversations'/f'{tid}.db') as db:
                db.execute("create table steps(idx,step_type,step_payload,step_format)")
                db.execute("insert into steps values(0,14,?,0)",(field(19,field(2,'你好'.encode())),))
                if n!=107:
                    db.execute("insert into steps values(1,15,?,0)",(field(20,field(8,'收到'.encode())),))
