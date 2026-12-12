"""Replay both name orders in the frozen Next 62 feature space."""
from common63 import LEAVES, probe
from comma62 import proposals
def candidates(rows,hits,tag):
    """Use a normalized shadow string only for scoring. Preserve original offsets in every case."""
    items=[]
    probes={}
    for i,(r,h) in enumerate(zip(rows,hits,strict=True)):
        if r['panel'] in LEAVES:continue
        text=r['text']
        for a,b,f in proposals(text,h):
            value=text[a:b]
            plain=' '.join(value.replace(',',' ').split())
            if ',' in value:
                left,right=value.split(',',1)
                reverse=right.strip()+' '+left.strip()
            else:
                w=plain.split()
                reverse=' '.join(w[1:]+w[:1])
            for v in (plain,reverse):
                if v not in probes:probes[v]=len(probes)
            items.append((i,a,b,f,probes[plain],probes[reverse]))
    evidence=probe(tag,[(s,False) for s in probes])
    lengths=list(map(len,probes))
    selected=[]
    for i,a,b,f,x,y in items:
        for name,j in [('straight',x),('reverse',y)]:
            v=evidence[j]
            f[name+'_score']=v['score'] if v['score'] is not None else -20.
            f[name+'_votes']=v['votes']
            f[name+'_hit']=int((0,lengths[j]) in v['spans'])
        selected.append((i,a,b,f))
    return selected
