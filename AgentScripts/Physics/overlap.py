"""Conservative penetration proxy: dynamic centers inside collidable animated shapes."""
from metrics import load, matrix, apply, tr, norm, np, Path

def penetration(r,y):
    mode,shape,group,mask=r[:,7:11].view('<i4').T
    ids=np.flatnonzero(mode)
    count=np.zeros((len(y),len(ids)),np.float32)
    eligible=set()
    for i in np.flatnonzero(mode==0):
        allowed=((mask[ids]&(1<<group[i]))!=0) & ((mask[i]&(1<<group[ids]))!=0)
        if not allowed.any(): continue
        eligible.update(ids[allowed])
        delta=y[:,ids[allowed],:3]-y[:,i,None,:3]
        if shape[i]!=0:
            delta=apply(tr(matrix(y[:,i,3:]))[:,None],delta)
        size=r[i,11:14]
        if shape[i]==1:
            depth=np.min(size-np.abs(delta),axis=-1)
        else:
            if shape[i]==2:
                h=.5*size[1]
                delta[:,:,1]-=np.clip(delta[:,:,1],-h,h)
            depth=size[0]-norm(delta)
        count[:,allowed]=np.maximum(count[:,allowed],depth)
    return len(eligible),np.mean((count>1e-4).sum(axis=1)),count.max()

if __name__=='__main__':
    for path in sorted(Path('Temp/MmdPhysics').glob('*.input')):
        r,j,x=load(path)
        for kind in ['bullet','jolt']:
            y=np.fromfile(path.with_suffix('.'+kind),'<f4').reshape(x.shape)
            print(path.stem[:4],path.stem[33:37],kind,'eligible/mean/maxDepth',penetration(r,y),flush=True)
