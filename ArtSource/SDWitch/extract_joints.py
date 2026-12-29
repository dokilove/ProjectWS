# SD 유니티짱(Marie)의 팔꿈치·무릎 주변 메시를 뽑아 joints_unitychan.json 으로 저장
# (c) Unity Technologies Japan/UCL - 유니티짱 라이선스가 적용되는 파생 데이터
import bpy,sys,json
import numpy as np
bpy.ops.wm.read_factory_settings(use_empty=True); bpy.ops.import_scene.fbx(filepath=sys.argv[-2]); out=sys.argv[-1]
M=[o for o in bpy.data.objects if o.type=='MESH']; zz=[(o.matrix_world@v.co).z for o in M for v in o.data.vertices]; z0=min(zz); K=501/(max(zz)-z0)
o=[o for o in M if 'body' in o.name][0]; V=np.array([o.matrix_world@v.co for v in o.data.vertices])*K; V[:,2]-=z0*K
key={}; ix=[key.setdefault(tuple(p),len(key)) for p in V.round(2)]; W=np.array(list(key)); F=[[ix[i] for i in p.vertices] for p in o.data.polygons]; F=[f for f in F if len(set(f))>2]
a=np.array([36,0,292.]); d=np.array([122,0,219.])-a; d/=np.linalg.norm(d); t=(W-a)@d; r=np.linalg.norm(W-a-t[:,None]*d,axis=1)
def take(ok,name):
    G=[f for f in F if all(ok[i] for i in f)]; nb={}
    for f in G:
        for i in f: nb.setdefault(i,set()).update(f)
    best=[]; seen=set()
    for s in nb:
        if s in seen: continue
        st=[s]; c=set()
        while st:
            i=st.pop()
            if i not in c: c.add(i); st+=nb[i]-c
        seen|=c
        if len(c)>len(best): best=c
    G=[f for f in G if f[0] in best]; ids=sorted(best); m={i:k for k,i in enumerate(ids)}; P=W[ids]; print('J',name,len(ids),'faces',len(G),'tris',sum(len(f)-2 for f in G),P.min(0),P.max(0)); return {'V':P.tolist(),'F':[[m[i] for i in f] for f in G]}
# 얼굴 윤곽 실측: 축(0,5) 둘레의 각도 x 높이별 반지름 표. 눈구멍은 주변 값으로 메움
from mathutils import Vector
from mathutils.bvhtree import BVHTree
fo=[o for o in M if 'face' in o.name.lower()][0]; FVs=[Vector((p.x*K,p.y*K,(p.z-z0)*K)) for p in (fo.matrix_world@v.co for v in fo.data.vertices)]; BT=BVHTree.FromPolygons(FVs,[list(p.vertices) for p in fo.data.polygons])
TH=list(range(0,93,3)); ZS=[312+1.5*i for i in range(73)]; R=np.full((len(TH),len(ZS)),np.nan)
for i,th in enumerate(TH):
    s,c=np.sin(np.radians(max(th,.1))),np.cos(np.radians(th))
    for j,z in enumerate(ZS):
        h=BT.ray_cast(Vector((150*s,5-150*c,z)),Vector((-s,c,0)))[0]
        if h is not None: R[i,j]=np.hypot(h.x,h.y-5)
eye=np.zeros(R.shape,bool)
for i,th in enumerate(TH):
    for j,z in enumerate(ZS):
        x=58*np.sin(np.radians(th)); eye[i,j]=((x-34)/25)**2+((z-367)/25)**2<1
low=[]
for i in range(len(TH)):
    j=ZS.index(357.0)   # 볼 높이에서 아래로 내려가며 턱선을 찾음
    while j>0 and np.isfinite(R[i,j-1]) and (R[i,j-1]>33 and R[i,j]-R[i,j-1]<9 or eye[i,j-1]): j-=1
    low.append(ZS[j]); R[i,:j]=R[i,j]
R[eye]=np.nan; G=np.where(np.isfinite(R),R,55.)
for _ in range(3000):
    Q=np.pad(G,1,mode='edge'); A=(Q[2:,1:-1]+Q[:-2,1:-1]+Q[1:-1,2:]+Q[1:-1,:-2])/4; G=np.where(np.isfinite(R),R,A)
print('J low',[round(float(l),1) for l in low]); print('J mid',G[0].round(1).tolist())
json.dump({'face':{'th':TH,'z':ZS,'r':G.round(2).tolist(),'low':low},'leg':take((W[:,0]>15)&(W[:,2]>38)&(W[:,2]<137),'leg'),'arm':take((t>8)&(t<90)&(r<27),'arm')},open(out,'w'))
