// C ABI for the Unity player. Only the managed owner of a world can advance it.
// Independent Bullet 2.75 worlds are thread-safe (built with BT_NO_PROFILE and
// thread-local/atomic/removed global debug counters), so no global lock is needed.
#include "BulletWorld.h"
#include "BulletCheckpoint.h"

API int mmd_abi() { return 27502; }

API Bullet *mmd_create(int n,const Rigid *r,int m,const Joint *j,const Pose *initial) {
    if(!r || !initial || n<=0 || m<0 || (m && !j)) return nullptr;
    for(int i=0;i<m;i++)
        if(j[i].a<0 || j[i].a>=n || j[i].b<0 || j[i].b>=n || j[i].a==j[i].b) return nullptr;
    return new Bullet(n,r,m,j,initial);
}

API int mmd_step(Bullet *w,int n,const Pose *in,Pose *out) {
    if(!w || !in || !out || w->bodies.size()!=size_t(n)) return 0;
    w->step(in,out);
    for(int i=0;i<n;i++) {
        const Pose &p=out[i];
        if(!std::isfinite(p.x) || !std::isfinite(p.y) || !std::isfinite(p.z) ||
           !std::isfinite(p.qx) || !std::isfinite(p.qy) || !std::isfinite(p.qz) || !std::isfinite(p.qw)) return 0;
    }
    return 1;
}

API void mmd_impulse(Bullet *w,int i,int local,float x,float y,float z,float a,float b,float c) {
    if(!w || i<0 || size_t(i)>=w->bodies.size()) return;
    auto body=w->bodies[i];
    if(body->isStaticOrKinematicObject()) return;
    btVector3 v(x,y,z),t(a,b,c);
    auto &basis=body->getWorldTransform().getBasis();
    body->applyCentralImpulse(local?basis*v:v);
    body->applyTorqueImpulse(local?basis*t:t);
}

API int mmd_checkpoint_capture(Bullet *w) {
    if(!w) return 0;
    if(!mmd_ckpt::serialize(*w,w->checkpointScratch)) {
        w->checkpointScratch.clear();
        return 0;
    }
    return (int)w->checkpointScratch.size();
}

API int mmd_checkpoint_read(Bullet *w,void *buffer,int capacity) {
    if(!w || !buffer || capacity<=0 || w->checkpointScratch.empty()) return 0;
    int size=(int)w->checkpointScratch.size();
    if(capacity<size) return 0;
    std::memcpy(buffer,w->checkpointScratch.data(),(size_t)size);
    w->checkpointScratch.clear();
    return size;
}

API int mmd_checkpoint_load(Bullet *w,const void *buffer,int size,Pose *out) {
    if(!w || !buffer || size<=0) return 0;
    return mmd_ckpt::deserialize(*w,static_cast<const uint8_t*>(buffer),(size_t)size,out) ? 1 : 0;
}

API void mmd_destroy(Bullet *w) {
    delete w;
}
