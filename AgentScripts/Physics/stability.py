"""Hold the last pose after three forward/backward traversals, without resetting."""
import ctypes as c
import sys
from trial import load, Path, np
from metrics import norm,limits

def stress(lib,path,kind):
    r,j,x=load(path)
    moving=r[:,7].view('i4')!=0
    rate=2 if kind==4 else 1
    if rate==2:
        targets=np.empty((2*len(x)-1,len(r),7),dtype=x.dtype)
        targets[::2]=x
        targets[1::2]=(x[1:]+x[:-1])*.5
        a,b=x[:-1,:,3:],x[1:,:,3:]
        mid=a+np.where((a*b).sum(-1,keepdims=True)<0,-b,b)
        targets[1::2,:,3:]=mid/np.linalg.norm(mid,axis=-1,keepdims=True)
        x=targets
    w=lib.trial_create(kind,len(r),r.ctypes.data,len(j),j.ctypes.data,x.ctypes.data)
    if not w: raise RuntimeError('init')
    last=np.empty((600*rate,len(r),7),dtype='<f4')
    out=np.empty_like(x[0])
    peak=0.
    try:
        path_ticks=list(range(1,len(x)))+list(range(len(x)-2,-1,-1))
        for t in [0]*(60*rate)+path_ticks*3:
            if not lib.trial_step(w,x[t].ctypes.data,out.ctypes.data): raise RuntimeError('step')
            if not np.isfinite(out).all(): raise ArithmeticError('diverged')
            peak=max(peak,np.max(norm(out[:,:3]-x[t,:,:3])))
        for sample in last:
            if not lib.trial_step(w,x[0].ctypes.data,sample.ctypes.data): raise RuntimeError('hold')
        if not np.isfinite(last).all(): raise ArithmeticError('diverged')
    finally:
        lib.trial_delete(w)
    speed=norm(np.diff(last[-120*rate-1:,moving,:3],axis=0))*60*rate
    print(path.stem[:4],path.stem[33:37],('bullet','jolt','noWarm','position6','hz120','velocity20','baumgarte05','noSprings')[kind],'peak',peak,
          'holdSpeed95/99',np.percentile(speed,[95,99]),'holdLimit95',
          np.percentile(limits(r,j,last[-60*rate:]),95,axis=(0,1)),flush=True)

if __name__=='__main__':
    lib=c.CDLL(str(Path(sys.argv[1]).resolve()))
    ptr=c.c_void_p
    lib.trial_create.argtypes=[c.c_int,c.c_int,ptr,c.c_int,ptr,ptr]
    lib.trial_create.restype=ptr
    lib.trial_step.argtypes=[ptr,ptr,ptr]
    lib.trial_step.restype=c.c_int
    lib.trial_delete.argtypes=[ptr]
    lib.trial_delete.restype=None
    for path in sorted(Path('Temp/MmdPhysics').glob('*.input')):
        for kind in (map(int,sys.argv[2:]) if len(sys.argv)>2 else (0,1)): stress(lib,path,kind)
