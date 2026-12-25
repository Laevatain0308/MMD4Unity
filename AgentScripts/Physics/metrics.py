"""Evaluate both results in the same PMX/Bullet constraint coordinate system."""
from trial import load, Path, np

def matrix(q):
    x,y,z,w=np.moveaxis(q,-1,0)
    return np.stack([1-2*(y*y+z*z),2*(x*y-w*z),2*(x*z+w*y),
                     2*(x*y+w*z),1-2*(x*x+z*z),2*(y*z-w*x),
                     2*(x*z-w*y),2*(y*z+w*x),1-2*(x*x+y*y)],-1).reshape(q.shape[:-1]+(3,3))

def tr(m): return m.swapaxes(-1,-2)
def apply(m,v): return (m@v[...,None])[...,0]
def norm(v): return np.linalg.norm(v,axis=-1)

def limits(r,j,y):
    def frame(k):
        idx=j[:,k].view('<i4')
        rot=matrix(y[:,idx,3:])@tr(matrix(r[idx,3:7]))
        return y[:,idx,:3]+apply(rot,j[:,:3]-r[idx,:3]),rot@matrix(j[:,3:7])
    a,ra=frame(7)
    b,rb=frame(8)
    dp=apply(tr(ra),b-a)
    m=tr(rb)@ra
    ang=np.stack([np.arctan2(-m[...,1,2],m[...,2,2]),np.arcsin(np.clip(m[...,0,2],-1,1)),
                  np.arctan2(-m[...,0,1],m[...,0,0])],axis=-1)
    d=np.concatenate([dp,ang],-1)
    lo,hi=j[:,9:15],j[:,15:21]
    v=np.where(lo>hi,0,np.maximum(d-hi,lo-d).clip(min=0))
    return np.stack([norm(v[:,:,:3]),np.degrees(norm(v[:,:,3:]))],-1)

def report(path):
    r,j,x=load(path)
    moving=r[:,7].view('i4')!=0
    traces=[]
    for engine in ['bullet','jolt']:
        y=np.fromfile(path.with_suffix('.'+engine),'<f4').reshape(x.shape)
        traces.append(y[:,moving,:3])
        v=np.concatenate([limits(r,j,y[i:i+60]) for i in range(0,len(y),60)])
        dp=norm(y[:,moving,:3]-x[:,moving,:3])
        kin=norm(y[:,~moving,:3]-x[:,~moving,:3]).max()
        print(path.stem[:4],path.stem[33:37],engine,'L95/99/max',np.percentile(v[:,:,0],[95,99,100]),
              'A95/99/max',np.percentile(v[:,:,1],[95,99,100]),'travel95',np.percentile(dp,95),'kinMax',kin)
    diff=norm(traces[0]-traces[1])
    print('distance median/95/max',np.percentile(diff,[50,95,100]),'peak mean frame',diff.mean(1).argmax())

if __name__=='__main__':
    for path in sorted(Path('Temp/MmdPhysics').glob('*.input')): report(path)
