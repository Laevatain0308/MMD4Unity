// C ABI for the Unity player. Only the managed owner of a world can advance it.
// Bullet 2.75 has global allocator counters. Serialize calls across characters.
#include "BulletWorld.h"
#include <mutex>
static std::mutex gate;

API int mmd_abi() { return 27501; }

API Bullet *mmd_create(int n,const Rigid *r,int m,const Joint *j,const Pose *initial) {
    if(!r || !initial || n<=0 || m<0 || (m && !j)) return nullptr;
    for(int i=0;i<m;i++)
        if(j[i].a<0 || j[i].a>=n || j[i].b<0 || j[i].b>=n || j[i].a==j[i].b) return nullptr;
    std::lock_guard<std::mutex> lock(gate);
    return new Bullet(n,r,m,j,initial);
}

API int mmd_step(Bullet *w,int n,const Pose *in,Pose *out) {
    if(!w || !in || !out || w->bodies.size()!=size_t(n)) return 0;
    std::lock_guard<std::mutex> lock(gate);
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
    std::lock_guard<std::mutex> lock(gate);
    auto body=w->bodies[i];
    if(body->isStaticOrKinematicObject()) return;
    btVector3 v(x,y,z),t(a,b,c);
    auto &basis=body->getWorldTransform().getBasis();
    body->applyCentralImpulse(local?basis*v:v);
    body->applyTorqueImpulse(local?basis*t:t);
}

API void mmd_destroy(Bullet *w) {
    std::lock_guard<std::mutex> lock(gate);
    delete w;
}
