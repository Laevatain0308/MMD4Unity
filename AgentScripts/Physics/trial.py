"""Run with Python 3 + NumPy against the local, trusted Unity trial fixture."""
import ctypes as c
from pathlib import Path
import sys
import time
import numpy as np

def load(path):
    with path.open('rb') as f:
        n,m,frames=map(int,np.fromfile(f,'<i4',3))
        bodies=np.fromfile(f,'<f4',19*n).reshape(n,19)
        joints=np.fromfile(f,'<f4',27*m).reshape(m,27)
        inputs=np.fromfile(f,'<f4').reshape(frames,n,7)
    ids=joints[:,7:9].view('<i4')
    if not (0<n<10000 and 0<m<50000 and frames>60 and ids.min()>=0 and ids.max()<n):
        raise ValueError(path)
    return bodies,joints,inputs

def run(lib,path,rounds):
    r,j,x=load(path)
    n=len(r)
    times={0:[],1:[]}
    for rep in range(rounds):
        for kind in ([0,1] if rep%2==0 else [1,0]):
            name=('bullet','jolt')[kind]
            y=np.empty_like(x)
            start=time.perf_counter_ns()
            w=lib.trial_create(kind,n,r.ctypes.data,len(j),j.ctypes.data,x.ctypes.data)
            if not w: raise RuntimeError(name)
            init=(time.perf_counter_ns()-start)/1e6
            costs=[]
            try:
                # Hold initial pose for 60 fixed substeps, then sample the full Timeline.
                for frame in range(-59,len(x)):
                    k=max(frame,0)
                    src=x.ctypes.data+k*x.strides[0]
                    dst=y.ctypes.data+k*y.strides[0]
                    a=time.perf_counter_ns()
                    ok=lib.trial_step(w,src,dst)
                    elapsed=time.perf_counter_ns()-a
                    if not ok: raise RuntimeError((path,name,frame))
                    if frame>0: costs.append(elapsed/1e6)
            finally:
                lib.trial_delete(w)
            if not np.isfinite(y).all() or np.max(abs(np.linalg.norm(y[:,:,3:],axis=-1)-1))>.001:
                raise ArithmeticError(name)
            out=path.with_suffix('.'+name)
            if rep==0: y.tofile(out)
            elif out.read_bytes()!=y.tobytes(): raise ArithmeticError('Nonrepeatable '+name)
            times[kind].extend(costs)
            print(path.stem[:4],path.stem[33:37],rep,name,'init %.3f median %.3f p95 %.3f'%(init,*np.percentile(costs,[50,95])),flush=True)
    for kind in times:
        print('total',path.stem[:4],path.stem[33:37],('bullet','jolt')[kind],np.percentile(times[kind],[50,95,99]),flush=True)

if __name__=='__main__':
    lib=c.CDLL(str(Path(sys.argv[1]).resolve()))
    ptr=c.c_void_p
    lib.trial_create.argtypes=[c.c_int,c.c_int,ptr,c.c_int,ptr,ptr]
    lib.trial_create.restype=ptr
    lib.trial_step.argtypes=[ptr,ptr,ptr]
    lib.trial_step.restype=c.c_int
    lib.trial_delete.argtypes=[ptr]
    lib.trial_delete.restype=None
    paths=sorted(Path('Temp/MmdPhysics').glob('*.input'))
    if not paths: raise FileNotFoundError('Run MmdPhysicsTrial.Export first')
    for p in paths: run(lib,p,int(sys.argv[2]) if len(sys.argv)>2 else 4)
