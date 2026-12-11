"""Self-contained synthetic smoke tests. Never read a real user log or print its contents."""
from pathlib import Path
import json,subprocess,shutil,tempfile,hashlib

def verify(root):
    """Check weights, native offsets, masking, and rejection of incompatible shared bases."""
    for file,digest in json.loads((root/'weights.json').read_text()).items():
        assert hashlib.sha256((root/'package'/file).read_bytes()).hexdigest()==digest
    cmd=['dotnet',str(root/'bin/Release/net10.0/SpanFast.dll')]
    rows=['','Запрос принял Иван Петров','🚀 Клиент Иванов Иван Иванович подтвердил заявку.',
          'status=ok; shard=7','🌐 '+('X. '*70)+'Андрей Макаров','Иванов-Петров А. Б.']
    wire=''.join(json.dumps(r,ensure_ascii=False)+'\n' for r in rows).encode()
    outputs={}
    for mode in ['detect','mixed']:
        if mode=='mixed':
            wire=''.join(json.dumps(dict(message=r,sequence=i,ticker='MOCK'),ensure_ascii=False)+'\n'
                         for i,r in enumerate(rows)).encode()
        for profile in ['old','fast']:
            out=subprocess.check_output(cmd+[mode,profile,str(root/'package')],input=wire)
            outputs[profile]=out
        assert outputs['old']==outputs['fast']
        results=[json.loads(line) for line in out.splitlines()]
        assert len(results)==len(rows)
        if mode=='detect':
            assert results[1]==[[14,25]] and results[2]==[[10,30]]
        else:
            assert all(r['sequence']==i and r['ticker']=='MOCK' for i,r in enumerate(results))
    # The legacy masker can emit part of the synthetic last name when fallback splits this line.
    long_text='!'*4084+'Иван Петров'
    bad=json.dumps({'trace.id':'00112233445566778899aabbccddeeff','ticker':'MOCK','sequence':90,
                    'message':long_text},ensure_ascii=False,separators=(',',':')).encode()+b'\n'
    rejected=subprocess.run(cmd+['mixed','fast',str(root/'package')],input=bad,capture_output=True)
    assert rejected.returncode==2 and not rejected.stdout
    with tempfile.TemporaryDirectory() as t:
        folder=Path(t)/'package'
        shutil.copytree(root/'package',folder)
        path=folder/'AG-RuFIFIO-News.bin'
        data=bytearray(path.read_bytes())
        data[100]^=1
        path.write_bytes(data)
        result=subprocess.run(cmd+['detect','fast',str(folder)],input=b'',cwd=t,capture_output=True)
        assert result.returncode and b'Base, cutoffs and veto policy must match' in result.stderr
    print('Synthetic checks and compatibility guard PASS')

if __name__=='__main__':
    verify(Path(__file__).resolve().parent)
