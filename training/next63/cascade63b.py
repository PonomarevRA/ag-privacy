"""Isolated Next 63 batch adapter. Use only decoded texts and routing flags at inference."""
from collections import defaultdict
import struct
from common63 import BASE, M, probe, read
from pair63 import candidates
from boundary63b import refine
import org63

RETAIN = BASE
ALL_MODEL = M / "next63.json"

def expand(hits,extras):
    """Keep earlier coverage. Replace only contained hits, never join two separate confirmed people."""
    result=list(hits)
    for margin,a,b in sorted(extras,reverse=True):
        overlaps=[(i,j) for i,j in result if i<b and j>a]
        if len(overlaps)>1 or any(i<a or j>b for i,j in overlaps):continue
        if overlaps:result.remove(overlaps[0])
        result.append((a,b))
    return sorted(result)

def decide(items,raw,score,config):
    """Merge above-threshold predictions after requiring detector support for plain expansions."""
    proposals_by_row=defaultdict(list)
    for (i,a,b,f),s in zip(items,score,strict=True):
        if f['exact_hit']:continue
        if not f['comma'] and not (f['reverse_hit'] or f['straight_hit']):continue
        threshold=config['comma' if f['comma'] else 'plain']
        if s>=threshold:proposals_by_row[i].append((s-threshold,a,b))
    spans=list(raw)
    for i,extra in proposals_by_row.items():spans[i]=expand(raw[i],extra)
    return spans

def score_window(features, config):
    """Evaluate the exported trees with the same float32 feature rounding as training."""
    score = config['bias']
    for tree in config['trees']:
        node = tree[0]
        while node[0] >= 0:
            feature, cut, left, right, _ = node
            value = features.get(config['names'][feature], 0.)
            value = struct.unpack('f', struct.pack('f', value))[0]
            node = tree[left if value <= cut else right]
        score += node[4]
    return score


def context(records):
    """Replay the baseline then hand the same candidates to the new boundary policy."""
    raw=[[] for _ in records]
    ids=[i for i,(_,leaf) in enumerate(records) if not leaf]
    if ids:
        hits=probe("plain",[records[i] for i in ids])
        for i,v in zip(ids,hits,strict=True):raw[i]=v["spans"]
    rows=[dict(text=text,panel='leaf' if leaf else 'prose') for text,leaf in records]
    items=candidates(rows,raw,'permutations')
    if not items:return raw,raw
    cfg = read(M / 'window4.json')
    scores = [score_window(features, cfg) for _, _, _, features in items]
    base=decide(items,raw,scores,cfg)
    groups=defaultdict(list)
    for (i,a,b,f),s in zip(items,scores,strict=True):
        groups[i].append((a,b,f,s))
    result=list(base)
    for i,group in groups.items():
        result[i]=refine(records[i][0],raw[i],base[i],group)
    return base,result

def apply_org(records,hits,skip):
    """Classify only predicted candidates. A native early acceptance skips this expert too."""
    output=[]
    removed=0
    for i,((text,_),spans) in enumerate(zip(records,hits,strict=True)):
        if not spans or i in skip:
            output.append(spans)
            continue
        scores=org63.scores([text[a:b] for a,b in spans])
        keep=[h for h,s in zip(spans,scores,strict=True) if s<org63.CUT]
        output.append(keep)
        removed+=len(spans)-len(keep)
    return output,removed

def route(records,plain,model,early):
    """Use native detector votes before computing expensive JSON features or recovering missing hits."""
    ids=[i for i,(_,leaf) in enumerate(records) if leaf]
    out=list(plain)
    skip=set()
    if ids:
        result=probe('values',[records[i] for i in ids],'early' if early else 'paired',model)
        for i,v in zip(ids,result,strict=True):
            out[i]=v['spans']
            if v['early']:skip.add(i)
    return out,skip

def predict(records, model=RETAIN, early=True, org=True):
    """Return Unicode spans for one offline batch of (text, is_leaf) pairs. Retain is the default."""
    _,refined=context(records)
    hits,skip=route(records,refined,model,early)
    return apply_org(records,hits,skip)[0] if org else hits
