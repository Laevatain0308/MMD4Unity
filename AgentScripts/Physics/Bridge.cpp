// Trial ABI. Positions in PMX units; orientations XYZW. Single calling thread.
#include <Jolt/Jolt.h>
#include <Jolt/RegisterTypes.h>
#include <Jolt/Core/Factory.h>
#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Core/JobSystemSingleThreaded.h>
#include <Jolt/Physics/PhysicsSystem.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/GroupFilterTable.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>
#include "BulletWorld.h"

namespace trial {
using namespace JPH;
struct Layers final: BroadPhaseLayerInterface, ObjectVsBroadPhaseLayerFilter, ObjectLayerPairFilter {
    uint GetNumBroadPhaseLayers() const override { return 1; }
    BroadPhaseLayer GetBroadPhaseLayer(ObjectLayer) const override { return BroadPhaseLayer(0); }
    bool ShouldCollide(ObjectLayer a,BroadPhaseLayer) const override { return true; }
    bool ShouldCollide(ObjectLayer a,ObjectLayer b) const override { return a || b; }
};
static Vec3 pos(const Pose &p) { return Vec3(p.x,p.y,p.z); }
static Quat rot(const Pose &p) { return Quat(p.qx,p.qy,p.qz,p.qw).Normalized(); }
static float drag(float d,float dt) { return (1-std::pow(1-d,dt))/dt; }

struct Jolt final:Backend {
    Layers layers;
    TempAllocatorImplWithMallocFallback allocator{16<<20};
    JobSystemSingleThreaded jobs{cMaxPhysicsJobs};
    PhysicsSystem world;
    std::vector<Body*> bodies;
    std::vector<Constraint*> links;
    const float interval;
    Jolt(int config,int n,const Rigid *r,int nj,const Joint *j,const Pose *initial):interval(config==4?dt/2:dt) {
        world.Init(n+16,0,16384,8192,layers,layers,layers);
        world.SetGravity(Vec3(0,-98,0));
        auto settings=world.GetPhysicsSettings();
        settings.mNumVelocitySteps=config==5?20:10;
        settings.mNumPositionSteps=config==3?6:2;
        settings.mConstraintWarmStart=config!=2;
        if(config==6) settings.mBaumgarte=.05f;
        world.SetPhysicsSettings(settings);
        auto &bi=world.GetBodyInterface();
        Ref<GroupFilterTable> table=new GroupFilterTable(n);
        for(int i=0;i<n;i++) for(int k=0;k<i;k++)
            if(!(r[i].mask&(1<<r[k].group)) || !(r[k].mask&(1<<r[i].group))) table->DisableCollision(i,k);
        for(int i=0;i<n;i++) {
            auto &a=r[i];
            RefConst<Shape> shape;
            if(!a.shape) shape=new SphereShape(a.x);
            else if(a.shape==1) shape=new BoxShape(Vec3(a.x,a.y,a.z),0);
            else shape=new CapsuleShape(.5f*a.y,a.x);
            BodyCreationSettings s(shape,pos(a.rest),rot(a.rest),
                a.mode?EMotionType::Dynamic:EMotionType::Kinematic,a.mode?1:0);
            s.mLinearDamping=drag(a.linear,interval);
            s.mAngularDamping=drag(a.angular,interval);
            s.mFriction=a.friction;
            s.mRestitution=a.bounce;
            s.mAllowSleeping=false;
            s.mCollisionGroup=CollisionGroup(table,0,i);
            if(a.mode) {
                s.mOverrideMassProperties=EOverrideMassProperties::CalculateInertia;
                s.mMassPropertiesOverride.mMass=a.mass;
            }
            auto b=bi.CreateBody(s);
            bodies.push_back(b);
            bi.AddBody(b->GetID(),EActivation::Activate);
        }
        for(int i=0;i<nj;i++) {
            auto &l=j[i];
            SixDOFConstraintSettings s;
            s.mSwingType=ESwingType::Pyramid;
            s.mPosition1=s.mPosition2=pos(l.rest);
            s.mAxisX1=s.mAxisX2=rot(l.rest)*Vec3::sAxisX();
            s.mAxisY1=s.mAxisY2=rot(l.rest)*Vec3::sAxisY();
            // Bullet 2.75 decomposes transpose(A^-1 B). Jolt measures B
            // relative to A. A nonzero locked XYZ triple needs a frame offset.
            if(l.lo[3]==l.hi[3] && l.lo[4]==l.hi[4] && l.lo[5]==l.hi[5]) {
                auto frame=rot(l.rest)*Quat::sRotation(Vec3::sAxisX(),l.lo[3])*
                    Quat::sRotation(Vec3::sAxisY(),l.lo[4])*Quat::sRotation(Vec3::sAxisZ(),l.lo[5]);
                s.mAxisX2=frame*Vec3::sAxisX();
                s.mAxisY2=frame*Vec3::sAxisY();
            }
            using Axis=SixDOFConstraintSettings::EAxis;
            for(int k=0;k<6;k++) {
                if(l.lo[k]==l.hi[k]) s.MakeFixedAxis(Axis(k));
                else if(l.lo[k]<l.hi[k]) s.SetLimitedAxis(Axis(k),k<3?l.lo[k]:-l.hi[k],k<3?l.hi[k]:-l.lo[k]);
                if(l.spring[k]>0) s.mMotorSettings[k].mSpringSettings=
                    SpringSettings(ESpringMode::StiffnessAndDamping,l.spring[k],0);
            }
            auto c=static_cast<SixDOFConstraint*>(s.Create(*bodies[l.a],*bodies[l.b]));
            for(int k=0;k<6;k++)
                if(config!=7 && l.spring[k]>0 && l.lo[k]!=l.hi[k]) c->SetMotorState(Axis(k),EMotorState::Position);
            world.AddConstraint(c);
            links.push_back(c);
        }
        for(int i=0;i<n;i++) bi.SetPositionAndRotation(bodies[i]->GetID(),pos(initial[i]),rot(initial[i]),EActivation::Activate);
    }
    ~Jolt() override {
        for(auto c:links) world.RemoveConstraint(c);
        auto &bi=world.GetBodyInterface();
        for(auto b:bodies) {
            auto id=b->GetID();
            bi.RemoveBody(id);
            bi.DestroyBody(id);
        }
    }
    bool step(const Pose *in,Pose *out) override {
        for(size_t i=0;i<bodies.size();i++)
            if(bodies[i]->IsKinematic()) world.GetBodyInterface().MoveKinematic(bodies[i]->GetID(),pos(in[i]),rot(in[i]),interval);
        if(world.Update(interval,1,&allocator,&jobs)!=EPhysicsUpdateError::None) return false;
        for(auto b:bodies) {
            auto p=b->GetPosition(); auto q=b->GetRotation();
            *out++={p.GetX(),p.GetY(),p.GetZ(),q.GetX(),q.GetY(),q.GetZ(),q.GetW()};
        }
        return true;
    }
};
struct Init {
    Init() { RegisterDefaultAllocator(); Factory::sInstance=new Factory(); RegisterTypes(); }
    ~Init() { UnregisterTypes(); delete Factory::sInstance; Factory::sInstance=nullptr; }
};
}
API Backend *trial_create(int kind,int count,const Rigid *r,int nj,const Joint *j,const Pose *initial) {
    if(!kind) return new Bullet(count,r,nj,j,initial);
    static trial::Init init;
    return new trial::Jolt(kind,count,r,nj,j,initial);
}
API int trial_step(Backend *world,const Pose *targets,Pose *result) { return world->step(targets,result); }
API void trial_delete(Backend *world) { delete world; }
