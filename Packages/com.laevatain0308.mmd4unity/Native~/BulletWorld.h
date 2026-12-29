#pragma once
#include <btBulletDynamicsCommon.h>
#include <BulletDynamics/ConstraintSolver/btGeneric6DofSpringConstraint.h>
#include <vector>
#include <cstdint>
#include <algorithm>
#include <cmath>

#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif

struct Pose { float x,y,z,qx,qy,qz,qw; };
struct Rigid {
    Pose rest;
    int mode, shape, group, mask;
    float x,y,z,mass,linear,angular,bounce,friction;
};
struct Joint {
    Pose rest;
    int a,b;
    float lo[6],hi[6],spring[6];
};
static_assert(sizeof(Pose)==28 && sizeof(Rigid)==76 && sizeof(Joint)==108);
constexpr float dt=1.f/60;
struct Backend {
    virtual ~Backend()=default;
    virtual bool step(const Pose *targets,Pose *result)=0;
};

static btTransform bt(const Pose &p) {
    return btTransform(btQuaternion(p.qx,p.qy,p.qz,p.qw),btVector3(p.x,p.y,p.z));
}
struct Bullet final:Backend {
    btDefaultCollisionConfiguration config;
    btCollisionDispatcher dispatcher{&config};
    btDbvtBroadphase broad;
    btSequentialImpulseConstraintSolver solver;
    btDiscreteDynamicsWorld world{&dispatcher,&broad,&solver,&config};
    std::vector<btRigidBody*> bodies;
    std::vector<uint8_t> checkpointScratch;
    Bullet(int count,const Rigid *r,int nj,const Joint *j,const Pose *initial) {
        world.setGravity(btVector3(0,-98,0));
        world.getSolverInfo().m_numIterations=10;
        for(int i=0;i<count;i++) {
            auto &a=r[i];
            btCollisionShape *shape;
            if(!a.shape) shape=new btSphereShape(a.x);
            else if(a.shape==1) shape=new btBoxShape(btVector3(a.x,a.y,a.z));
            else shape=new btCapsuleShape(a.x,a.y);
            btVector3 inertia(0,0,0);
            if(a.mode) shape->calculateLocalInertia(a.mass,inertia);
            auto b=new btRigidBody(a.mode?a.mass:0,nullptr,shape,inertia);
            b->setWorldTransform(bt(a.rest));
            b->setDamping(a.linear,a.angular);
            b->setFriction(a.friction);
            b->setRestitution(a.bounce);
            if(!a.mode) b->setCollisionFlags(btCollisionObject::CF_KINEMATIC_OBJECT);
            b->setActivationState(DISABLE_DEACTIVATION);
            world.addRigidBody(b,1<<a.group,a.mask);
            bodies.push_back(b);
        }
        for(int i=0;i<nj;i++) {
            auto &l=j[i];
            auto a=bodies[l.a],b=bodies[l.b];
            auto f=bt(l.rest);
            auto c=new btGeneric6DofSpringConstraint(*a,*b,a->getWorldTransform().inverse()*f,
                b->getWorldTransform().inverse()*f,true);
            for(int k=0;k<6;k++) {
                c->setLimit(k,l.lo[k],l.hi[k]);
                if(l.spring[k]>0 && l.lo[k]!=l.hi[k]) {
                    c->enableSpring(k,true);
                    c->setStiffness(k,l.spring[k]);
                }
            }
            world.addConstraint(c,false);
        }
        for(int i=0;i<count;i++) {
            bodies[i]->setCenterOfMassTransform(bt(initial[i]));
            bodies[i]->setInterpolationWorldTransform(bt(initial[i]));
        }
    }
    ~Bullet() override {
        while(world.getNumConstraints()) {
            auto c=world.getConstraint(0);
            world.removeConstraint(c);
            delete c;
        }
        for(auto b:bodies) {
            world.removeRigidBody(b);
            delete b->getCollisionShape();
            delete b;
        }
    }
    bool step(const Pose *in,Pose *out) override {
        for(size_t i=0;i<bodies.size();i++)
            if(bodies[i]->isKinematicObject()) bodies[i]->setWorldTransform(bt(in[i]));
        world.stepSimulation(dt,0);
        for(auto b:bodies) {
            auto t=b->getWorldTransform();
            auto p=t.getOrigin(); auto q=t.getRotation();
            *out++={p.x(),p.y(),p.z(),q.x(),q.y(),q.z(),q.w()};
        }
        return true;
    }
};

