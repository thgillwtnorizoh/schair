"""Prints the header and frame statistics of .osr replay files (public format). Usage: python -I osr_info.py <file.osr>...
       python -I osr_info.py --dump <file.osr> <out.txt>   (first line: header values, second: frames as stored, third: health curve)"""
import sys, struct, lzma, collections
def read(path):
    b=open(path,'rb').read(); p=0
    def u(f):
        nonlocal p; v=struct.unpack_from('<'+f,b,p); p+=struct.calcsize('<'+f); return v[0] if len(v)==1 else v
    def s():
        nonlocal p
        if u('B')==0: return ''
        n=k=0
        while True:
            c=u('B'); n|=(c&127)<<k; k+=7
            if c<128: break
        p+=n; return b[p-n:p].decode('utf8','replace')
    r=dict(mode=u('B'),version=u('i'),map=s(),player=s(),hash=s(),n300=u('H'),n100=u('H'),n50=u('H'),geki=u('H'),katu=u('H'),miss=u('H'),score=u('i'),combo=u('H'),perfect=u('B'),mods=u('i'),life=s(),stamp=u('q'))
    n=u('i'); d=lzma.decompress(b[p:p+n]).decode() if n>0 else ''
    r['raw']=d
    r['frames']=[(int(a),float(x),float(y),int(k)) for a,x,y,k in (q.split('|') for q in d.split(',') if q)]
    return r
if __name__=='__main__':
    if sys.argv[1]=='--dump':
        r=read(sys.argv[2]); open(sys.argv[3],'w',encoding='ascii',newline='\n').write(' '.join(f'{k}={r[k]}' for k in 'mods n300 n100 n50 miss geki katu score combo'.split())+'\n'+r['raw']+'\n'+r['life']+'\n'); sys.exit()
    for f in sys.argv[1:]:
        r=read(f); fr=r.pop('frames'); r.pop('life'); r.pop('raw'); r.pop('hash'); print(f.split('/')[-1][:60], {k:v for k,v in r.items() if k not in('player','stamp')}); 
        print('   frames',len(fr),'first',fr[:4],'last',fr[-2:],'common steps',collections.Counter(q[0] for q in fr).most_common(4))
