# 3면도 기준 SD 캐릭터 생성 스크립트 (Blender 3.3+)
# blender -b --factory-startup -P build_character.py -- <CharBase.fbx> <출력 폴더> [Unity 쪽 FBX/텍스처 폴더]
# 좌표 단위는 3면도 픽셀. X=캐릭터 왼쪽(+), Y=뒤(+), Z=위(+), 바닥=0
import bpy, bmesh, sys, os, math
import numpy as np
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree
ARGS=sys.argv[sys.argv.index('--')+1:]; BASE, OUT = ARGS[:2]
S = 0.003
# SD 비율: 관절 높이를 SD 유니티짱(Marie) 실측에 맞춤. 전체 501, 턱 314, 어깨 292, 골반 170, 무릎 98
ZA=[-50,0,34,122,205,374,401,801]; ZB=[-50,0,27,98,170,292,314,666]
HS=.88; HY=12   # 머리(얼굴) 폭 배율, 앞뒤 위치
def fz(z): return np.interp(z,ZA,ZB)
def unz(z): return np.interp(z,ZB,ZA)
def fp(p): return np.array([p[0],p[1],float(fz(p[2]))])
rad = math.radians

# ---------------------------------------------------------------- 유틸
def hexc(h): return np.array([int(h[i:i+2],16)/255 for i in (0,2,4)])
def mix(a,b,m): m=np.clip(m,0,1)[...,None]; return a*(1-m)+b*m
def flat(U,c): return np.broadcast_to(hexc(c),U.shape+(3,)).copy()
def sstep(a,b,x): t=np.clip((x-a)/(b-a),0,1); return t*t*(3-2*t)
def ln(d,w,aa=.35): return np.clip((w-np.abs(d))/aa+.5,0,1)
def catmull(P,n):
    P=[np.array(p,float) for p in P]; Q=[2*P[0]-P[1]]+P+[2*P[-1]-P[-2]]; out=[]
    for i in range(n):
        t=i/(n-1)*(len(P)-1); k=min(int(t),len(P)-2); t-=k
        a,b,c,d=Q[k:k+4]
        out.append(.5*(2*b+(c-a)*t+(2*a-5*b+4*c-d)*t*t+(3*b-a-3*c+d)*t**3))
    return out
def dens(P,segs,rows):   # 격자를 곡선으로 다시 나눔. segs: (시작 열, 끝 열, 나눌 수) - 구간 경계는 각을 유지
    P=[[np.array(p,float) for p in r] for r in P]; out=[]
    for r in P:
        q=[]
        for a,b,n in segs: q+=catmull(r[a:b+1],n+1)[1 if q else 0:]
        out.append(q)
    return [list(x) for x in zip(*[catmull([out[i][j] for i in range(len(out))],rows) for j in range(len(out[0]))])] if rows!=len(P) else out
def polymask(X,Z,pts,aa=.3):
    inside=np.zeros(X.shape,bool); dist=np.full(X.shape,1e9); n=len(pts)
    for i in range(n):
        x0,z0=pts[i]; x1,z1=pts[(i+1)%n]
        c=((z0>Z)!=(z1>Z)); 
        with np.errstate(divide='ignore',invalid='ignore'):
            inside^=c&(X<(x1-x0)*(Z-z0)/((z1-z0) or 1e-9)+x0)
        dx,dz=x1-x0,z1-z0; t=np.clip(((X-x0)*dx+(Z-z0)*dz)/(dx*dx+dz*dz+1e-9),0,1)
        dist=np.minimum(dist,np.hypot(X-x0-t*dx,Z-z0-t*dz))
    return np.clip(np.where(inside,dist,-dist)/aa+.5,0,1)
def stroke(X,Z,pts,w,aa=.3,closed=False):
    m=np.zeros(X.shape); n=len(pts); ws=w if hasattr(w,'__len__') else [w]*n
    for i in range(n if closed else n-1):
        x0,z0=pts[i]; x1,z1=pts[(i+1)%n]; dx,dz=x1-x0,z1-z0
        t=np.clip(((X-x0)*dx+(Z-z0)*dz)/(dx*dx+dz*dz+1e-9),0,1)
        ww=ws[i]*(1-t)+ws[(i+1)%n]*t
        m=np.maximum(m,np.clip((ww-np.hypot(X-x0-t*dx,Z-z0-t*dz))/aa+.5,0,1))
    return m
def ring(W,D,B,a,z):
    c=math.cos(a); return np.array([W*math.sin(a), -(D if c>0 else B)*c, z])

# ---------------------------------------------------------------- 아틀라스 / 메시 빌더
class Atlas:
    def __init__(s,name,size,K=1):   # K: 텍스처 해상도 배율 (배치·UV 는 그대로)
        s.name=name; s.n=size; s.K=K; s.img=np.zeros((size*K,size*K,3))
        s.sky=np.zeros(size,int); s.y=s.h=0
    def alloc(s,w,h):
        w,h=int(w),int(h)
        best=min((int(s.sky[x:x+w].max()),x) for x in range(0,s.n-w+1,2)); y,x=best   # 스카이라인 패킹
        assert y+h<=s.n,(s.name,'atlas full',y+h)
        s.sky[x:x+w]=y+h; s.h=int(s.sky.max()); return (x,y,w,h)
    def paint(s,r,P,painter):   # P: rows x cols x 3 위치 맵 (row0 = 위)
        x,y,w,h=r; pad=3; K=s.K; q=K*2   # 픽셀마다 2x2 로 칠한 뒤 평균을 내 계단 현상을 없앰
        u=np.clip(((np.arange(w*q)+.5)/q-pad)/(w-2*pad),0,1); v=np.clip(((np.arange(h*q)+.5)/q-pad)/(h-2*pad),0,1)
        U,V=np.meshgrid(u,v); R,C=P.shape[:2]
        fr=V*(R-1); fc=U*(C-1); i=np.minimum(fr.astype(int),R-2); j=np.minimum(fc.astype(int),C-2)
        a=(fr-i)[...,None]; b=(fc-j)[...,None]
        M=(P[i,j]*(1-b)+P[i,j+1]*b)*(1-a)+(P[i+1,j]*(1-b)+P[i+1,j+1]*b)*a
        c=np.clip(painter(U,V,M[...,0],M[...,1],M[...,2]),0,1); s.img[y*K:(y+h)*K,x*K:(x+w)*K]=c.reshape(h*K,2,w*K,2,3).mean((1,3))
    def uv(s,r,u,v):
        x,y,w,h=r; pad=3
        return ((x+pad+u*(w-2*pad))/s.n, 1-(y+pad+v*(h-2*pad))/s.n)

class Part:
    def __init__(s,name,atlas): s.name=name; s.at=atlas; s.v=[]; s.f=[]; s.uv=[]; s.w=[]
    def add(s,V,F,UV,wf,mirror=False,flip=None):
        # 부품 단위로 법선을 바깥으로 정렬한 뒤 누적
        bm=bmesh.new(); used={k for f in F for k in f}; ren={}; V2=[]
        for k,p in enumerate(V):
            if k in used: ren[k]=len(V2); V2.append(p)
        F=[[ren[k] for k in f] for f in F]; vs=[bm.verts.new(p) for p in V2]; lay=bm.loops.layers.uv.new()
        for f,u in zip(F,UV):
            q=[];qu=[]
            for a,b in zip(f,u):
                if a not in q: q.append(a);qu.append(b)
            if len(q)<3: continue
            try: bf=bm.faces.new([vs[k] for k in q])
            except ValueError: continue
            for l,b in zip(bf.loops,qu): l[lay].uv=b
        if flip is None: bmesh.ops.recalc_face_normals(bm,faces=bm.faces)
        elif flip: bmesh.ops.reverse_faces(bm,faces=bm.faces)
        bm.verts.index_update()
        for sg in ((1,-1) if mirror else (1,)):
            o=len(s.v)
            for v in bm.verts:
                p=np.array([v.co.x*sg,v.co.y,v.co.z]); s.v.append(fp(p)); s.w.append(wf(p))
            for f in bm.faces:
                L=list(f.loops)
                if sg<0: L=L[::-1]
                s.f.append([o+l.vert.index for l in L]); s.uv.append([tuple(l[lay].uv) for l in L])
        bm.free()
    def grid(s,P,size,painter,wf,closed=False,cap0=False,cap1=False,mirror=False,uvf=None,thick=0,inner=None,flip=None,fin=False,drop=None,skip=None):   # fin: P 가 최종 비율 좌표. skip(겉0/안1, 행, 열): 만들지 않을 면
        P=np.array(P,float)
        assert np.isfinite(P).all(),'NaN in grid'
        if fin: P[...,2]=unz(P[...,2])
        R,C=P.shape[:2]; r=s.at.alloc(*size); s.at.paint(r,P,painter)
        V=[];idx=np.zeros((R,C),int)
        for i in range(R):
            same=np.ptp(P[i],axis=0).max()<1e-6
            for j in range(C):
                if (same and j) or (closed and j==C-1): idx[i,j]=idx[i,0]
                else: idx[i,j]=len(V); V.append(P[i,j])
        uv=lambda i,j: s.at.uv(r,j/(C-1),i/(R-1)) if uvf is None else uvf(r,P[i,j],i,j)
        F=[];UV=[]
        for i in range(R-1):
            for j in range(C-1):
                q=[(i,j),(i,j+1),(i+1,j+1),(i+1,j)]
                if drop and all(drop(P[a]) for a in q) or skip and skip(0,i,j): continue
                F.append([idx[a] for a in q]); UV.append([uv(*a) for a in q])
        for on,i in ((cap0,0),(cap1,R-1)):
            if on:
                c=len(V); V.append(P[i,:C-1].mean(0))
                for j in range(C-1):
                    F.append([idx[i,j],idx[i,j+1],c]); k=uv(i,j); UV.append([k,uv(i,j+1),k])
        if thick:
            du=np.gradient(P,axis=1); dv=np.gradient(P,axis=0); N=np.cross(du,dv)
            N/=np.linalg.norm(N,axis=2,keepdims=True)+1e-9
            cen=P.mean((0,1)); 
            if ((P-cen)*N)[...,:2].sum()<0: N=-N
            Q=P-N*thick; r2=s.at.alloc(*inner[0]); s.at.paint(r2,Q,inner[1]); o=len(V)
            V+=[Q[i,j] for i in range(R) for j in range(C)]; I=lambda i,j:o+i*C+j
            uv2=lambda i,j:s.at.uv(r2,j/(C-1),i/(R-1))
            for i in range(R-1):
                for j in range(C-1):
                    if skip and skip(1,i,j): continue
                    q=[(i,j),(i+1,j),(i+1,j+1),(i,j+1)]
                    F.append([I(*a) for a in q]); UV.append([uv2(*a) for a in q])
            B=[((0,j),(0,j+1)) for j in range(C-1)]+[((R-1,j+1),(R-1,j)) for j in range(C-1)]+[((i+1,0),(i,0)) for i in range(R-1)]+[((i,C-1),(i+1,C-1)) for i in range(R-1)]
            for a,b in B:
                F.append([idx[b],idx[a],I(*a),I(*b)]); UV.append([uv(*b),uv(*a),uv(*a),uv(*b)])
        s.add(V,F,UV,wf,mirror,flip)
    def tube(s,C,ax,ay,n,size,painter,wf,**k):
        # C: 중심점, ax/ay: 단면 축 벡터(반지름 포함) 리스트
        P=[[np.array(c)+np.array(a)*math.sin(t)-np.array(b)*math.cos(t) for t in np.linspace(0,2*math.pi,n+1)] for c,a,b in zip(C,ax,ay)]
        s.grid(P,size,painter,wf,closed=True,**k)

BODY=Part('Body',Atlas('Body',1024,2)); FACE=Part('Face',Atlas('Face',1024)); HAIR=Part('Hair',Atlas('Hair',1024,2))

# ---------------------------------------------------------------- 관절 위치
J={'Pelvis':(0,0,215),'Spine':(0,0,245),'Spine1':(0,0,285),'Spine2':(0,0,325),'Neck':(0,2,394),'Head':(0,0,408),
 'Clavicle':(8,0,380),'UpperArm':(38,2,374),'Forearm':(77,8,322),'Hand':(119,10,264),
 'Thigh':(34,-2,205),'Calf':(41,-5,122),'Foot':(46,0,28),'Toe0':(47,-30,6)}
JF={k:tuple(fp(p)) for k,p in J.items()}; JF.update(UpperArm=(36,0,292),Forearm=(80,2,255),Hand=(122,0,219),Thigh=(46,-10,170),Calf=(51,-10,98),Foot=(50,3,22),Toe0=(50,-26,5))
def side(p): return 'L' if p[0]>=0 else 'R'
def norm(d):
    d={k:v for k,v in d.items() if v>1e-3}; t=sum(d.values()); return {('Bip001 '+k if not k.startswith('SD_') else k):v/t for k,v in d.items()}
def w_spine(p):
    ks=['Pelvis','Spine','Spine1','Spine2']; zs=[222,250,288,328]; z=p[2]
    if z<=zs[0]: return norm({'Pelvis':1})
    for i in range(3):
        if z<=zs[i+1]:
            t=(z-zs[i])/(zs[i+1]-zs[i]); return norm({ks[i]:1-t,ks[i+1]:t})
    return norm({'Spine2':1})
def w_const(k): return lambda p:norm({k:1})
def w_head(p): return norm({'Head':1})
def lerpw(a,b,t):
    d={}
    for k,v in a.items(): d[k]=d.get(k,0)+v*(1-t)
    for k,v in b.items(): d[k]=d.get(k,0)+v*t
    return {k:v for k,v in d.items() if v>1e-3}
def w_leg(p):
    q=side(p); z=p[2]
    if z>90: t=float(sstep(104,142,z)); return norm({q+' Calf':1-t,q+' Thigh':t})
    if z>20: 
        t=float(sstep(24,46,z)); return norm({q+' Foot':1-t,q+' Calf':t})
    t=float(sstep(-24,-38,p[1])) if False else float(np.clip((-22-p[1])/16,0,1)); return norm({q+' Foot':1-t,q+' Toe0':t})
def w_arm(p):
    q=side(p); p=fp(p); a=np.array(JF['UpperArm'])[[0,2]]; b=np.array(JF['Hand'])[[0,2]]; d=b-a; L=np.linalg.norm(d)
    t=float((np.array([abs(p[0]),p[2]])-a)@d/L); e=57
    if t<14: k=np.clip((t+14)/28,0,1); return norm({q+' Clavicle':1-k,q+' UpperArm':k})
    k=float(sstep(e-13,e+13,t)); return norm({q+' UpperArm':1-k,q+' Forearm':k})
CO=[(45,'F'),(105,'S'),(155,'B')]
def w_coat(p):
    up=w_spine(p)
    if p[2]>272: return up
    a=math.degrees(math.atan2(abs(p[0]),-p[1])); q=side(p); d={}
    if a<=45: h={'F':1}
    elif a<=105: h={'F':(105-a)/60,'S':(a-45)/60}
    elif a<=155: h={'S':(155-a)/50,'B':(a-105)/50}
    else:
        k=(a-155)/50; h={'B':1-k}; d[f"SD_Coat_B_{'R' if q=='L' else 'L'}"]=k
    for k,v in h.items(): d[f'SD_Coat_{k}_{q}']=v
    t=float(sstep(222,170,p[2])) if False else float(np.clip((222-p[2])/50,0,1)); e={}
    for k,v in d.items(): e[k+'_01']=v*(1-t); e[k+'_02']=v*t
    return lerpw(norm(e),up,float(np.clip((p[2]-240)/32,0,1)))
def w_cape(p):   # 옆은 팔을, 앞자락 끝은 그 절반만 따라가 소매 위에 걸쳐지고, 등판과 목둘레는 몸에 남음. 깃도 같은 규칙을 써서 서로 뚫지 않음
    q=side(p); f=fp(p); a=math.degrees(math.atan2(abs(f[0]),2-f[1])); t=(1-float(sstep(90,140,a)))*(1-.5*float(sstep(80,35,a)))*float(sstep(45,80,math.hypot(f[0],f[1]-2)))
    return norm({'Spine2':1-t,q+' UpperArm':t})
def w_skirt(p):   # 치마와 재킷 밑단이 허벅지를 따라감. 앞쪽은 많이, 뒤쪽은 덜
    t=float(np.clip((236-p[2])/42,0,1))*float(np.interp(p[1],[-30,0,40],[.95,.86,.48])); l=float(sstep(-34,34,p[0]))
    return norm({'Pelvis':1-t,'L Thigh':t*l,'R Thigh':t*(1-l)})
def w_jacket(p): return lerpw(w_skirt(p),w_spine(p),float(np.clip((p[2]-222)/28,0,1)))   # 골반에서 허리로 끊김 없이 넘어감
W_BELT=w_spine((0,0,290))   # 벨트와 버클은 휘지 않고 한 몸으로 움직이고, 접히는 것은 위아래 천이 맡음

# ---------------------------------------------------------------- 얼굴
SK='fce6e0'; SKS='edc8c2'
HT=[(571,0,0,0),(566,28,30,31),(554,48,49,52),(536,64,66,69),(513,75,77,79),(490,80,82,83),(470,79.5,82,82),(452,77,81,78),(437,71.5,80,71),(424,62,77.5,59),(412,47.5,70,42),(404.5,30,56,24),(401.5,0,0,0)]
def head_pts():
    out=[];n=28
    for z,W,D,B in HT:
        if W==0: out.append([np.array([0,-14 if z<500 else 0,z])]*(n+1)); continue
        row=[ring(W,D,B,t,z) for t in np.linspace(-math.pi,math.pi,n+1)]
        for p in row:
            if z==437 and abs(p[0])<1: p[1]-=3.5
        out.append(row)
    return [[np.array([p[0]*HS,p[1]*HS+HY,p[2]]) for p in row] for row in out]
def E_(cx,cy): return (cx/5+170-265, 584-(cy/5+5))
def paint_face(U,V,X,Y,Z):
    X=(U-.5)*172; Z=574-V*176; x=-np.abs(X)
    c=flat(U,SK); c=mix(c,hexc('fff1ec'),sstep(470,560,Z)*.5); c=mix(c,hexc(SKS),sstep(416,398,Z)*.55)
    bx,bz=E_(225,735); c=mix(c,hexc('f6aba4'),np.exp(-(((x-bx)/12)**2+((Z-bz)/7)**2))*.62)
    k=lambda *p:[tuple(q) for q in catmull([E_(*a) for a in p],len(p)*5)]
    c=mix(c,hexc('b98f8a'),stroke(x,Z,k((250,499),(300,490),(345,502),(370,524)),[.2]*5+[.75]*10+[.25]*5))
    c=mix(c,hexc('e9b3aa'),np.clip((1-np.hypot(X/1.6,(Z-438)/1.1))*3,0,1)*.7)
    return c
def paint_temple(U,V,X,Y,Z):   # 관자놀이: 앞 옆머리와 귀 사이를 채우는 머리카락 (사용자가 표시한 파란 삼각형)
    y=-40+U*84; z=449-V*95; c=mix(flat(U,SK),hexc('fff1ec'),sstep(470,560,398+(z-314.5)/.88)*.5)
    e1=y-(-46+(403-z)*.12); tr=np.abs(((y+9)/7)%1-.5)*2; e2=(z-(369.5+(y+9.5)*.52+np.maximum(0,-18-y)*2.2+2.6*(1-tr)))*.87; d=np.maximum(np.minimum(e1,e2),y-22)
    h=mix(flat(U,'76534d'),hexc('5d403b'),sstep(385,404,z)*.8); s=(y+(z-370)*.45)/5.2; h=mix(h,hexc('54383a'),np.exp(-((np.abs(s%1-.5))/.09)**2)*.55)
    c=mix(c,h,sstep(-.25,.25,d)); return mix(c,hexc('3f2826'),np.exp(-(d/.55)**2)*.9)
def uv_face(r,p,i,j): return FACE.at.uv(r,p[0]/HS/172+.5,(574-p[2])/176)
def skin(shade_top=None,shade_bot=None):
    def f(U,V,X,Y,Z):
        c=flat(U,SK)
        if shade_top: c=mix(c,hexc(SKS),sstep(shade_top[0],shade_top[1],Z)*.9)
        return c
    return f
# 얼굴 메시: 유니티짱의 정면 윤곽(볼-턱선-뾰족한 턱)과 측면 윤곽(이마-콧대-코끝-입-턱)을 최종 좌표로 재현.
# 눈은 텍스처로 그리므로 평평한 면으로 둠. 가려지는 뒤통수는 만들지 않음
FX=.77   # 텍스처의 얼굴 폭 배율
FW=[(464,30),(456,43),(446,49.5),(434,53),(422,56.6),(410,60),(398,62.2),(386,63.2),(374,62),(362,58.6),(350,54.5),(344,52)]
FY=[(464,-41),(456,-44.5),(446,-47.6),(434,-51),(422,-52.8),(410,-54.3),(398,-53.4),(386,-51.3),(374,-48.4),(362,-46.8),(350,-47.8),(346,-49.3),(342,-52.6),(338,-52.4),(334,-51.3),(331,-49.7),(327.5,-47.6),(322,-44.8),(317.5,-42.5),(314.5,-38.5)]
JW=[(0,0,-38.5,314.5),(5,4,-38,315),(13,12,-35.5,317.2),(24,23.5,-31.5,321),(36,35.5,-23,326.3),(49,43.5,-13.5,332.3),(63,48.6,-2,339),(77,51.6,8,345),(90,53,12,350),(104,50,22,352),(118,43,32,352)]   # 각도, 턱선 x y z
fi=lambda T,z,k=1: float(np.interp(z,[t[0] for t in T][::-1],[t[k] for t in T][::-1]))
def face_uv(p):
    zo=401.5+(p[2]-314.5)/.88-3.5*float(sstep(344,356,p[2])); return p[0]/FX/172+.5,(574-zo)/176
import json
JT=json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)),'joints_unitychan.json')))
FTH,FZS,FR_,FLO=[np.array(JT['face'][k],float) for k in ('th','z','r','low')]
def _sm(a,n):   # 실측 잡음으로 턱선이 울퉁불퉁하지 않게 고르기
    for _ in range(n): b=a.copy(); b[1:-1]=(a[:-2]+2*a[1:-1]+a[2:])/4; a=b
    return a
FLO=_sm(FLO,3); _w=sstep(18,42,FTH)[:,None]; FR_=FR_*(1-_w)+_sm(_sm(FR_.T,6).T,3)*_w
def face_fit(p,jaw=False):   # 유니티짱 얼굴 실측 표면에 맞춤. 옆(귀 쪽)과 이마 위는 서서히 원래 값으로
    p=np.array(p,float); th=math.degrees(math.atan2(p[0],-(p[1]-5))); w=float((1-sstep(70,86,th))*(1-sstep(400,416,p[2])))
    if w<=0: return p
    t=min(max(th,0),FTH[-1]); z=float(np.interp(t,FTH,FLO)) if jaw else max(p[2],float(np.interp(t,FTH,FLO)))
    i=min(int(np.searchsorted(FTH,t,'right'))-1,len(FTH)-2); u=(t-FTH[i])/(FTH[i+1]-FTH[i]); r=float(np.interp(z,FZS,FR_[i])*(1-u)+np.interp(z,FZS,FR_[i+1])*u)
    q=np.array([r*math.sin(rad(th)),5-r*math.cos(rad(th)),z]); q[0]=0. if abs(p[0])<1e-6 else q[0]; return p*(1-w)+q*w
def face_y(x,z):   # 얼굴 표면의 y (정면에서 본 x,z 기준)
    lo,hi=0.,85.
    for _ in range(24):
        m=(lo+hi)/2; R=float(np.interp(m,FTH,[np.interp(z,FZS,q) for q in FR_]))
        if R*math.sin(rad(m))<abs(x): lo=m
        else: hi=m
    return 5-R*math.cos(rad(lo))
def E3(cx,cy): x,z=E_(cx,cy); return np.array([abs(x)*FX,314.5+(z-398)*.88])
EC=np.array([33.5,365.8])
EO=np.array(catmull([E3(*q) for q in ((150,575),(185,548),(250,528),(320,535),(368,572),(366,625),(355,668),(318,698),(250,698),(200,668),(172,616),(150,575))],72))[:-1]
_ea=np.arctan2(EO[:,1]-EC[1],EO[:,0]-EC[0]); _er=np.hypot(*(EO-EC).T); _eo=np.argsort(_ea); _ea,_er=_ea[_eo],_er[_eo]
def eye_edge(a): return float(np.interp(a,_ea,_er,period=2*math.pi))   # 눈 윤곽까지의 거리
def eye_pt(x,z,k=1.): a=math.atan2(z-EC[1],x-EC[0]); e=eye_edge(a)*k; X,Z=EC+e*np.array([math.cos(a),math.sin(a)]); return np.array([X,face_y(X,Z),Z])
dark=lambda h:(lambda U,V,X,Y,Z:flat(U,h))
def eye_mesh(L):
    # 눈: 눈구멍 벽 -> 흰자 -> 눈동자 -> 동공 -> 하이라이트를 층층이. 속눈썹과 눈썹은 얼굴에서 도드라진 띠
    n=len(L); A=np.array([[p[0],p[2],1] for p in L]); co=np.linalg.lstsq(A,np.array([p[1] for p in L]),rcond=None)[0]; pl=lambda x,z:float(co@np.array([x,z,1])); D=5.4
    def put(V,F,pt,size,uvs,out,sx_=0):
        if sx_<0: V=[p*np.array([-1,1,1]) for p in V]
        r=FACE.at.alloc(*size); FACE.at.paint(r,np.zeros((2,2,3)),pt); FF=[]; UV=[]
        for q in F:
            P=[V[i] for i in q]; nn=np.cross(P[1]-P[0],P[2]-P[0]); q=q if nn@out(np.mean(P,axis=0))>0 else q[::-1]; FF.append(q); UV.append([FACE.at.uv(r,*uvs[i]) for i in q])
        FACE.add([np.array([p[0],p[1],float(unz(p[2]))]) for p in V],FF,UV,w_head,flip=False,mirror=sx_==0)
    front=lambda c:np.array([0,-1.,0]); W=[]
    for p in L: x,z=EC+(np.array([p[0],p[2]])-EC)*.98; W.append(np.array([x,pl(x,z)+D,z]))
    print('EYE rim',round(max(p[1]-pl(p[0],p[2]) for p in L),2),round(min(p[1]-pl(p[0],p[2]) for p in L),2))
    put(L+W,[[i,(i+1)%n,n+(i+1)%n,n+i] for i in range(n)],dark('e2b3ab'),(16,16),[(.5,.5)]*(2*n),lambda c:np.array([EC[0]-c[0],0,EC[1]-c[2]]))
    c=np.array([EC[0],pl(*EC)+D+.4,EC[1]]); put(W+[c],[[i,(i+1)%n,n] for i in range(n)],lambda U,V,X,Y,Z:mix(flat(U,'fbf8f7'),hexc('c5bbbc'),1-sstep(.08,.42,V)),(48,48),[(.5,min(.97,max(.03,(382-p[2])/33))) for p in W+[c]],front)
    def disc(cx,cz,rx,rz,d,pt,m,rings,size=(24,24),sx_=0,dish=0.):
        V=[];uv=[]
        for k in rings:
            for i in range(m):
                a=2*math.pi*i/m+.01; x,z=cx+rx*k*math.sin(a),cz+rz*k*math.cos(a); w=np.array([x,z])-EC; h=np.hypot(*w); e=eye_edge(math.atan2(w[1],w[0]))*.965; x,z=EC+w*min(1,e/max(h,1e-6)); V.append(np.array([x,pl(x,z)+d+dish*(1-k),z])); uv.append((.5+.47*k*math.sin(a),.5-.47*k*math.cos(a)))
        F=[[j*m+i,j*m+(i+1)%m,(j+1)*m+(i+1)%m,(j+1)*m+i] for j in range(len(rings)-1) for i in range(m)]; o=(len(rings)-1)*m; c=len(V); V.append(np.mean(V[o:],axis=0)); uv.append((.5,.5)); F+=[[o+i,o+(i+1)%m,c] for i in range(m)]; put(V,F,pt,size,uv,front,sx_)
    def iris(U,V,X,Y,Z):   # 원화: 위 절반은 짙고, 아래는 갈색, 맨 아래 가운데가 부채꼴로 밝음
        q=1-V; x=U-.5; c=flat(U,'855c4a'); c=mix(c,hexc('a67f69'),(1-sstep(.02,.05,np.abs(x)-(.42-q)*.62))*(1-sstep(.34,.38,q)))
        b=.50+.07*np.abs(((x*7+.5)%1)-.5)*2; c=mix(c,hexc('5f4238'),sstep(b-.10,b-.06,q)); c=mix(c,hexc('382725'),sstep(b,b+.05,q)); return mix(c,hexc('32221f'),sstep(.415,.44,np.hypot(x,V-.5)))
    ix,iz=29,365.4; disc(ix,iz,12.9,15.8,D-2.6,iris,16,(1,.9,.55),(128,128),0,3.6); disc(ix,iz-.6,3.7,6.6,D-1.5,dark('2c1e1d'),10,(1,))
    for sg in (1,-1):   # 하이라이트는 두 눈 모두 보는 사람 기준 왼쪽 위가 밝음
        for dx,h_,a in ((-5.6,'fffaf2',2.5),(5.4,'c8a88c',1.7)): disc(ix+dx*sg,iz+5.6,a,a*1.05,D-3.0,dark(h_),7,(1,),(16,16),sg)
    # 속눈썹: 위 눈꺼풀을 따라가는 도톰한 띠. 바깥쪽 끝은 날렵하게 빠짐
    # 원화 기준: 앞머리(코 쪽)는 가늘게 시작해 가운데~바깥이 가장 도톰하고, 눈꼬리까지 완만하게 내려간 뒤 아래로는 실선처럼 빠짐
    m=17; up=catmull([E3(*q) for q in ((374,580),(352,551),(316,529),(256,515),(200,523),(164,545),(140,580),(162,628),(200,674))],m); lo=catmull([E3(*q) for q in ((373,584),(351,558),(314,540),(254,533),(204,545),(175,568),(160,594),(173,630),(204,672))],m)
    P=[[np.array([a[0],face_y(*a)-.5,a[1]]),np.array([(a[0]+b[0])/2,face_y(*((a+b)/2))-.6-.9*math.sin(math.pi*min(1,.12+i/(m-1)*.8)),(a[1]*.45+b[1]*.55)]),np.array([b[0],face_y(*b)-.3,b[1]]),np.array([a[0],face_y(*a)-.5,a[1]])] for i,(a,b) in enumerate(zip(up,lo))]
    lash=lambda U,V,X,Y,Z:mix(flat(U,'8a6256'),hexc('4a3330'),sstep(.04,.28,V)*(1-sstep(.62,.88,V)))
    FACE.grid(P,(16,80),lash,w_head,closed=True,mirror=True,fin=True)
    for (a,b,t) in (((144,572),(148,592),(108,572)),((166,544),(180,533),(142,524))):   # 눈꼬리에서 바깥으로 짧게 빠지는 가닥
        A_,B_,T_=[E3(*q) for q in (a,b,t)]; M_=(A_+B_)/2; pt3=lambda q,o:np.array([q[0],face_y(*q)-o,q[1]]); row=lambda k:[pt3(T_+(q-T_)*k,o) for q,o in ((A_,.3),(M_,1.1),(B_,.3),(A_,.3))]
        FACE.grid([row(1),row(.5),row(.03)],(16,16),dark('553a35'),w_head,closed=True,mirror=True,fin=True)
    bw=catmull([E3(*q) for q in ((180,455),(235,428),(300,420),(368,442))],7); P=[]
    for i,a in enumerate(bw): h=.25+.75*math.sin(math.pi*(.12+.8*i/6)); y=face_y(*a); P.append([np.array([a[0],y+.2,a[1]+h]),np.array([a[0],y-.8,a[1]]),np.array([a[0],y+.2,a[1]-h]),np.array([a[0],y+.2,a[1]+h])])
    FACE.grid(P,(16,16),dark('4d3530'),w_head,closed=True,mirror=True,fin=True)
    # 입: 골 안에 들어간 짙은 틈
    P=[]
    for i in range(9): t=i/4-1; x=5*t; z=333.8-2*t*t; h=.3+.6*(1-t*t); y=face_y(x,z); P.append([np.array([x,y+.3,z+h]),np.array([x,y-.7,z]),np.array([x,y+.3,z-h]),np.array([x,y+.3,z+h])])
    FACE.grid(P,(16,16),dark('8f5450'),w_head,closed=True,fin=True)
def stitch(a,b,ua,ub,closed=True):   # 두 고리(정점 번호)를 매개변수 순서대로 삼각형으로 이음
    F=[]; i=j=0; n,m=len(a),len(b)
    if closed: a,b=a+a[:1],b+b[:1]; ua,ub=list(ua)+[ua[0]+1],list(ub)+[ub[0]+1]
    else: n-=1; m-=1
    while i<n or j<m:
        if j==m or i<n and ua[i+1]+ua[i]<ub[j+1]+ub[j]: F.append([a[i],b[j],a[i+1]]); i+=1
        else: F.append([a[i],b[j],b[j+1]]); j+=1
    return F
def orient(F,k=0):   # k 번째 면의 방향에 나머지 면을 맞춤
    E={}; seen={k}; st=[k]
    for i,f in enumerate(F):
        for e in zip(f,f[1:]+f[:1]): E.setdefault(frozenset(e),[]).append(i)
    while st:
        i=st.pop()
        for e in zip(F[i],F[i][1:]+F[i][:1]):
            for j in E[frozenset(e)]:
                if j in seen: continue
                if e in list(zip(F[j],F[j][1:]+F[j][:1])): F[j]=F[j][::-1]
                seen.add(j); st.append(j)
    return F
def face_mesh():
    # 참고 영상의 면 흐름을 간략화: 눈 둘레 고리 -> 콧대 -> 턱선 띠 -> 입 둘레 고리 -> 볼 채우기 -> 이마/옆머리 -> 턱 밑.
    # 반쪽만 만들고 대칭. 눈 안쪽은 평평하게 채움 (텍스처로 그림)
    r=FACE.at.alloc(768,786); FACE.at.paint(r,np.zeros((2,2,3)),paint_face)
    jt=np.array([j[0] for j in JW],float); jp=np.array([j[1:] for j in JW],float)
    def st(t,z):   # 각도와 높이로 얼굴 곡면 위의 점을 구함
        cx,cy,cz=[float(np.interp(t,jt,jp[:,k])) for k in range(3)]; k=max(0,min(1,(378-z)/(378-cz))); a=rad(t); c=math.cos(a); s=math.sin(a); yc=fi(FY,z)
        x=fi(FW,max(z,344))*abs(s)**.9; y=(5-(5-yc)*c**.86) if c>0 else 5+42*-c
        if t<1: y-=6.4*math.exp(-((z-345)/(2.6 if z<345 else 5.5))**2)
        w=k**(3+12*max(0,c)**3); return np.array([x*(1-w)+cx*w,y*(1-w)+cy*w,z])
    def sx(x,z,dy=0):
        lo,hi=0.,90.
        for _ in range(30):
            m=(lo+hi)/2
            if st(m,z)[0]<x: lo=m
            else: hi=m
        p=st(lo,z); p[0]=x; p[1]+=dy; return p
    V={}; F=[]
    for z,dy in ((380,0),(366,0),(354,0),(345.5,0),(341,0),(336,-.7),(332.5,.5),(329,-.5),(324,.3),(319,0)): V['c%g'%z]=st(0,z)+np.array([0,dy,0])
    J=['J%d'%i for i in range(len(JW)) if i!=1]
    for i in range(len(JW)): V['J%d'%i]=jp[i].copy()
    ey=[(13.5,366),(18,380.5),(32,387),(47,381),(53,366),(47,352),(33,346),(19,350.5)]
    for i,(x,z) in enumerate(ey):
        V['E%d'%i]=sx(x,z,.5 if i in (0,1) else 0); V['I%d'%i]=eye_pt(x,z)
    for n,x,z,dy in (('NW',5.5,342.5,-.6),('U1',12,337.5,-.4),('U2',17,331.5,-.4),('U3',11,325.5,0),('MU',5,335.4,-.5),('MC',9.5,332.3,.2),('ML',5,329,-.4),
                     ('K1',22,341,-1.),('K2',35,338.5,-2.4),('K3',46,343.5,-4),('L1',27,331.5,-.6),('L2',38,333.5,-2),('P1',11,320.8,0),('P2',22,325.3,0)): V[n]=sx(x,z,dy)
    side_=((77,'A',7),(90,'B',8),(104,'D',9),(118,'G',10))
    for t,n,j in side_:
        for q,z in enumerate((383,367,355+(t-77)*.12)): V[n+str(q)]=st(t,z)
    top=[(0,'0'),(12,'1'),(27.6,'2'),(46,'3'),(77,'A'),(90,'B'),(104,'D'),(118,'G')]; tz=(396,412,429,446,462)
    for t,n in top:
        for q,z in enumerate(tz): V['T%s%d'%(n,q)]=st(t,z)
    f=lambda *a:F.append(list(a))
    for i in range(8): f('E%d'%i,'E%d'%((i+1)%8),'I%d'%((i+1)%8),'I%d'%i)                    # 눈 둘레 고리
    f('c380','c366','E0','E1'); f('c366','c354','E7','E0'); f('c354','c345.5','NW','E7'); f('c345.5','c341','NW')   # 콧대
    f('c341','c336','MU','U1'); f('NW','c341','U1'); f('U1','MU','MC','U2'); f('U2','MC','ML','U3'); f('U3','ML','c329','c324'); f('c336','c332.5','MC','MU'); f('c332.5','c329','ML','MC')   # 입 둘레 고리
    f('E7','NW','U1','K1'); f('E7','K1','K2','E6'); f('E6','K2','K3','E5'); f('U1','U2','L1','K1'); f('K1','L1','L2','K2'); f('K2','L2','K3')   # 볼
    f('c324','c319','P1','U3'); f('c319','J0','J2','P1'); f('U2','U3','P1','P2'); f('P1','J2','J3','P2'); f('U2','P2','L1'); f('P2','J3','J4','L1'); f('L1','J4','J5','L2'); f('L2','J5','J6','K3')   # 턱선 띠
    f('K3','J6','J7','A2'); f('E5','K3','A2'); f('E4','E5','A2','A1'); f('E3','E4','A1','A0')
    for (_,a,j),(_,b,k) in zip(side_,side_[1:]):
        if a in 'AB': continue   # 귀가 붙는 자리는 비워 두고 ear_mesh 에서 이음
        f(a+'0',a+'1',b+'1',b+'0'); f(a+'1',a+'2',b+'2',b+'1'); f(a+'2','J%d'%j,'J%d'%k,b+'2')
    low=['c380','E1','E2','E3','A0','B0','D0','G0']
    for i in range(7):
        a,b=top[i][1],top[i+1][1]; f('T%s0'%a,low[i],low[i+1],'T%s0'%b)
        for q in range(4): f('T%s%d'%(a,q+1),'T%s%d'%(a,q),'T%s%d'%(b,q),'T%s%d'%(b,q+1))
    for a in J: V['N'+a]=np.array([V[a][0]*.24,V[a][1]*.24+2,V[a][2]*.5+165])                 # 턱 밑에서 목으로
    for a,b in zip(J,J[1:]): f(a,'N'+a,'N'+b,b)
    NR=13.5   # 구멍 가장자리를 목 굵기에 맞춤
    # 실측 윤곽에 맞춘 뒤, 머리카락에 가려지지 않는 앞면만 한 단계 더 나눔
    for n in V:
        if n[:2]!='NJ' and n[0]!='I': V[n]=face_fit(V[n],n in J)
    for a in J:
        q,o=V['N'+a],V[a]
        for t_ in np.linspace(0,.6,61):
            g=q+(o-q)*t_
            if math.hypot(g[0],g[1]-1)>=NR: break
        V['N'+a]=g
    def mid(a,b):
        a,b=sorted((a,b)); k='m|%s|%s'%(a,b)
        if k not in V: m_=(V[a]+V[b])/2; V[k]=eye_pt(m_[0],m_[2]) if a[0]=='I' and b[0]=='I' else face_fit(m_,a in J and b in J)
        return k
    F0=[list(q) for q in F]; F.clear(); fine=[not any(a[:2]=='NJ' for a in q) and max(V[a][2] for a in q)<415 and min(V[a][1] for a in q)<-2 for q in F0]
    cutE={frozenset(e) for q,o in zip(F0,fine) if o for e in zip(q,q[1:]+q[:1])}
    for q,o in zip(F0,fine):
        if o:
            c='c|'+'|'.join(q); V[c]=face_fit(sum(V[a] for a in q)/len(q)); n=len(q)
            for i in range(n): F.append([q[i],mid(q[i],q[(i+1)%n]),c,mid(q[i-1],q[i])])
        else: F.append([x for a,b in zip(q,q[1:]+q[:1]) for x in ([a,mid(a,b)] if frozenset((a,b)) in cutE else [a])])
    for n in ('c332.5','MC'): V[n]=V[n]+np.array([0,1.3,0])   # 입 골
    eye_mesh([V[a] for i in range(8) for a in ('I%d'%i,mid('I%d'%i,'I%d'%((i+1)%8)))])
    r2=FACE.at.alloc(190,236); FACE.at.paint(r2,np.zeros((2,2,3)),paint_temple)   # 옆면은 정면 투영으로는 늘어지므로 따로 펼침
    nm=list(V); ix={n:i for i,n in enumerate(nm)}; C0=np.array([0,12,372.]); FF=[]; UV=[]
    for q in F:
        P=[V[n] for n in q]; n=sum(np.cross(P[i]-P[0],P[i+1]-P[0]) for i in range(1,len(P)-1)); under=any(a[:2]=='NJ' for a in q)
        d=n@(np.array([0,0,-1.]) if under else np.mean(P,axis=0)-C0)
        if d<0: q=q[::-1]
        if not under and min(p[1] for p in P)>(-39 if min(p[2] for p in P)>388 else -30) and np.mean([p[1] for p in P])>(-29 if min(p[2] for p in P)>388 else -20) and min(p[2] for p in P)>=355 and max(p[2] for p in P)<=447 and max(p[1] for p in P)<=42:
            FF.append([ix[a] for a in q]); UV.append([FACE.at.uv(r2,(V[a][1]+40)/84,(449-V[a][2])/95) for a in q]); continue
        FF.append([ix[a] for a in q]); UV.append([FACE.at.uv(r,*((.5,.985) if a[:2]=='NJ' else face_uv(V[a]))) for a in q])
    FACE.add([np.array([V[n][0],V[n][1],float(unz(V[n][2]))]) for n in nm],FF,UV,w_head,flip=False,mirror=True)
    cnt={}
    for q in F:
        for e in zip(q,q[1:]+q[:1]): cnt[frozenset(e)]=cnt.get(frozenset(e),0)+1
    nx={}
    for e,c in cnt.items():
        if c==1:
            a,b=e; nx.setdefault(a,[]).append(b); nx.setdefault(b,[]).append(a)
    lp=['A1',nx['A1'][0]]
    while lp[-1]!='A1': lp.append(next(x for x in nx[lp[-1]] if x!=lp[-2]))
    def side_uv(P):   # 얼굴 옆면과 같은 그림을 이어 씀
        return [FACE.at.uv(r2,(p[1]+40)/84,(449-p[2])/95) for p in P] if min(p[2] for p in P)>=352 else [FACE.at.uv(r,*face_uv(p)) for p in P]
    return [V[n] for n in lp[:-1]],[V['N'+a] for a in J],side_uv
EAR_HOLE,NECK_HOLE,side_uv=face_mesh()
# 귀: 유니티짱의 구조를 참고 - 앞쪽은 볼에 붙고, 테두리가 옆·뒤로 벌어지며, 가운데 한 점만 오목함
def ear_mesh():
    RM=[(62.5,.5,374),(67,4.8,373),(70,9,367),(70.2,10.2,358.5),(67.6,9.2,350),(62.6,6.6,343),(56.5,3,339)]
    FR=[(54.5,-4,361),(54,-1.5,348)]; CE=(60.5,4,358)
    ET=lambda p:(p[0]+max(0,p[0]-54)*.35,1+p[1]*1.75,361+(p[2]-357)*1.12); RM=[ET(p) for p in RM]; CE=(67.5,9.5,361); FR=[(x,y,361+(z-357)*1.12) for x,y,z in FR]
    def pt(U,V,X,Y,Z):
        c=flat(U,SK); d=np.hypot((U-.58)/.42,(V-.42)/.44); c=mix(c,hexc('edbdb1'),(1-sstep(.58,.70,d))*.9); return mix(c,hexc('b97c70'),np.exp(-((d-.68)/.045)**2)*sstep(.30,.46,U)*.9)
    r=FACE.at.alloc(110,150); FACE.at.paint(r,np.zeros((2,2,3)),pt); n=len(RM)
    V=[np.array(p,float) for p in RM+FR+[CE]+[(x-3.6,y+2.8,z) for x,y,z in RM]+[tuple(p) for p in EAR_HOLE]]; F=[]
    c=n+2; b=n+3; h=b+n
    for i in range(n-1): F+=[([i,b+i,b+i+1,i+1],1)]
    lp=list(range(n))+[n+1,n]; m0=np.mean([V[i] for i in lp],axis=0); ir=[]
    for i in lp: ir.append(len(V)); V.append(m0+(V[i]-m0)*.66+np.array([-3.4,2.2,0])*(1 if i<n else .4))
    V[c]=m0+np.array([-4.6,3.,0])
    for i in range(len(lp)): j=(i+1)%len(lp); F+=[([lp[i],lp[j],ir[j],ir[i]],0),([ir[i],ir[j],c],0)]
    # 귀 둘레와 얼굴 구멍을 이음. 옆에서 본 각도 순서로 짝지음
    ang=lambda i:(math.atan2(V[i][1]-5,V[i][2]-361)/(2*math.pi))%1; o1=sorted([0,n,n+1,n-1]+list(range(b,b+n)),key=ang); o2=sorted(range(h,h+len(EAR_HOLE)),key=ang)
    F=[q for q,_ in F]; k0=len(F); F+=stitch(o1,o2,[ang(i) for i in o1],[ang(i) for i in o2])
    i0=next(i for i,q in enumerate(F) if c in q); P=[V[i] for i in F[i0]]
    if np.cross(P[1]-P[0],P[2]-P[0])@np.array([1,-.5,0])<0: F[i0]=F[i0][::-1]
    F=orient(F,i0); FF=[]; UV=[]
    for k,q in enumerate(F):
        if k>=k0 and (all(i>=h or i in (0,n,n+1,n-1) for i in q) or sum(i>=h for i in q)>1 and np.mean([V[i][2] for i in q])>370): FF.append(q); UV.append(side_uv([V[i] for i in q])); continue
        FF.append(q); UV.append([FACE.at.uv(r,min(.98,max(.02,(V[i][1]+8)/26)),min(.98,max(.02,(377-V[i][2])/41))) for i in q])
    FACE.add([np.array([p[0],p[1],float(unz(p[2]))]) for p in V],FF,UV,w_head,flip=False,mirror=True)
ear_mesh()
def neck_mesh():   # 목: 턱 밑 구멍의 가장자리에서 바로 이어져 내려옴
    Z=((437,15,12,17),(412,15,14,17),(402,14.5,14,16),(386,17,16,17)); P=np.array([[ring(W,D,B,t,z) for t in np.linspace(-math.pi,math.pi,13)] for z,W,D,B in Z]); r=FACE.at.alloc(110,60); FACE.at.paint(r,P,skin((398,410)))
    top=[np.array(p,float) for p in NECK_HOLE]; top=[p*np.array([-1,1,1]) for p in top[:0:-1]]+top; e=top[-1]; top+=[np.array([0,16.,e[2]])]   # 뒤 가운데 점은 머리카락에 가려짐
    V=[np.array([p[0],p[1],float(unz(p[2]))]) for p in top]; n=len(V); rows=[]
    for k in (2,3): rows.append(list(range(len(V),len(V)+12))); V+=[P[k][j] for j in range(12)]
    ua=lambda i:(math.atan2(V[i][0],-(V[i][1]-1))/(2*math.pi)+.5)%1; A=sorted(range(n),key=ua); F=stitch(A,rows[0],[ua(i) for i in A],[j/12 for j in range(12)])
    F+=[[rows[0][j],rows[0][(j+1)%12],rows[1][(j+1)%12],rows[1][j]] for j in range(12)]; k=len(F)-6; c=np.mean([V[i] for i in F[k]],axis=0); q=[V[i] for i in F[k]]
    if np.cross(q[1]-q[0],q[2]-q[0])@np.array([c[0],c[1],0])<0: F[k]=F[k][::-1]
    F=orient(F,k); UV=[]
    for q in F:
        u=[ua(i) for i in q]; u=[x+1 if max(u)-x>.5 else x for x in u]; UV.append([FACE.at.uv(r,min(1,x),float(np.interp(-V[i][2],[-437,-412,-402,-386],[0,1/3,2/3,1]))) for x,i in zip(u,q)])
    FACE.add(V,F,UV,lambda p:norm({'Neck':1}) if p[2]<405 else norm({'Head':.6,'Neck':.4}),flip=False)
neck_mesh()
# 다리
def leg_paint(U,V,X,Y,Z):
    c=flat(U,SK); Zf=fz(Z); c=mix(c,hexc('e6bcb9'),sstep(122,146,Zf)*.85); f=(np.abs(U-.5)<.25); return mix(c,hexc('f7c9c3'),np.exp(-((U-.5)/.075)**2-((Zf-103)/5)**2)*f*.6)
el=lambda z,cx,cy,r,ry,n:[np.array([cx+r*math.sin(t),cy-ry*math.cos(t),z]) for t in np.linspace(-math.pi,math.pi,n+1)]
# 팔꿈치는 SD 유니티짱의 분할을 그대로, 무릎은 같은 겉면을 고른 격자로 다시 나눠 사용 (extract_joints.py 로 추출, 유니티짱 라이선스 적용 데이터)
def joint(part,m,size,painter,wf,ax0,ax1,ext,scale=1.,keep=None,level=None,regrid=None,shape=None):
    # ext(p): 위쪽 가장자리 고리를 안쪽 링으로 늘릴 위치. UV 는 축 둘레 각도 x 축 방향
    ax0=np.array(ax0,float); d=np.array(ax1,float)-ax0; Ln=np.linalg.norm(d); d/=Ln; V=[np.array(p,float) for p in m['V']]; F=[list(f) for f in m['F']]
    V=[ax0+d*((p-ax0)@d)+(p-ax0-d*((p-ax0)@d))*scale for p in V]
    if keep: F=[f for f in F if any(keep(V[i]) for i in f)]
    E={(i,j) for f in F for i,j in zip(f,f[1:]+f[:1])}; nx={i:j for i,j in E if (j,i) not in E}; loops=[]
    while nx:
        s=next(iter(nx)); l=[]
        while s in nx: l.append(s); s=nx.pop(s)
        loops.append(l)
    top=min(loops,key=lambda l:np.mean([(V[i]-ax0)@d for i in l])); new={}
    if level:   # 높이가 level 보다 낮은 정점을 높은 정점들이 이루는 단면까지 먼저 올림 (홈이 생겨 외곽선이 비치는 것을 막음)
        cx,cy=np.mean([V[i][:2] for i in top],axis=0); pa=lambda p:math.atan2(p[0]-cx,-(p[1]-cy)); hi_=[i for i in top if V[i][2]>=level]; ha=[pa(V[i]) for i in hi_]; up={}
        for i in top:
            if V[i][2]>=level: up[i]=i; continue
            a=pa(V[i]); rr,zz=[float(np.interp(a,*map(list,zip(*sorted(zip(ha,q)))),period=2*math.pi)) for q in ([math.hypot(V[k][0]-cx,V[k][1]-cy) for k in hi_],[V[k][2] for k in hi_])]
            up[i]=len(V); V.append(np.array([cx+rr*math.sin(a),cy-rr*math.cos(a),zz]))
        F+=[[j,i,up[i],up[j]] for i,j in zip(top,top[1:]+top[:1]) if up[i]!=i or up[j]!=j]; top=[up[i] for i in top]
        F=[[k for n_,k in enumerate(f) if k not in f[:n_]] for f in F]
    for i in top: new[i]=len(V); V.append(np.array(ext(V[i]),float))
    F+=[[j,i,new[i],new[j]] for i,j in zip(top,top[1:]+top[:1])]
    if regrid:   # 겉면을 높이별로 재서 고른 사각형 격자로 다시 나눔. regrid: (높이 목록, 둘레 칸 수, 마지막 고리를 축 방향으로 내릴 높이)
        zs,n,zb=regrid; bt=BVHTree.FromPolygons([Vector(p) for p in V],F); G=[]
        for z in zs:
            hit=lambda c,t:bt.ray_cast(Vector((c[0],c[1],z)),Vector((math.sin(t),-math.cos(t),0)))[0]
            c=ax0[:2]+d[:2]*((z-ax0[2])/d[2])
            for _ in range(4): q=np.array([hit(c,t)[:2] for t in np.linspace(0,2*math.pi,24,endpoint=False)]); c=(q.min(0)+q.max(0))/2
            G.append([np.array(hit(c,-math.pi+2*math.pi*j/n)) for j in range(n)])
            if shape: G[-1]=[shape(q,c,z,-math.pi+2*math.pi*j/n) for j,q in enumerate(G[-1])]
        m_=np.mean(G[-1],axis=0); G.append([m_+(p-m_)*.78+d*((zb-zs[-1])/d[2]) for p in G[-1]])   # 부츠를 뚫지 않게 안으로 줄임
        V=[p for r_ in G for p in r_]; F=[[i*n+j,i*n+(j+1)%n,(i+1)*n+(j+1)%n,(i+1)*n+j] for i in range(len(zs)) for j in range(n)]
    e1=np.cross(d,[0,1.,0]); e1/=np.linalg.norm(e1); e2=np.cross(e1,d); e2=e2 if e2[1]>0 else -e2
    T=[(p-ax0)@d for p in V]; lo,hi=min(T),max(T); A=[math.atan2((p-ax0)@e1,-(p-ax0)@e2)/(2*math.pi)+.5 for p in V]
    r=part.at.alloc(*size); g=np.array([[ax0+d*t+20*(math.sin(a)*e1-math.cos(a)*e2) for a in np.linspace(-math.pi,math.pi,13)] for t in np.linspace(lo,hi,9)]); g[...,2]=unz(g[...,2]); part.at.paint(r,g,painter)
    UV=[]
    for f in F:
        a=[A[i] for i in f]; a=[x+1 if max(a)-x>.5 else x for x in a]; UV.append([part.at.uv(r,min(.995,x),(T[i]-lo)/(hi-lo)) for x,i in zip(a,f)])
    part.add([np.array([p[0],p[1],float(unz(p[2]))]) for p in V],F,UV,wf,mirror=True)
LEG0=[list(p) for p in JT['leg']['V']]
def leg_ext(p): t=math.atan2(p[0]-44,-(p[1]+22)); return (39+18.5*math.sin(t),-14-21.5*math.cos(t),163)   # 치마에 가려지는 윗부분은 가늘게 해 치마를 뚫지 않게 함
JT['leg']['V']=[[52+(x-52)*k,2+(y-2)*k,z] for x,y,z in JT['leg']['V'] for k in [1 if z>66 else .72]]   # 부츠 속에 숨는 종아리는 가늘게
def leg_shape(p,c,z,t):   # 허벅지는 가장 굵은 곳이 꺾이지 않게 둥글리고, 무릎은 앞을 살짝 내밀고 그 위아래와 오금을 조금 들어가게 함
    k=float(np.interp(z,[118,133,142,151,162],[1,.965,1.035,1.05,1])); g=lambda a,w:math.exp(-((z-a)/w)**2); f=math.exp(-(t/.75)**2); b=math.exp(-((math.pi-abs(t))/.8)**2)
    dy=float(np.interp(z,[74,85,94.5,101.5,108.5,118,133,142,151,162],[0,2.5,6,8.5,9,8.8,9.3,7,4,.5]))   # 앞으로 나와 있던 허벅지·무릎을 뼈 위치로 당겨 S 자로 휘어 보이지 않게 함
    return np.array([c[0]+(p[0]-c[0])*k,c[1]+(p[1]-c[1])*k+dy-f*(1.9*g(104,7)-.9*g(88,7)-.7*g(119,6))-b*1.1*g(101,8),p[2]])
joint(FACE,JT['leg'],(200,160),leg_paint,w_leg,(42,-14,166),(52,2,40),leg_ext,keep=lambda p:p[2]>64,level=125,shape=leg_shape,regrid=((162.5,151,142,133,118,108.5,101.5,94.5,85,74,65),12,50))
# 유니티짱 종아리 단면 실측 (높이, x 최소/최대, y 최소/최대). 부츠가 이 선을 따라 발목까지 완만하게 이어짐
LS=np.array([(16,37,61,-12.5,18.2),(20,36.7,62,-11.8,17.8),(25,36.4,63.2,-12,18.1),(30,36.4,64.5,-13.2,18.3),(36,36.5,66,-14.4,18.6),(42,35.9,67.6,-16.1,18.9),(48,35.1,69,-18.2,19.1),(54,34.3,70.4,-20.3,19.2),(60,33.4,71.9,-22.5,19.3),(66,32.9,72.4,-25,19.4),(72,32.5,73,-27.6,18.3),(78,32,72.4,-31.2,16.9),(86,30.5,70.8,-35.6,13.3)],float)
def leg_sec(z,m): a,b,c,d=[float(np.interp(z,LS[:,0],LS[:,k])) for k in range(1,5)]; return ((a+b)/2,(c+d)/2,(b-a)/2*1.04+m,(d-c)/2*1.04+m)

# ---------------------------------------------------------------- 의상
OL,OLD,LINE='857a5b','675d43','3b3226'; BR,BRD='614644','49322f'
# 재킷 단면 (높이, 반폭, 앞, 뒤). 가슴이 가장 나오고 벨트 위에서 천이 살짝 얹힌 뒤 허리에서 잘록해짐. 가로줄은 척추 관절(245, 285, 325) 둘레에 몰아 접힐 자리를 만듦
JK=[(396,17,18,17),(386,34,29,24),(372,41,37,29),(359,43,41.5,31.5),(345,43.5,45.5,33),(328,41.5,45,32.5),(314,41.8,46,33),(303,39.5,43,31),(279,44.5,47,34.5),(264,50.5,53,40),(248,56.5,58.5,46.5),(230,62.5,63,52),(211,69,68,57)]
JA=[rad(a) for a in (0,17,36,58,84,113,146,180)]; JA=[-a for a in JA[:0:-1]]+JA   # 세로줄: 보이는 앞쪽은 촘촘히, 코트에 가리는 등쪽은 성기게
def T(cx,cy): return (cx/3+95-265,584-(cy/3+175))
def drape(c,d,w,m,dk='5f5539',lt='978c6a'):   # 천 주름 하나: 접힌 선(d=0)에서 +쪽으로 번지는 그늘과 -쪽의 밝은 면
    c=mix(c,hexc(lt),np.exp(-((d+.45*w)/(.38*w))**2)*m*.55); return mix(c,hexc(dk),sstep(-.12*w,.06*w,d)*sstep(w,0,d)*m)
def paint_jacket(U,V,X,Y,Z):
    f=(Y<0)*1.; c=flat(U,OL); c=mix(c,hexc(OLD),sstep(26,46,np.abs(X))*(Z>300)*.6); c=mix(c,hexc(OLD),sstep(282,272,Z)*sstep(262,274,Z)*.7); c=mix(c,hexc(OLD),sstep(360,385,Z)*.6)
    for a_,z0,sl,m in ((24,292,.35,.5),(40,300,.5,.45)): c=drape(c,(Z-z0+sl*(np.abs(X)-a_)+2*(X>0))/5,1.,np.exp(-((np.abs(X)-a_)/9)**2)*f*m)   # 벨트 위에서 눌린 주름
    for a_,m in ((14,.45),(50,.5)): q=np.clip((274-Z)/62,0,1); c=drape(c,(np.abs(X)-a_-6*q)/11,.2+.8*q,sstep(0,.3,q)*f*m)   # 벨트 밑에서 퍼지는 주름
    st=lambda pts,w=.55,cl=False:stroke(X,Z,[T(*p) for p in pts],w,closed=cl)*f
    # 여밈선, 앞트임
    c=mix(c,hexc(LINE),st([(480,130),(472,330)])*.8); c=mix(c,hexc(LINE),st([(476,395),(480,470),(493,513)])*.9)
    sl=polymask(X,Z,[T(493,508),T(520,625),T(462,625)])*f; c=mix(c,hexc('4d4531'),sl); c=mix(c,hexc(LINE),st([(462,610),(493,508),(520,610)],.7))
    # 라펠
    for sg in (1,-1):
        lp=[(sg*x,z) for x,z in ((3,372),(24,392),(30,376),(19,361),(3,356))]; m=polymask(X,Z,lp)*f; c=mix(c,hexc('8d8263'),m*.8); c=mix(c,hexc(LINE),stroke(X,Z,lp,.5,closed=True)*f*.85)
        # 가슴 주머니
        cp=[(sg*x,z) for x,z in ((12,331),(34,333),(34,325),(23,321),(12,324))]; c=mix(c,hexc(LINE),stroke(X,Z,cp,.45,closed=True)*f*.55)
    # 아래 주머니
    for sg in (1,-1):
        q=lambda pts:[(sg*x,z) for x,z in pts]
        body=q([(33,268),(57,270),(65,226),(43,222)]); fl=q([(31,271),(59,273),(62,255),(35,253)])
        c=mix(c,hexc('7a7053'),polymask(X,Z,body)*f*.7); c=mix(c,hexc(LINE),stroke(X,Z,body,.55,closed=True)*f)
        c=mix(c,hexc('8c8162'),polymask(X,Z,fl)*f); c=mix(c,hexc(LINE),stroke(X,Z,fl,.6,closed=True)*f)
    # 사선 가죽끈
    a,b=T(420,190),T(625,345); c=mix(c,hexc('35241f'),stroke(X,Z,[a,b],6.3)*f); c=mix(c,hexc('6d4b45'),stroke(X,Z,[a,b],5.4)*f)
    bk=[T(470,240),T(492,217),T(522,240),T(500,266)]; c=mix(c,hexc('c9bfae'),stroke(X,Z,bk,.9,closed=True)*f)
    c=mix(c,hexc(LINE),ln(Z-213.5,.4)*.6*(1-sl)); c=mix(c,hexc(LINE),sstep(212.2,211.2,Z))
    return c
def rows(T_): return [[ring(W,D,B,t,z) for t in JA] for z,W,D,B in T_]
BODY.grid(rows(JK),(400,330),paint_jacket,w_jacket,closed=True,drop=lambda p:p[1]>14 and p[2]>300)
# 치마: 정면 가운데 판에서 좌우로 접혀 나가는 대칭 주름 10개 (유니티짱처럼 판마다 실제로 접힘). 판 바깥 모서리 E -> 판 밑으로 접힌 골 C -> 다음 판 가운데 M
SKC=[(0,'M')]+[(a,k) for e in (18,54,90,126,162) for a,k in ((e,'E'),(e,'C'),(e+18,'M'))]; SKC=[(-a,k) for a,k in SKC[:0:-1]]+SKC
def paint_skirt(U,V,X,Y,Z):
    c=flat(U,'756a4d'); u=U*(len(SKC)-1)
    for j,(a,k) in enumerate(SKC):
        if k!='C': continue
        sg=1 if a>0 else -1; d=(u-j)*sg   # d<0: 접혀 들어간 면, d>0: 골에서 다음 판으로
        c=mix(c,hexc('4c432f'),((d<=0)&(d>=-1))*1.); c=mix(c,hexc('534a34'),(d>0)*np.clip(1-d/1.1,0,1)**1.5*(.55+.35*V)*(d<1.1))
        c=mix(c,hexc('857a5a'),np.exp(-((d+1.35)/.28)**2)*(d<-1)*.6); c=mix(c,hexc(LINE),ln(d+1,.035,.03)*.55)
    c=mix(c,hexc('4c432f'),sstep(198,213,Z)*.85)
    return mix(c,hexc(LINE),sstep(.975,.985,V)*.8)
sk=[]
for z,W,D,B in ((222,58.5,57.5,47.5),(205,67.3,65.3,54.5),(171,83,78,67)):
    q=(232-z)/61; row=[]
    for a,k in SKC:
        m,da,dz={'E':(1+.045*q**3,0,-1.2),'C':(1-.1*q,.03*(1-q)-.07*q,1.6),'M':(1+.005*q,0,-.4)}[k]
        row.append(ring(W*m,D*m,B*m,rad(a)+da*(1 if a>0 else -1),z+dz*q**2))
    row[-1]=row[0].copy(); sk.append(row)
BODY.grid(sk,(380,110),paint_skirt,w_jacket,closed=True)
BODY.grid([sk[2],[np.array([0,0,196.]) for _ in sk[2]]],(24,24),dark('332c22'),w_skirt,closed=True,flip=True)
# 벨트
def paint_belt(U,V,X,Y,Z):
    c=flat(U,'65463f'); c=mix(c,hexc('7d5a51'),ln(V-.35,.12,.2)*.6); c=mix(c,hexc('35231f'),1-sstep(.03,.1,np.minimum(V,1-V))); return mix(c,hexc('452e29'),ln(V-.16,.02,.03)*.6+ln(V-.84,.02,.03)*.6)
BODY.grid(rows([(302.5,39.8,43.3,31.3),(302,43,46.5,34.5),(279,47.6,50.3,37.8),(278.5,44.5,47,34.5)]),(300,44),paint_belt,lambda p:W_BELT,closed=True)
def box(part,c,r,u,n,hx,hz,d,colr,wf,mirror=False,taper=1.):
    c,r,u,n=[np.array(q,float) for q in (c,r,u,n)]
    P=[[c+r*x*k+u*z*k+n*e for x,z in ((-hx,-hz),(hx,-hz),(hx,hz),(-hx,hz),(-hx,-hz))] for e,k in ((0,1),(d,taper))]
    part.grid(P,(16,16),dark(colr) if isinstance(colr,str) else colr,wf,closed=True,cap1=True,mirror=mirror)
X_,Z_,F_=(1,0,0),(0,0,1),(0,-1,0)
# 버클: 벨트 앞면의 기울기를 따르는 사각 틀 하나 + 걸쇠. 단면은 바깥 뒤 -> 바깥 앞 -> 안쪽 앞 -> 안쪽 뒤
BKY=lambda z,e:-(46.5+(302-z)*.165)-e   # 벨트 앞면에서 e 만큼 앞으로 나온 y
def paint_buckle(U,V,X,Y,Z): c=mix(flat(U,'bdb5b0'),hexc('7d7673'),1-sstep(.3,.36,V)); c=mix(c,hexc('6b6461'),sstep(.64,.7,V)); return mix(c,hexc('d6d0cb'),np.exp(-((V-.42)/.04)**2)*.7)
BODY.grid([[np.array([x*hx,BKY(290.5+y*hz,e),290.5+y*hz]) for x,y in ((-1,-1),(1,-1),(1,1),(-1,1),(-1,-1))] for hx,hz,e in ((12.4,13.4,-2.4),(11.9,12.9,2.6),(9.2,10.1,2.6),(9.2,10.1,-.8))],(96,30),paint_buckle,lambda p:W_BELT,closed=True)
box(BODY,(-2.6,BKY(290.5,.2),290.5),X_,(0,.163,.987),(0,-.987,.163),7.6,1.3,3.2,'a8a09b',lambda p:W_BELT,taper=.9)
def button(z,y):
    P=[[np.array([-1+r*math.sin(t),-y-e,z+1.26*r*math.cos(t)]) for t in np.linspace(0,2*math.pi,7)] for r,e in ((4,0),(3.2,2.4))]
    BODY.grid(P,(20,20),lambda U,V,X,Y,Z:mix(flat(U,'d3a64a'),hexc('8a6524'),1-sstep(0,.45,V)),lambda p:w_jacket((0,0,z)),closed=True,cap1=True)
for z,y in ((345,45),(313,45.4),(265,52.2)): button(z,y)
# 셔츠 깃, 넥타이
def arc(W,D,B,ae,n,zf): return [ring(W,D,B,a,zf(a)) for a in np.linspace(ae,2*math.pi-ae,n)]
fr=lambda a,p=2:max(0,math.cos(a))**p
BODY.grid([arc(17.5,18,19,.10,13,lambda a:405.5-3*fr(a)),arc(20.5,24,21,.18,13,lambda a:399-5*fr(a)),arc(23,36,24,.34,13,lambda a:394-20*fr(a,5))],(150,50),lambda U,V,X,Y,Z:mix(flat(U,'ddd5d0'),hexc('8f8586'),1-sstep(0,.05,np.minimum(np.minimum(U,1-U),1-V))),lambda p:norm({'Neck':.5,'Spine2':.5}),thick=1.6,inner=((40,20),dark('a89f9e')))
tie=lambda U,V,X,Y,Z:mix(flat(U,'5d5439'),hexc('3a3323'),1-sstep(0,.1,np.minimum(U,1-U)))
BODY.tube([(0,-22,396),(0,-29,389),(0,-35,380),(0,-37,376),(0,-41,366),(0,-42,357)],[(4,0,0),(7,0,0),(4.5,0,0),(5,0,0),(8,0,0),(6,0,0)],[(0,2,0),(0,4,0),(0,3.4,0),(0,2.5,0),(0,2.5,0),(0,1.5,0)],6,(40,50),tie,w_const('Spine2'),cap0=True,cap1=True)
# 체인
def chain(U,V,X,Y,Z): return mix(flat(U,'d9d3c6'),hexc('5a5145'),(np.abs((V*10)%1-.0)<.16)*.9+(np.abs((V*10)%1-1)<.16)*.9)
CN=[(x,-47.5-3*(1-(x/24)**2),373-9*(1-(x/24)**2)) for x in np.linspace(-24,24,9)]
BODY.tube(CN,[(0,0,1.7)]*9,[(0,1.3,0)]*9,3,(20,160),chain,w_const('Spine2'))
# 코트
CT=[(394,20,24,20,.75,0),(380,45,37,28,.52,0),(345,50,49,38,.74,0),(302,55,55,42,.90,0),(276,64,64,50,.86,0),(248,77,75,59,.90,0),(220,92,82,69,.92,0),(182,116,78,82,.86,0),(143,140,64,95,.74,36)]
CT=sorted([c for c in CT if c[0]!=345]+[(z,)+tuple(float(np.interp(z,[c[0] for c in CT][::-1],[c[k] for c in CT][::-1])) for k in range(1,6)) for z in (361.5,341,321.4)],key=lambda c:-c[0])
def coat_pts():
    out=[];n=18
    for i,(z,W,D,B,ae,dr) in enumerate(CT):
        row=[]; q=max(0,(276-z)/133)
        for a in np.linspace(ae,2*math.pi-ae,n+1):
            k=1+.035*q*math.cos(4*(a-math.pi)); jb=round(abs(a-math.pi)/((math.pi-ae)/9)); pl=min(1,max(0,(262-z)/60)); k+={1:.05,2:-float(np.interp(z,[143,182,220],[.16,.11,.13])),3:.03}.get(jb,0)*pl; s=abs(a-math.pi)/(math.pi-ae)
            if jb==2: a=math.pi+(a-math.pi)*(1-.3*pl)   # 골을 안쪽 모서리 바로 밑으로 당겨, 천이 접혀 들어간 맞주름이 되게 함
            p=ring(W*k,D*k,B*k,a,z-dr*float(sstep(.62,1,np.array(s)))-(3*math.sin(a)**2 if dr else 0)+({1:-1.5,2:4.,3:-1.}.get(jb,0) if dr else 0)); row.append(p)
        out.append(row)
    return out
def paint_coat(U,V,X,Y,Z):
    c=flat(U,OL); c=mix(c,hexc('766b4e'),sstep(200,310,Z)*.8); c=mix(c,hexc('4d4430'),sstep(284,306,Z)*.85)
    e=np.minimum(U,1-U)*2
    s_=U*18-9; j=np.abs(s_); t=np.clip((262-Z)/119,0,1); c=mix(c,hexc('766b4d'),sstep(185,143,Z)*.45)
    for a_,b_,w,z0,m in ((3.9,.25,.85,232,.6),(5.35,.1,.7,262,.5),(7.35,.3,.75,240,.55)):   # 허리에서 밑단으로 벌어지는 주름. 좌우를 조금 어긋나게 해 기계적으로 보이지 않게 함
        zz=z0-9*(s_>0); q=np.clip((zz-Z)/(zz-143),0,1); c=drape(c,j-(a_+b_*q+.18*(s_>0)),.15+w*q,sstep(0,.3,q)*m)
    for a_,z0,sl,m in ((4.6,262,7.,.5),(6.3,266,-6.,.45)):   # 겨드랑이 밑에서 당겨지는 짧은 주름
        c=drape(c,(Z-z0-sl*(j-a_))/6,1.,np.exp(-((j-a_)/.75)**2)*m)
    c=mix(c,hexc('5b5139'),ln(e-.055,.004,.004)*.7); c=mix(c,hexc(LINE),1-sstep(.004,.012,e))
    # 옆 사선 주머니
    pk=[(-10,240),(32,246),(44,200),(4,192)]; m=(np.abs(X)>50); c=mix(c,hexc(LINE),stroke(Y,Z,pk,.5,closed=True)*m*.7); c=mix(c,hexc(LINE),stroke(Y,Z,[(-7,228),(35,234)],.4)*m*.6)
    # 뒤 맞주름: 안으로 접혀 들어간 그늘
    jo=np.interp(Z,[143,182,220,248,262],[3.1,2.9,2.5,1.75,1.1]); on=sstep(263,256,Z)   # 접힌 모서리(1번 열)에서 가장 어둡고 바깥으로 갈수록 옅어짐
    c=mix(c,hexc('968b69'),np.exp(-((j-.72)/.2)**2)*sstep(262,225,Z)*.5)
    c=mix(c,hexc('453d2a'),sstep(.985,1.02,j)*(1-sstep(1+.4*(jo-1),jo,j))*on*.9); c=mix(c,hexc(LINE),ln((j-1)*(18+18*t),.55)*on*.8)
    return mix(c,hexc(LINE),sstep(.992,.997,V))
# 진동 둘레: 1~4행, 2~5열(반대쪽은 13~16열)의 면 9개를 비우고 그 둘레 12점에 소매를 바로 이음. 재킷에 가려지는 위쪽 안감은 만들지 않음
ARMC=np.array([48,2,276.])
def w_coat_arm(p): q=fp(p); k=.5*(1-float(sstep(14,40,np.linalg.norm(np.array([abs(q[0]),q[1],q[2]])-ARMC)))); return lerpw(w_coat(p),norm({side(p)+' Clavicle':.3,side(p)+' UpperArm':.7}),k)
def coat_skip(l,i,j): return i<4 and 2<=j<=15 if l else 1<=i<=3 and (2<=j<=4 or 13<=j<=15)
BODY.grid(coat_pts(),(540,300),paint_coat,w_coat_arm,skip=coat_skip,thick=3,inner=((120,90),lambda U,V,X,Y,Z:mix(flat(U,'3d3634'),hexc('2c2626'),sstep(.4,1,1-V))))
# 케이프
CP=[(397,21,25,21,.92,0),(390,38,35,30,.66,2),(378,66,44,41,.66,6),(355,83,53,53,.46,12),(330,97,57,63,.47,18),(303,107,59.5,70,.50,30),(292,109,61,73,.50,37)]
def cape_pts(): return [[ring(W,D,B,a,z+up*math.sin(a)**2) for a in np.linspace(ae,2*math.pi-ae,17)] for z,W,D,B,ae,up in CP if z!=390]
def paint_cape(U,V,X,Y,Z):
    c=flat(U,BR); e=np.minimum(U,1-U)*2; c=mix(c,hexc('6f5250'),np.exp(-((V-.42)/.16)**2)*.6); c=mix(c,hexc(BRD),sstep(.62,1,V)*.45)
    c=mix(c,hexc('452e2f'),sstep(.34,.12,V)*.55)   # 깃 밑 그늘
    for k,v0,w,m in ((.30,.45,.075,.6),(.52,.3,.10,.75),(.76,.38,.095,.75)):   # 어깨에서 밑단으로 벌어지는 주름
        q=np.clip((V-v0)/(1-v0),0,1); c=drape(c,e-k-.03*q*(k-.5)-.02*(U>.5),.02+w*q,sstep(0,.35,q)*m,'472f31','7d5e5a')
    q=np.clip((V-.35)/.65,0,1); c=drape(c,U-.512-.012*q,.01+.05*q,sstep(0,.4,q)*.6,'472f31','7d5e5a')   # 등 가운데는 한 줄만
    c=mix(c,hexc('8a6a64'),ln(V-.915,.004,.005)*.8*(e>.06)+ln(e-.06,.004,.005)*.8*(V<.915)); return mix(c,hexc('2b1b1a'),np.maximum(1-sstep(.006,.016,e),sstep(.982,.992,V)))
BODY.grid(cape_pts(),(500,190),paint_cape,w_cape,thick=3,inner=((90,50),dark('392927')))
def paint_collar(U,V,X,Y,Z):
    e=np.minimum(U,1-U)*2; c=mix(flat(U,'694c49'),hexc('54393a'),V*.6); return mix(c,hexc('2b1b1a'),np.maximum(1-sstep(.01,.03,e),sstep(.92,.97,V)))
BODY.grid([arc(22,26,23,.80,13,lambda a:402-4*fr(a)),arc(29,33,28,.76,13,lambda a:402-8*fr(a)),arc(51,53,42,.62,13,lambda a:395-15*fr(a)),arc(63,61,48,.52,13,lambda a:388-34*fr(a,3))],(300,56),paint_collar,w_cape,thick=2.2,inner=((60,20),dark('392927')))
# 소매
A=np.array(JF['Hand'],float)-np.array(JF['UpperArm']); A/=np.linalg.norm(A); AY=np.cross(A,[0,1,0]); AY/=np.linalg.norm(AY); AX=np.cross(AY,A)
sh=np.array(JF['UpperArm'],float)
def sleeve_paint(U,V,X,Y,Z):   # U: .5 겨드랑이 쪽, 0/1 어깨 위쪽, .25 앞. V: 어깨 -> 소맷단 (팔꿈치 .65)
    u=np.abs(U-.5)*2; c=flat(U,OL); c=mix(c,hexc('91866a'),sstep(.55,.95,u)*sstep(.35,.6,V)*.6); c=mix(c,hexc('665c41'),sstep(.5,.05,u)*.6)
    for uc,v0,sl,w,m in ((.27,.60,.30,.11,.7),(.30,.72,-.25,.10,.65),(.70,.66,.28,.10,.5),(.62,.80,-.2,.08,.45)):   # 팔꿈치 안쪽으로 모이는 주름
        c=drape(c,V-v0-sl*(U-uc),w,np.exp(-((U-uc)/.15)**2)*m)
    c=mix(c,hexc('6b6146'),sstep(.90,.99,V)*.6); return mix(c,hexc('4f4631'),1-sstep(.25,.55,V))
def cuff_ring(t,r): return [sh+A*t+AX*r*math.sin(x)-AY*r*math.cos(x) for x in np.linspace(0,2*math.pi,13)[:-1]]
CUFF=((78,17),(79,22),(101,21.8),(102.5,21),(102.5,14.6)); SHIRT=((102.5,14.6),(108,15),(108,13),(99,12))   # 이웃한 고리를 똑같이 맞춰 한 덩어리로 붙음
def sleeve():   # 코트 진동 둘레 -> 어깨 -> 유니티짱 팔꿈치 분할 -> 소맷단 첫 고리
    m=JT['arm']; V=[np.array(p,float) for p in m['V']]; V=[sh+A*((p-sh)@A)+(p-sh-A*((p-sh)@A))*.88 for p in V]; T=[(p-sh)@A for p in V]; F=[list(f) for f in m['F'] if all(30<=T[i]<=70 for i in f)]
    E={(i,j) for f in F for i,j in zip(f,f[1:]+f[:1])}; nx={i:j for i,j in E if (j,i) not in E}; L=[]
    while nx:
        k=next(iter(nx)); l=[]
        while k in nx: l.append(k); k=nx.pop(k)
        L.append(l)
    L.sort(key=lambda l:np.mean([T[i] for i in l])); assert [len(l) for l in L]==[12,12],[len(l) for l in L]
    def match(l,Q):   # 고리 l 의 각 점에 짝이 되는 Q 의 점 (가장 덜 비틀리는 짝)
        return min(([Q[(o+d*i)%12] for i in range(12)] for o in range(12) for d in (1,-1)),key=lambda c:sum(np.linalg.norm(V[i]-q)**2 for i,q in zip(l,c)))
    def strip(a,b): F.extend([a[(i+1)%12],a[i],b[i],b[(i+1)%12]] for i in range(12))
    def put(P): V.extend(P); return list(range(len(V)-len(P),len(V)))
    C=[[fp(p) for p in row] for row in coat_pts()]; H=[C[1][j] for j in (2,3,4,5)]+[C[2][5],C[3][5]]+[C[4][j] for j in (5,4,3,2)]+[C[3][2],C[2][2]]
    H=match(L[0],H); M=[]
    for i,h in zip(L[0],H): q=(V[i]+h)/2; u=V[i]-sh-A*T[i]; M.append(q+AY*2.6*max(0,float(u@AY)/np.linalg.norm(u)))   # 어깨 위를 살짝 둥글게
    mid=put(M); strip(L[0],mid); strip(mid,put(H)); strip(L[1],put(match(L[1],cuff_ring(*CUFF[0]))))
    ms={tuple(np.round(p,1)) for p in M}
    def wf(p):
        q=fp(p); k=tuple(np.round([abs(q[0]),q[1],q[2]],1)); return norm({'Spine2':.2,side(p)+' Clavicle':.2,side(p)+' UpperArm':.6}) if k in ms else w_arm(p)
    rg=BODY.at.alloc(200,130); BODY.at.paint(rg,np.zeros((2,2,3)),sleeve_paint); used=sorted({i for f in F for i in f}); an={i:math.atan2((V[i]-sh)@AX,-(V[i]-sh)@AY)/(2*math.pi)+.5 for i in used}; UV=[]
    for f in F:
        a=[an[i] for i in f]; a=[x+1 if max(a)-x>.5 else x for x in a]; UV.append([BODY.at.uv(rg,min(.995,x),min(1,max(0,((V[i]-sh)@A+4)/91))) for x,i in zip(a,f)])
    BODY.add([np.array([p[0],p[1],float(unz(p[2]))]) for p in V],F,UV,wf,mirror=True)
sleeve()
def cuff_paint(U,V,X,Y,Z):
    u=np.minimum(U,1-U)*2; c=mix(mix(flat(U,'8a7f60'),hexc('988d6c'),sstep(.5,.9,u)*.5),hexc('675d42'),sstep(.42,.05,u)*.65)   # 팔 아래쪽 그늘, 위쪽 밝은 면
    return mix(mix(c,hexc(LINE),1-sstep(.02,.06,np.minimum(V,1-V))),hexc(LINE),ln(V-.55,.006,.012)*.8)
for rs,size,pt_ in ((CUFF,(200,56),cuff_paint),(SHIRT,(60,16),dark('ddd5d0'))): BODY.tube([sh+A*t for t,_ in rs],[AX*q for _,q in rs],[AY*q for _,q in rs],12,size,pt_,w_arm,mirror=True,fin=True)
# 장갑
wr=np.array(JF['Hand'],float); H=np.array([.78,-.02,-.62]); H/=np.linalg.norm(H); HT_=np.cross(H,[0,1,0]); HT_/=np.linalg.norm(HT_); HW=np.cross(HT_,H)
if HW[1]>0: HW=-HW          # 엄지 방향(앞)
if HT_[2]<0: HT_=-HT_       # 손등 방향(위)
GL='4a494f'
# 손 뼈 위치 (기존 애니메이션과 맞춰야 하므로 바꾸지 않음). 값은 손목 기준 (손끝 방향 h, 엄지 쪽 w, 손등 쪽 t)
FJ={}
def finger(k,b,d,L): d=d/np.linalg.norm(d); FJ[k]=[b,b+d*L*.42,b+d*L*.72]
for k,o,L in ((1,9,15.5),(2,3,17),(3,-3,16),(4,-8.8,13)): finger(k,wr+H*19+HW*o,H+HW*o*.012-HT_*.05,L)
finger(0,wr+H*6+HW*9,H*.72+HW*.62-HT_*.35,16.5)
# 손: SD 유니티짱의 구조를 참고해 새로 만든 한 덩어리 메시 - 두툼한 손바닥, 가운데가 높은 손등 아치,
# 손가락 사이에서 갈라져 끝으로 가늘어지며 안쪽으로 살짝 굽은 손가락, 손바닥 살에서 이어져 나오는 엄지
def hand_mesh():
    V=[]; Wt=[]; F=[]
    def vt(h,w,t,wt): V.append(np.array([h,w,t],float)); Wt.append(wt); return len(V)-1
    # 손바닥 고리: 손등 쪽 9점 + 손바닥 쪽 9점. 짝수 번째는 손가락 경계, 홀수 번째는 손가락 가운데
    an=[rad(24+k*132/8) for k in range(9)]; R=[]
    for h,cw,hw,tp,bt,wt in ((-8,0,10.6,9.6,9.8,{'Forearm':1}),(2,.2,10.8,9.4,10.2,{'Forearm':.25,'Hand':.75}),(9.5,.4,13.2,10.2,11.2,{'Hand':1}),(16.5,.4,14.4,10.2,9.4,{'Hand':1})):
        R.append([[vt(h,cw+hw*math.cos(x),sg*(tp if sg>0 else bt)*math.sin(x)**.85,wt) for x in an] for sg in (1,-1)])
    bw=(13.7,6.9,.1,-6.6,-12.9); kt=[]
    for top in (1,0):
        q=[]
        for j in range(9):
            if j%2: k=j//2+1; q.append(vt((21.3,22.6,21.8,19.4)[j//2],(bw[j//2]+bw[j//2+1])/2,((7.4,8.6,8.,6.) if top else (-5.2,-4.8,-4.8,-4.9))[j//2],{'Hand':.5,f'Finger{k}':.5}))
            else:
                i=j//2; nb=[k for k in (i,i+1) if 1<=k<=4]; d={'Hand':.6}; d.update({f'Finger{k}':.4/len(nb) for k in nb}); q.append(vt((20.5,23.6,24.,22.6,18.6)[i],bw[i],((3.8,5.2,5.8,4.6,2.6) if top else (-3.,-2.4,-2.2,-2.6,-3.2))[i],d))
        kt.append(q)
    R.append(kt)
    def tube_to(L0,L1): n=len(L0); F.extend([L0[i],L0[(i+1)%n],L1[(i+1)%n],L1[i]] for i in range(n))
    loop=lambda r:r[0]+r[1][::-1]   # 손등 0..8, 손바닥 8..0
    for a_,b_ in zip(R,R[1:]): tube_to(loop(a_),loop(b_))
    for k in range(1,5):
        j=2*(k-1); base=[kt[0][j],kt[0][j+1],kt[0][j+2],kt[1][j+2],kt[1][j+1],kt[1][j]]
        h1,h2,he=((25.9,30.4,35.6),(26.5,31.4,38.2),(26.1,30.7,36.4),(24.7,28.6,32.6))[k-1]; w0,w1=((10.5,12.0),(3.5,4.1),(-3.3,-4.0),(-9.9,-11.9))[k-1]; sz=(1,1.03,1,.9)[k-1]; t0=(1.5,2.2,1.9,.6)[k-1]
        for h,q,rw,rt,wt in ((h1,.3,3.2,4.0,{f'Finger{k}':.5,f'Finger{k}1':.5}),(h2,.65,2.95,3.4,{f'Finger{k}1':.5,f'Finger{k}2':.5}),(he-1.3,.94,2.35,2.5,{f'Finger{k}2':1})):
            w=w0+(w1-w0)*q; t=t0-4.6*q**1.5; nx=[vt(h+y*.25*q*rt,w+x*rw*sz,t+y*rt*sz,wt) for x,y in ((.84,.52),(0,1),(-.84,.52),(-.84,-.52),(0,-1),(.84,-.52))]; tube_to(base,nx); base=nx
        c=vt(he-.2,w1,t0-4.7,{f'Finger{k}2':1}); F.extend([base[i],base[(i+1)%6],c] for i in range(6))
    # 엄지: 손바닥 옆면의 면 네 개를 열고 그 둘레에서 뽑아 냄
    r1,r2,r3=R[1],R[2],R[3]; hole={r2[1][0]}; F[:]=[f for f in F if not hole&set(f)]
    lp=[r1[0][0],r1[1][0],r1[1][1],r2[1][1],r3[1][1],r3[1][0],r3[0][0],r2[0][0]]; C=[np.array(c,float) for c in ((10.5,13.2,-5.6),(15.6,16.0,-8.0),(20.0,17.4,-9.8),(21.4,17.6,-10.3))]
    ax=C[2]-C[0]; ax/=np.linalg.norm(ax); u=np.array([0,0,1.])-ax*ax[2]; u/=np.linalg.norm(u); v=np.cross(ax,u); cen=np.mean([V[i] for i in lp],axis=0); th=np.unwrap([math.atan2((V[i]-cen)@v,(V[i]-cen)@u) for i in lp]); sg=np.sign(th[-1]-th[0]); ev=np.mean(th-sg*np.arange(8)*math.pi/4)+sg*np.arange(8)*math.pi/4
    for i in lp: Wt[i]={'Hand':.8,'Finger0':.2} if Wt[i].get('Hand')==1 else Wt[i]
    for c,r,wt in ((C[0],5.2,{'Finger0':.6,'Finger01':.4}),(C[1],4.3,{'Finger01':.5,'Finger02':.5}),(C[2],3.35,{'Finger02':1})): nx=[vt(*(c+r*(u*math.cos(x)+v*math.sin(x)*.92)),wt) for x in ev]; tube_to(lp,nx); lp=nx
    c=vt(*C[3],{'Finger02':1}); F.extend([lp[i],lp[(i+1)%8],c] for i in range(8))
    # 텍스처: 손등과 손바닥을 각각 위·아래에서 펼침
    W0,H0,WS,HS_=23,-9,38,49
    def pt(back):
        def f(U,Q,X,Y,Z):
            w=W0-U*WS; h=H0+Q*HS_; c=flat(U,GL); c=mix(c,hexc('36353b'),sstep(6,-4,h)*.6)
            if back:
                for x,y in zip((10.3,3.5,-3.2,-9.8),(21,22.4,21.6,19.2)): c=mix(c,hexc('6a6972'),np.exp(-((w-x)/2.3)**2-((h-y)/2.8)**2)*.6); c=mix(c,hexc('5b5a62'),np.exp(-((w-x*1.1)/1.2)**2)*sstep(25,28,h)*.5)
                for x in (6.6,.1,-6.4): c=mix(c,hexc('2c2b30'),stroke(w,h,[(x*.72,8.5),(x,21)],[.2,.4])*.6)
            else: c=mix(c,hexc('3b3a40'),np.exp(-((w-1)/7)**2-((h-13)/6)**2)*.55)
            for x,y in ((6.9,23.6),(.1,24),(-6.6,22.6)): c=mix(c,hexc('2c2b30'),np.exp(-((w-x*1.05)/.9)**2)*sstep(y-2.5,y,h)*.75)
            return c
        return f
    rg=[]
    for back in (1,0): r=BODY.at.alloc(76,98); BODY.at.paint(r,np.zeros((2,2,3)),pt(back)); rg.append(r)
    cf=np.mean(V,axis=0); UV=[]
    for f in F:
        P=[V[i] for i in f]; n=sum(np.cross(P[i]-P[0],P[i+1]-P[0]) for i in range(1,len(P)-1)); k=0 if np.mean([q[2] for q in P])>(-1.2 if np.mean([q[1] for q in P])<13 else -7) else 1
        UV.append([BODY.at.uv(rg[k],min(.99,max(.01,(W0-q[1])/WS)),min(.99,max(.01,(q[0]-H0)/HS_))) for q in P])
    Pw=[wr+H*q[0]+HW*q[1]+HT_*q[2] for q in V]; PA=np.array(Pw)
    def wf(p):   # 좌표로 정점을 되찾아 정해 둔 가중치를 줌
        q=side(p); f=fp(p); i=int(np.argmin(((PA-np.array([abs(f[0]),f[1],f[2]]))**2).sum(1))); return norm({q+' '+k:x for k,x in Wt[i].items()})
    BODY.add([np.array([q[0],q[1],float(unz(q[2]))]) for q in Pw],F,UV,wf,mirror=True); print('TRIS hand',sum(len(f)-2 for f in F))
hand_mesh()
# 부츠
# 부츠: 다리 중심선을 따라가는 12각 통 + 발. 밑창·몸통·끈·접힌 단은 이웃한 고리를 똑같이 맞춰 한 덩어리로 붙음. 끈 무늬는 둘레(U) 기준으로 그려 곡면을 따라감
def foot(z,cx,r,yf,yb,n=12):   # 발 단면: 앞코(yf)와 뒤꿈치(yb)를 따로 정하고 앞쪽은 더 둥글게
    R=[]
    for t in np.linspace(-math.pi,math.pi,n+1):
        sn,cs=math.sin(t),math.cos(t); R.append(np.array([cx+r*math.copysign(abs(sn)**(.8 if cs>0 else 1),sn),-cs*(-yf if cs>0 else yb),z]))
    return R
# 발목(26)에서 잘록해졌다가 발등과 뒤꿈치로 퍼짐
BT=[el(z,*leg_sec(z,m),12) for z,m in ((56.5,1.2),(50,1.2),(42,1.))]+[foot(*a) for a in ((34,50,14.9,-14.2,18),(26,49.2,13.7,-14,16.4),(19,48.6,14,-18.6,18.4),(12.5,48.3,14.6,-24,19.8),(5,48.2,14.6,-25.6,19.4))]
def paint_boot(U,V,X,Y,Z):
    Zf=fz(Z); x=(U-.5)*2*math.pi*19; f=(np.abs(x)<22)*1.; c=flat(U,'6b4c47'); c=mix(c,hexc('80605a'),np.exp(-((x-15)/4)**2)*(Zf>34)*.5); c=mix(c,hexc('553934'),sstep(.30,.36,np.abs(U-.5))*.45)
    c=mix(c,hexc('5a3d38'),((np.abs(x)<8)&(Zf>33))*.7); zs=np.linspace(56,33,5)
    for a,b in zip(zs[:-1],zs[1:]):
        for sg in (1,-1): c=mix(c,hexc('2a1a18'),stroke(x,Zf,[(-6.5*sg,a),(6.5*sg,b)],.75)*f)
    for sg in (1,-1): c=mix(c,hexc('35221f'),stroke(x,Zf,[(9*sg,60),(9*sg,33)],.45)*f)
    c=mix(c,hexc('35221f'),ln(Y+16.5,.5)*(Zf>7)*(Zf<24)); c=mix(c,hexc('8d6b63'),np.exp(-((X-46)/5)**2-((Zf-18)/3.5)**2)*(Y<-18)*.7)
    bk=np.minimum(U,1-U)*2*math.pi*16; c=mix(c,hexc('35221f'),ln(bk,.4)*(Zf>20)*.6)   # 뒤 재봉선
    c=mix(c,hexc('553934'),(Y>7)*(Zf<20)*.55); c=mix(c,hexc('35221f'),ln(Zf-20,.45)*(Y>7)*.8); c=mix(c,hexc('35221f'),ln(Y-7,.45)*(Zf<20)*(Zf>7)*.8)   # 뒤꿈치 덧댐
    for z0,sl in ((30,.16),(25,-.14)): q=(Zf-z0-sl*(Y-3))/3.2; c=mix(c,hexc('4a302c'),sstep(-.15,.1,q)*sstep(1,0,q)*np.exp(-((Y-4)/9)**2)*.5)   # 발목 주름
    return mix(c,hexc('35221f'),sstep(8,7,Zf)*.8)
BODY.grid(BT,(300,240),paint_boot,w_leg,closed=True,mirror=True,fin=True)
BODY.grid([foot(*a) for a in ((5,48.2,14.6,-25.6,19.4),(5,48.2,15.6,-26.8,20.4),(0,48.2,15.6,-26.8,20.4))],(120,24),dark('41302d'),w_leg,closed=True,cap1=True,mirror=True,fin=True)
def cuffb(U,V,X,Y,Z): return mix(mix(flat(U,'6f504a'),hexc('86645d'),np.exp(-((V-.45)/.15)**2)*.5),hexc('2e1d1b'),1-sstep(.02,.1,np.minimum(V,1-V)))
def band(L): return [el(z,*leg_sec(z,m),12) for z,m in L]
BODY.grid(band(((69,-1),(76,1.6),(75.5,2.8),(67,2.2))),(160,30),cuffb,w_leg,closed=True,mirror=True,fin=True)
BODY.grid(band(((67,2.2),(66.6,3),(57,2.8),(56.5,1.2))),(160,36),cuffb,w_leg,closed=True,mirror=True,fin=True)
_c=leg_sec(62,0)
box(BODY,(_c[0]+_c[2]+2.5,_c[1],float(unz(62))),(0,-1,0),Z_,X_,3.4,6.5,2,'93847f',w_leg,mirror=True,taper=.85)

# ---------------------------------------------------------------- 리본 (땋은 머리 끝에만 사용)
def bow(part,c,r,n,s,wf,mirror=False,tails=((-.35,-1),(.35,-1)),tl=20):
    c=np.array(c,float); r=np.array(r,float); r/=np.linalg.norm(r); n=np.array(n,float); n-=r*(n@r); n/=np.linalg.norm(n); u=np.cross(r,n); u=u if u[2]>0 else -u
    pt=lambda U,V,X,Y,Z:mix(mix(flat(U,'46464c'),hexc('5b5b63'),np.exp(-((V-.7)/.15)**2)*.6),hexc('26262a'),(1-sstep(0,.35,V))*.7+sstep(.95,1,V)*.7)
    for sg in (1,-1):
        C=[c+r*sg*x*s for x in (2,14,24)]; part.tube(C,[u*h*s for h in (3.2,11.5,12)],[n*h*s for h in (2.6,5.4,1.8)],6,(48,48),pt,wf,cap1=True,mirror=mirror,fin=True)
    for dx,dz in tails:
        d=r*dx+u*dz; d/=np.linalg.norm(d); w=np.cross(d,n)
        part.tube([c+d*t*s-n*1.2*s for t in (2,tl)],[w*k*s for k in (1.6,3.4)],[n*k*s for k in (1.4,1)],4,(24,32),dark('3b3b41'),wf,cap1=True,mirror=mirror,fin=True)
    part.tube([c-u*4.4*s,c+u*4.4*s],[r*k*s for k in (4.1,4.1)],[n*k*s for k in (6.2,6.2)],6,(24,24),dark('515158'),wf,cap0=True,cap1=True,mirror=mirror,fin=True)

# ---------------------------------------------------------------- 머리카락
# 구조는 SD 유니티짱(Marie) 분석 결과를 따름: 고른 사각 격자 캡 + 한 뿌리에서 퍼져 끝만 갈라지는 앞머리 + 층진 옆머리
# 여기부터는 최종 비율 좌표 사용. 외곽선 표는 Marie 머리의 높이별 실측 폭/깊이 (z>=375), 아래는 단발형으로 오므림
YC=14
HU=[(501,0,0,0),(498.5,22,22,24),(493,37,37.5,39),(484,51.5,53.5,52),(474,63,68,62.5),(465,70.8,76,69),(450,79,83,77),(435,84.3,87,83.5),(420,86.5,88,86),(405,87.7,87,87),(390,88.5,85.5,88),(375,89,84,89),(360,89.5,83,90),(345,90,81,91),(330,89,77,89.5),(318,84,70,83),(309,77,62,74)]
HU=[(z,W*float(np.interp(z,[474,496],[.965,1])),D*float(np.interp(z,[465,485],[.97,1])),B) for z,W,D,B in HU]   # 가닥 두께만큼 안쪽으로
HU=[(z,W,D,B+float(np.interp(z,[340,390,440,480],[0,6,7,1]))) for z,W,D,B in HU]   # 뒤통수를 조금 더 둥글게
hz=np.array([h[0] for h in HU][::-1],float); hv=np.array([h[1:] for h in HU][::-1],float)
# 사용자가 칠한 초록 바깥선 = 머리 외곽선. 정면 반폭과 뒤통수 깊이를 높이별로 옮김 (가닥 두께만큼 안쪽)
_gz=[309,318,330,345,360,375,390,405,420,435,450,465,474,484,493,501]
hv[:,0]=np.interp(hz,_gz,[66,77,87,92,93,91,88,83.5,78,73.5,69,63.5,59,49,36,0]); hv[:,2]=np.interp(hz,_gz,[72,87,96,100.5,102,101,98.5,95.5,92.5,89.5,84,75,66,53,39.5,0])
def pchip(x,y,X):   # 단조 3차 보간: 표의 값은 지나가되 꺾이지 않고, 튀어 오르지도 않음
    h=np.diff(x); d=np.diff(y)/h; m=np.zeros(len(x)); m[0],m[-1]=d[0],d[-1]
    for i in range(1,len(x)-1):
        if d[i-1]*d[i]>0: w1,w2=2*h[i]+h[i-1],h[i]+2*h[i-1]; m[i]=(w1+w2)/(w1/d[i-1]+w2/d[i])
    i=np.clip(np.searchsorted(x,X,'right')-1,0,len(h)-1); t=(X-x[i])/h[i]
    return (2*t**3-3*t*t+1)*y[i]+(t**3-2*t*t+t)*h[i]*m[i]+(3*t*t-2*t**3)*y[i+1]+(t**3-t*t)*h[i]*m[i+1]
_hz=np.linspace(hz[0],hz[-1],385); hv=np.stack([pchip(hz,hv[:,k],_hz) for k in range(3)],1); hz=_hz
def hull(a,z,off=0.):
    W,D,B=[float(np.interp(z,hz,hv[:,k])) for k in range(3)]; p=ring(W,D,B,a,z); n=np.array([p[0]/90**2,p[1]/90**2,max(0,z-410)/95**2]); n/=np.linalg.norm(n)+1e-9
    return p+np.array([0,YC,0])+n*off
BP=[(60,25,334),(72,8,319),(80,-13,302),(79,-32,281),(75,-46,262),(73,-52,247)]   # 땋은 머리 경로 (첫 점 = 뒷머리가 모이는 곳)
BJ=[(66,16,330),(80,-14,301),(76,-44,264),(73,-54,205)]   # 땋은 머리 본: 시작 - 중간 - 리본 - 끝
def w_braid(p):
    f=fp(p); q=side(p); z=f[2]; b=[f'SD_Braid_{q}_0{i}' for i in (1,2,3)]
    h=float(np.clip((346-z)/26,0,1)*np.clip((abs(f[0])-38)/26,0,1))
    if z<300: h=1.
    t1=float(np.clip((311-z)/20,0,1)); t2=float(np.clip((272-z)/16,0,1)); w={b[0]:1-t1,b[1]:t1*(1-t2),b[2]:t1*t2}
    return lerpw({'Bip001 Head':1.},w,h)
LZ0,LZ1,LK,LD=366,313,20,12   # 두 갈래 뒷머리의 볼륨
def ae_(z): return rad(float(np.interp(z,[309,325,345,370,400,430,445,456],[122,112,90,74,64,54,34,0])))
HC,HH,HD_='76534d','936b61','452c2a'
def hcol(U,V,X,Y,Z): return mix(flat(U,HC),hexc('563a37'),sstep(352,312,fz(Z))*.35)
def rnd(i,k): x=np.sin(i*12.9898+k*78.233)*43758.5453; return x-np.floor(x)
def vn(x,k): i=np.floor(x); f=x-i; f=f*f*(3-2*f); return rnd(i,k)*(1-f)+rnd(i+1,k)*f   # 부드럽게 이어지는 난수
HL,HS_,HB=hexc('8a635a'),hexc('573934'),hexc('a67f73')   # 밝은 면, 그늘, 윤기
def hflow(c,q,t,hs,seed=0.,env=1.,hi=.85,long=True,tip=0.):
    """머리 결. SD 유니티짱처럼 선이 아니라 부드러운 명암으로 흐름을 나타냄.
    q: 가닥을 가로지르는 위치(1 = 한 묶음), t: 뿌리에서 끝으로 가는 거리, hs: 윤기 중심까지의 높이(+ = 뿌리 쪽), tip: 끝 쪽을 밝히는 정도(0~1)"""
    q=q+.10*np.sin(t*.03+seed*5)
    if long:   # 길이 방향 명암: 정수리 어둡게 -> 윤기 쪽으로 밝게 -> 윤기 바로 밑 그늘 -> 끝으로 가며 다시 밝게
        c=mix(c,HS_,sstep(12,62,hs)*.42); c=mix(c,HL,sstep(40,6,hs)*sstep(-4,2,hs)*.55)
        c=mix(c,HS_,sstep(3,-12,hs)*sstep(-55,-12,hs)*.36); c=mix(c,HL,tip*.75)
    c=mix(c,HL,sstep(.45,.9,vn(q*1.1,seed+1))*.30*env); c=mix(c,HS_,sstep(.55,.95,vn(q*1.1+.5,seed+2))*.28*env)   # 묶음마다 넓고 부드러운 밝기 차이
    i=np.floor(q); on=rnd(i,seed+5)>.58; f=np.abs(q-i-(.3+.4*rnd(i,seed+6))); u=np.clip((t/110+rnd(i,seed+7))%1/.75,0,1); c=mix(c,HB,np.exp(-(f/(.012+.045*np.sin(np.pi*u)))**2)*np.sin(np.pi*u)*on*.55*env)   # 드문드문 가늘고 긴 밝은 선
    o=(vn(q*7,seed+8)-.5)*7+(vn(q*1.3,seed+9)-.5)*10; h=hs-o; k=.25+.75*sstep(.2,.75,vn(q*1.4,seed+10))   # 윤기: 뿌리 쪽은 번지고 끝 쪽은 또렷함. 가장자리는 붓으로 쓸어내린 결
    return mix(c,HB,np.where(h>0,np.exp(-(h/9)**2),sstep(-7,0,h))*k*hi)
QN=1.25   # 캡 한 열에 들어가는 결 묶음 수
def cap_q(X,Y): return QN*NC/2*(np.abs(np.arctan2(X,Y-YC))/math.pi)**(1/1.12)   # 정수리에서도 아래 캡의 열과 같은 결 번호
def crown_paint(U,V,X,Y,Z):   # 정수리: 가운데에서 사방으로 퍼지는 결
    d=np.hypot(X,Y-YC); q=cap_q(X,Y); c=hflow(flat(U,HC),q,d,99.,env=sstep(5,16,d))
    return mix(c,hexc(HD_),np.exp(-(X/1.3)**2)*sstep(12,30,Y)*.8)
def cap_paint(U,V,X,Y,Z):
    Zf=fz(Z); j=U*NC-NC/2; c=hflow(hcol(U,V,X,Y,Z),np.abs(j)*QN,37+493-Zf,Zf-424,tip=sstep(395,350,Zf))
    e=np.abs(j-2*np.round(j/2)); c=mix(c,hexc(HD_),np.exp(-(e/.13)**2)*sstep(490,455,Zf)*np.where(np.abs(j)<1,.95,.30)*(.55+.45*sstep(400,330,Zf)))
    return c
cp_=[]; NC=16
for z,W,D,B in [h for h in HU if h[0] in (493,474,450,420,405)]:
    ae=ae_(z); row=[]; q=max(0,min(1,(450-z)/140)); q0=max(0,min(1,(497-z)/30))
    for s in np.linspace(-1,1,NC+1):
        d=(math.pi-ae)*np.sign(s)*abs(s)**1.12; a=math.pi+d; jj=len(row)-NC//2; g=math.exp(-(d/.2)**2); k=1-(.025+.03*q)*g*q0-(.022*q0 if jj%2==0 else 0)
        dz=q**5*((9 if jj%2==0 else -5)+(5 if jj==0 else 0)+(-3 if abs(jj) in (3,4) else 0)); p=ring(W*k,D*k,B*k,a,z+dz); p[1]+=YC; row.append(p)
    cp_.append(row)
# 정면 옆 윤곽: 높이별 목표 반폭. 머리 본체는 3 안쪽까지 채우고 옆머리 가닥은 이 선을 넘지 않게 해서, 가닥 끝마다 움푹 들어가지 않는 한 곡선이 됨
SIDE=[(466,68.),(454,75.8),(442,82.3),(430,87.3),(418,91.),(406,93.8),(394,95.8),(382,97.),(370,97.6),(358,97.8),(346,97.4),(334,96.7)][::-1]
def side_x(z): return float(pchip(np.array([q[0] for q in SIDE],float),np.array([q[1] for q in SIDE]),np.array(float(np.clip(z,334,466)))))
def fill_side(P):   # P: 행(위->아래) x 열. 높이마다 가장 넓은 곳이 목표 선에 닿도록 x 만 늘림
    def wide(z): return max([abs(a[0]+(b[0]-a[0])*(z-a[2])/(b[2]-a[2])) for u,v in zip(P,P[1:]) for a,b in zip(u,v) if (a[2]-z)*(b[2]-z)<=0 and abs(a[2]-b[2])>1e-6],default=0.)
    zs=np.arange(330,475,3.); w=[wide(z) for z in zs]; k=[1+((side_x(z)-3*float(sstep(360,385,z)))/a-1)*float(sstep(336,352,z)*sstep(470,452,z)) if a>40 else 1. for z,a in zip(zs,w)]
    for i in range(1,len(k)):
        if w[i]<=40: k[i]=k[i-1]
    for i in range(len(k)-2,-1,-1):
        if w[i]<=40: k[i]=k[i+1]
    return [[np.array([p[0]*float(np.interp(p[2],zs,k)),p[1],p[2]]) for p in row] for row in P]
def even(P,n):   # 세로줄마다 길이를 똑같이 나눠 가로줄이 몰리지 않게 함
    out=[]
    for c in zip(*P):
        c=np.array(c); l=np.r_[0,np.cumsum(np.linalg.norm(np.diff(c,axis=0),axis=1))]; t=np.linspace(0,l[-1],n); out.append(np.stack([np.interp(t,l,c[:,k]) for k in range(3)],1))
    return [[c[i] for c in out] for i in range(n)]
cp_=fill_side(even(dens(cp_,((0,NC//2,NC),(NC//2,NC,NC)),65),15)); CP0=[[np.array(q,float) for q in w] for w in cp_]   # CP0: 옆머리 가닥을 띄울 기준 표면
for i in range(8,15):   # 아래쪽 앞 모서리를 안으로 넣어, 옆머리 1번과 2번 사이로 삐져나오지 않게 함
    for c in range(6):
        k=11*float(sstep(8,12,i)*sstep(5.5,2,c))
        for c_ in (c,32-c): q=np.array(cp_[i][c_],float); d=np.array([q[0],q[1]-YC,0]); cp_[i][c_]=q-d/np.linalg.norm(d)*k
CROW=cp_[-1][::2]
CR=cp_[0][:2*NC]; cc=np.mean(CR,axis=0); GN=8; G=[[None]*(GN+1) for _ in range(GN+1)]
for c in range(GN+1): G[0][c]=CR[(c-4)%32]; G[GN][c]=CR[20-c]
for q in range(GN+1): G[q][GN]=CR[4+q]; G[q][0]=CR[(28-q)%32]
for q in range(1,GN):
    for c in range(1,GN):
        u,v=c/GN,q/GN; p=G[0][c]*(1-v)+G[GN][c]*v+G[q][0]*(1-u)+G[q][GN]*u-(G[0][0]*(1-u)*(1-v)+G[0][GN]*u*(1-v)+G[GN][0]*(1-u)*v+G[GN][GN]*u*v)
        rr=np.hypot((p[0]-cc[0])/37,(p[1]-cc[1])/38.2); p=p.copy(); p[2]=493+8.5*max(0,1-rr**2.5); G[q][c]=p
HAIR.grid(G,(130,130),crown_paint,w_head,flip=False,fin=True)
# 가닥 뿌리: 정수리 바로 아래 첫 줄의 앞쪽 면(0~7열과 25~32열)을 비우고, 그 칸마다 앞머리·옆머리 가닥을 바로 이음 -> 머리 전체가 한 덩어리
# 가닥에 덮이는 머리 표면은 안으로 내려, 그 외곽선이 가닥 위로 비치지 않게 함 (양 끝 쪽 열과 7번째 줄부터는 원래 위치)
def sunk(i,c):
    k=5.*float(sstep(6.1,4.5,min(c,32-c)))*float(sstep(7,3,i))*(i>0); q=cp_[i][c]; n=np.array([q[0],q[1]-YC,max(0,q[2]-440)]); return q-n/np.linalg.norm(n)*k
CPS=[[sunk(i,c) for c in range(33)] for i in range(len(cp_))]
# 뒷머리는 완만하므로 성긴 격자로 만듦. 텍스처는 촘촘한 원래 격자에 그리고, 성긴 격자의 점이 그 위치의 UV 를 씀
KH=[0,3,5,7,9.25,11.5,13.75,16]; KC=KH+[32-k for k in KH[-2::-1]]; RC=[1,3,5,8,11,len(cp_)-1]   # 남길 세로줄(7 = 옆머리 3번의 뿌리)과 가로줄
def pick(G,i,k): a=int(k); f=k-a; return np.array(G[i][a],float)*(1-f)+(np.array(G[i][a+1],float)*f if f else 0)
def sparse(G,K,R,size,painter,wf,mirror=False,flip=None,top=None):   # top: 첫 줄 위에 이어 붙일 0번 줄의 열 범위
    u3=lambda p:np.array([p[0],p[1],float(unz(p[2]))]); rg=HAIR.at.alloc(*size); HAIR.at.paint(rg,np.array([[u3(p) for p in w] for w in G]),painter); uv=lambda i,k:HAIR.at.uv(rg,k/(len(G[0])-1),i/(len(G)-1)); nk=len(K)
    V=[u3(pick(G,i,k)) for i in R for k in K]; T=[uv(i,k) for i in R for k in K]; F=[[a*nk+b,a*nk+b+1,a*nk+nk+b+1,a*nk+nk+b] for a in range(len(R)-1) for b in range(nk-1)]
    if top:
        c0,c1=top; o=len(V); m=c1-c0; V+=[u3(G[0][c]) for c in range(c0,c1+1)]; T+=[uv(0,c) for c in range(c0,c1+1)]; b0=K.index(c0); n=K.index(c1)-b0; i=j=0
        while i<m or j<n:
            if j==n or i<m and (i+.5)+c0<(K[b0+j]+K[b0+j+1])/2: F.append([o+i,o+i+1,b0+j]); i+=1
            else: F.append([o+i,b0+j+1,b0+j]); j+=1
    HAIR.add(V,F,[[T[k] for k in f] for f in F],wf,mirror,flip)
sparse(CPS,KC,RC,(512,200),cap_paint,w_head,top=(7,25))
def col_ang(c): q=cp_[1][c%32]; return math.degrees(math.atan2(q[0],YC-q[1]))
def anchor(c):   # 이웃한 두 가닥이 함께 쓰는 뿌리 점 (좌우 대칭)
    if c%32>16: q=anchor(32-c%32); return q*np.array([-1,1,1])
    if c%32==7: return np.array(cp_[1][7],float)   # 맨 바깥은 남은 머리 표면의 점을 그대로 써서 턱이 생기지 않음
    return hull(rad(col_ang(c)),cp_[1][c%32][2]-.5,.5)
def collar(root,ring,m):   # 정수리 가장자리와 가닥의 첫 줄을 이음. 이웃한 가닥은 뿌리 점(anchor)을 공유해 빈틈없이 이어짐
    a,b=root; cs=list(range(a,b+(1 if b>a else -1),1 if b>a else -1)); n=len(cs)
    for sg in ((1,-1) if m else (1,)):
        ix=[c if sg>0 else 32-c for c in cs]; V=[cp_[0][c] for c in ix]+[np.array([q[0]*sg,q[1],q[2]]) for q in ring]; F=[]; i=j=0; ua=np.linspace(0,1,n); ub=(0,.22,.5,.78,1)
        while i<n-1 or j<4:
            if j==4 or i<n-1 and ua[i+1]+ua[i]<ub[j+1]+ub[j]: F.append([i,n+j,i+1]); i+=1
            else: F.append([i,n+j,n+j+1]); j+=1
        if sum(np.cross(V[f[1]]-V[f[0]],V[f[2]]-V[f[0]])@(V[f[0]]-np.array([0,YC,V[f[0]][2]-10])) for f in F[:n+3])<0: F=[f[::-1] for f in F]
        tt=np.linspace(0,1,9); gp=[np.stack([np.interp(tt,t_,[v[k] for v in vs]) for k in range(3)],1) for t_,vs in ((ua,V[:n]),(ub,V[n:]))]
        rg=HAIR.at.alloc(50,20); HAIR.at.paint(rg,np.array(gp),lambda U,V,X,Y,Z:hflow(flat(U,HC),cap_q(X,Y),np.hypot(X,Y-YC),99.,env=1-.55*sstep(.4,1,V)))   # 정수리의 결이 가닥으로 이어짐
        uvs=[HAIR.at.uv(rg,u,0) for u in ua]+[HAIR.at.uv(rg,u,1) for u in ub]; HAIR.add([np.array([v[0],v[1],float(unz(v[2]))]) for v in V],F,[[uvs[k] for k in f] for f in F],w_head,flip=False)
# 두피 밑바탕: 가닥 사이로 속이 비어 보이지 않게 함
def outward(P,c):
    i,j=len(P)//2,len(P[0])//2; n=np.cross(P[i][j+1]-P[i][j],P[i+1][j]-P[i][j]); return n@(P[i][j]-c)>0
P=[[np.array([p[0]*k,YC+(p[1]-YC)*k,z]) for p in (hull(a,z) for a in np.linspace(*(lambda q:(rad(q),rad(360-q)))(float(np.interp(z,[395,436],[106,82]))),7))] for z,k in ((436,.93),(390,.88),(350,.78),(325,.50),(306,.20))]
if not outward(P,np.array([0,YC,380])): P=[r[::-1] for r in P]
HAIR.grid(P,(60,40),dark('4f3632'),w_head,flip=False,fin=True)
# 뒷머리: 가르마에서 좌우 두 갈래로 나뉘고, 각 갈래가 모여 그대로 땋은 머리 첫 단으로 이어지는 한 덩어리
# 갈래 끝을 땋은 머리 안쪽(첫 단이 덮는 자리)까지 길게 빼서 경계 없이 한 덩어리로 이음
_p=catmull(BP,80); _l=np.cumsum([0]+[np.linalg.norm(b-a) for a,b in zip(_p,_p[1:])]); _a=lambda s:np.array([np.interp(s,_l,[p[k] for p in _p]) for k in range(3)])
BR=_a(24); BT=_a(30)-_a(18)
BT/=np.linalg.norm(BT)
e1=np.array([1.,0,0])-BT*BT[0]; e1/=np.linalg.norm(e1); e2=np.cross(BT,e1); e2*=np.sign(e2[1])
HN=NC//2; IN=3; cols=[]
for c in range(HN+IN+1):
    if c<=HN: u=c/HN; p0=CROW[c]; a=math.pi-(math.pi-ae_(405))*abs((c-HN)/HN)**1.12; k=1.; th=-75+205*u
    else: u=1-(c-HN)/IN; b=CROW[0]*(1-u)+CROW[HN]*u; k=.72; p0=np.array([b[0]*.8+6*(1-abs(2*u-1)),YC+(b[1]-YC)*.8,405]); a=rad(124)+(math.pi-rad(124))*u; th=130+155*(1-u)
    a1=a+max(0,rad(104)-ae_(405))*(1-u)**1.5 if c<=HN else a; c1=hull(a1,LZ0+(LZ1-LZ0)*u**1.5); k*=1.17+.13*(1-u) if c<=HN else 1; c1=np.array([c1[0]*k,YC+(c1[1]-YC)*k,c1[2]]); q=BR+20*(math.cos(rad(th))*e1+math.sin(rad(th))*e2)
    if c%2==0 and 0<c<HN: c1=np.array([c1[0]*.96,YC+(c1[1]-YC)*.96,c1[2]])
    if c==HN: p0=CROW[HN]
    c2=q-BT*LK-np.array([-24*math.sin(math.pi*min(1,u+.15)) if c<=HN else 0,0,LD*u+12*math.sin(math.pi*min(1,u+.15))]); c2=c2+(np.array([-2,24*(1-u)**.5,4]) if c>HN else np.array([0,12*(1-u)**4,0])); g=max(0,1-abs(c-HN)/3)**1.3;   # 안쪽 면이 귀를 뚫지 않게 뒤로 물림
    c2=c2*(1-g)+np.array([1,hull(math.pi,322)[1]*.6,314])*g
    cols.append((p0,c1,c2,BR+(q-BR)*.8+BT*9))
cols.append(cols[0]); P=[]
for t in (0,.2,.4,.6,.8,1): P.append([(1-t)**3*a+3*(1-t)**2*t*b+3*(1-t)*t*t*c+t**3*d for a,b,c,d in cols])
nn_=np.cross(P[2][5]-P[2][4],P[3][4]-P[2][4]); fl=nn_@(P[2][4]-np.array([20,YC,370]))<0
P=dens([[(1-t)**3*a+3*(1-t)**2*t*b+3*(1-t)*t*t*c+t**3*d for a,b,c,d in cols] for t in np.linspace(0,1,14)],((0,HN,2*HN),(HN,HN+IN+1,IN+1)),10); P=[P[0]]+fill_side(P)[1:]   # 첫 줄은 이미 맞춘 캡의 마지막 줄
KL=KH+[17,18,19,20]; RL=[0,1,2,3,4,5,6,7,8]   # 갈래에서 남길 세로줄과 가로줄 (8번째 줄에서 땋은 머리로 이어짐)
def surf_tree(real=False):   # real: 성긴 격자 그대로의 실제 표면
    # 아래:   # 캡 + 아래 갈래의 촘촘한 곡면 (성긴 격자의 꺾임이 가닥에 옮겨지지 않게 함)
    P0=[[np.array(q,float)+(1-i/(len(P)-1))**3*(CP0[-1][c]-np.array(cp_[-1][c]) if c<=16 else 0) for c,q in enumerate(w)] for i,w in enumerate(P)]   # 안으로 넣은 앞 모서리를 되돌린 곡면
    V=[]; F=[]
    for G_,K_,R_ in ((cp_,KC,[0]+RC),(P,KL,RL+[9])) if real else ((CP0,range(33),range(len(CP0))),(P0,range(len(P[0])),range(len(P)))):
        o=len(V); C_=len(K_); V+=[tuple(pick(G_,i,k)) for i in R_ for k in K_]; F+=[(o+i*C_+j,o+i*C_+j+1,o+(i+1)*C_+j+1,o+(i+1)*C_+j) for i in range(len(R_)-1) for j in range(C_-1)]
    return BVHTree.FromPolygons(V,F)
SURF=surf_tree(); REAL=surf_tree(True)
def on_surf(p,off,tree=None):   # 머리 축에서 p 를 지나는 방향으로, 실제 머리 표면에서 off 만큼 띄운 점. 표면이 없으면 None
    d=Vector((p[0],p[1]-YC,0)); d.normalize(); h=(tree or SURF).ray_cast(Vector((0,YC,p[2]))+d*200,-d,190)[0]
    return None if h is None else np.array(h+d*off)
if fl: P=[r[::-1] for r in P]
def lobe_paint(U,V,X,Y,Z):
    if fl: U=1-U
    j=U*(2*HN+IN+1); j=np.where(j<2*HN,j/2-HN,j-2*HN); c=hflow(hcol(U,V,X,Y,Z),np.abs(j)*QN,125+V*120,fz(Z)-424,tip=sstep(395,350,fz(Z))*sstep(1,.65,V)); e=np.abs(j-2*np.round(j/2)); c=mix(c,hexc(HD_),np.exp(-(e/.13)**2)*np.where(np.abs(j)<1,.95,.38)*(j<.6)*(.55+.45*sstep(398,350,fz(Z))))
    return mix(c,hexc('4a302c'),(j>.5)*.85)
KL_=[20-k for k in KL[::-1]] if fl else KL; BRING=[pick(P,RL[-1],k) for k in KL_][:-1]   # 이 고리에서 땋은 머리가 바로 이어짐
sparse(P,KL_,RL,(330,230),lobe_paint,w_braid,mirror=True,flip=False)
for sg in (1,-1):   # 캡 앞 가장자리를 두피 쪽으로 접은 안쪽 면
    e=[cp_[i][0 if sg>0 else -1] for i in RC[2:]]; ks=[float(np.interp(p[2],[314,335,360],[.40,.60,.70])) for p in e]
    R=[e,[np.array([p[0]*k,YC+(p[1]-YC)*k,p[2]]) for p,k in zip(e,ks)]]
    if np.cross(R[0][2]-R[0][1],R[1][1]-R[0][1])[1]>0: R=[R[1],R[0]]
    HAIR.grid(R,(40,20),dark('5a3e3a'),w_head,flip=False,fin=True)
# 앞 가닥이 뒤 가닥을 덮음(1 > 2 > 3). 보이는 뒤쪽 가장자리는 띄워 또렷한 단을 만들고, 앞쪽 가장자리는 이웃 가닥 밑으로 넣어 틈이 없게 함
LIFT={(7,5):((1.9,3.6,3.9,2.4,.3),1.7),(5,3):((2.8,4.4,4.6,2.8,.3),1.3),(2,3):((None,None,None,5.2,3.6),3.)}
EDGE1=np.array([(312.5,44),(320,52),(332,58.6),(346,64),(361,69),(377,74),(391,78.5),(405,82.5),(417,84.6),(432,80.5),(446,73),(458,65),(471,51.5),(488,26)],float).T   # 1번 가닥 바깥선: 높이, 정면 x
FLARE={(5,3):8.5,(7,5):9.5}   # 2·3번 끝을 바깥으로 펴는 정도. 둥근 윤곽에 포인트를 줌
def spike(left,right,tip,n=9,h=5.,lift=2.5,m=False,size=(54,150),seed=0.,ln0=.12,eb=-.35,tuck=0.,root=None):
    if root:   # 뿌리를 머리의 빈 칸 앞에 맞춤
        ca,cb=[col_ang(c) for c in root]; zr=cp_[1][root[0]%32][2]-.5; left,right=list(left),list(right)
        for l_,g in ((left,ca),(right,cb)): l_[0]=(g,zr) if len(l_[0])==2 else tuple(hull(rad(g),zr,.5))
    # 좌/우 경계 곡선 (각도, 높이) 사이를 사각 3열로 채우고 끝은 삼각형으로 모음. 이웃 가닥과 경계 곡선을 공유
    L=catmull(list(left)+[tip],n); R=catmull(list(right)+[tip],n); P=[]
    for i in range(n):
        s=i/(n-1); sk=0 if root else 4*max(0,1-s*3.5); lf=lift*float(sstep(0,.75,s))-sk+(.5*max(0,1-s*2.5) if root else 0)-tuck*float(sstep(.45,1,s)); hh=h*((.1 if root else .3)+(.9 if root else .7)*float(sstep(0,.7,s)))*(1 if s<.7 else 1-((s-.7)/.3)**2*.6); row=[]
        for u,b in ((0,eb),(.22,.52),(.5,.9),(.78,.52),(1,eb)):
            q_=L[i]*(1-u)+R[i]*u; o_=hh*b if i<n-1 else 0
            if len(q_)==2: row.append(hull(rad(q_[0]),q_[1],lf+o_))
            else:
                pa,pr=[[f_(q[0],YC-q[1]) for q in (L[i],R[i])] for f_ in (math.atan2,math.hypot)]; a_=pa[0]*(1-u)+pa[1]*u; r_=pr[0]*(1-u)+pr[1]*u; q_=np.array([r_*math.sin(a_),YC-r_*math.cos(a_),q_[2]]); w_=np.array([q_[0]/90**2,(q_[1]-YC)/90**2,max(0,q_[2]-410)/95**2]); row.append(q_+w_/np.linalg.norm(w_)*(o_-sk-(3.5*float(sstep(.75,.3,s)) if root and root[0]==7 and u==0 and i>0 else 3.5*float(sstep(.6,.25,s)) if root==(2,3) and u==1 and i>0 else 0)))   # 맨 뒤 가닥과 얼굴 옆 가닥의 뒤쪽 가장자리는 머리 표면에 묻어 틈을 없앰
        if root and i==0: row[0],row[4]=anchor(root[0]),anchor(root[1])
        row.append(row[0].copy()); P.append(row)
    if root in LIFT:   # 옆머리 1·2·3: 실제 머리 표면에서 띄우는 높이를 열마다 정함 (뒤쪽 가장자리 -> 앞쪽 가장자리)
        of,tipo=LIFT[root]; sh=[np.zeros(3)]*5
        for i,row in enumerate(P):
            t_=float(sstep(0,4,i) if root==(2,3) else sstep(0,2,i)); w_=float(sstep(1.05,.35,i/(n-1))) if i<n-1 else 0.
            for k_,o_ in enumerate(of):
                if not i or o_ is None or root==(2,3) and i==n-1: continue
                q_=on_surf(row[k_],-.6,REAL) if root!=(2,3) and k_==4 and i<n-2 else on_surf(row[k_],tipo+(o_-tipo)*w_); d_=(q_-row[k_])*t_ if q_ is not None else None
                if root==(2,3) and (d_ is None or row[k_][2]<392): d_=sh[k_]*.72   # 머리 본체가 끝난 아래쪽은 띄운 높이를 서서히 줄임
                if d_ is not None: row[k_]=row[k_]+d_; sh[k_]=d_
            if root!=(2,3) and i:   # 2·3번: 정면에서 머리 윤곽 곡선 밖으로 튀어나오지 않게 함
                for k_ in range(5): row[k_][0]=min(row[k_][0],side_x(row[k_][2])+float(np.interp(row[k_][2],[396,440],[.3,2.])))
                e_=FLARE[root]*max(0.,(i/(n-1)-.4)/.6)**1.9; d_=np.array([row[2][0],(row[2][1]-YC)*.6,0]); d_=d_/np.linalg.norm(d_); pa,pb=row[0].copy(),row[4].copy()
                for k_,(u_,g_) in enumerate(((0,0),(.22,2.2),(.5,3.2),(.78,2.2),(1,0))):   # 펴진 구간은 가운데를 도톰하게 해 뒷면이 비치지 않게 함
                    low=g_*float(sstep(.35,.6,i/(n-1)))*min(1.,(1-i/(n-1))/.12)-float((row[k_]-pa-(pb-pa)*u_)@d_) if 0<k_<4 and i/(n-1)>.35 else 0.
                    row[k_]=row[k_]+d_*(e_+max(0.,low)*float(sstep(.35,.55,i/(n-1))))
            if i: row[5]=row[0].copy()
    if root==(2,3):   # 1번: 정면에서 본 바깥선을 안으로 꺾이지 않는 곡선 하나로 맞춤
        for row in P[1:-1]:
            dx=float(pchip(EDGE1[0],EDGE1[1],np.array([row[4][2]]))[0])-row[4][0]
            for k_,u_ in enumerate((0,.2,.55,.9,1)): row[k_]=row[k_]+np.array([dx*u_,0,0])
            row[5]=row[0].copy()
    if root: collar(root,P[0][:5],m)
    if root in LIFT:   # 머리에 붙는 구간은 뒷면 대신 뒤쪽 가장자리의 옆면만 세움. 귀 위처럼 머리에서 떨어지는 구간은 뒷면을 막음
        for i,row in enumerate(P):
            if root!=(2,3): row[:5]=row[:5][::-1]
            elif 0<i<n-1: row[0]=row[0]-np.array([row[0][0],row[0][1]-YC,0])/math.hypot(row[0][0],row[0][1]-YC)*1.8*float(sstep(396,408,row[0][2])*sstep(440,426,row[0][2]))   # 앞머리 밑으로 넣어 외곽선이 비치지 않게 함
            h_=on_surf(row[4],-2.5) if i<n-1 else None; fr=i<n-1 and on_surf(row[0],0,REAL) is not None; b_=row[0]-np.array([row[0][0],row[0][1]-YC,0])/math.hypot(row[0][0],row[0][1]-YC)*2.5*float(sstep(396,408,row[0][2])) if root==(2,3) else row[0]
            f_=0. if h_ is None or not fr else float(sstep(386,404,row[4][2])) if root==(2,3) else float(sstep(.62,.42,i/(n-1)))   # 펴진 끝부분은 뒷면을 막음
            row[5]=b_.copy() if f_==0 else b_*(1-f_)+h_*f_
    ln_u=sum(np.linalg.norm(P[i+1][2]-P[i][2]) for i in range(n-1)); wd_=max(np.linalg.norm(q[4]-q[0]) for q in P); nq=max(2,round(wd_/13)); sd_=abs(float(tip[0]))*.37+float(tip[-1])*.11
    def pt(U,V,X,Y,Z):
        u=U*5; u=np.where(u<4,u/2,u-2); c=hflow(hcol(U,V,X,Y,Z),u/2*nq,V*ln_u,fz(Z)-424,sd_,env=.45+.55*sstep(0,.07,V),tip=sstep(.55,.95,V)*.8); c=mix(c,HL,np.exp(-((u-.75)/.42)**2)*sstep(.15,.5,V)*.5); e=np.minimum(u,np.abs(u-2)); c=mix(c,hexc('3f2826'),(1-sstep(.0,.30,e))*sstep(ln0,ln0+.25,V)*.7)
        return mix(c,hexc('4d3331'),(u>2)*.85)
    i=n//2; p=P[i]; rv=np.cross(p[3]-p[1],P[i+1][1]-p[1])@(p[1]-np.array([0,YC,p[1][2]-10]))<0; P=[z_[::-1] for z_ in P] if rv else P
    HAIR.grid(P,size,(lambda U,V,X,Y,Z:pt(1-U,V,X,Y,Z)) if rv else pt,w_head,closed=root not in LIFT,flip=False,mirror=m,fin=True,skip=(lambda l,i,j:i<((1 if root in LIFT else n*.3)) and j==(0 if rv else 4)) if root else None)   # 머리에 붙는 뿌리 쪽 뒷면은 만들지 않음
# 앞머리: 사용자가 그린 선 기준. 양옆으로 쓸리는 가닥 둘 + 가운데 큰 덩어리 둘
def lk(l,r,tip,n=6,h=6.,lift=4.,m=False,size=(70,190),seed=0.,ln0=.25,eb=-.3,tuck=0.,root=None): spike(l,r,tip,n,h,lift,m,size,seed,ln0,eb,tuck,root)
# 세 구역: 뒷머리(캡+갈래) -> 옆머리를 먼저 얼굴 옆선까지 깔고 -> 앞머리를 그 위에 도톰하게 겹침
# 사용자가 정면 그림에 칠한 모양(파랑 옆머리, 빨강 앞머리)을 정면 x, 높이 z 로 옮긴 좌표
def fa(x,z,off):   # 정면에서 x 로 보이는 각도
    lo,hi=0.,89.
    for _ in range(24):
        m=(lo+hi)/2
        if hull(rad(m),z,off)[0]<abs(x): lo=m
        else: hi=m
    return math.copysign(lo,x)
def fl_(pts,off): return [(fa(x,z,off*float(sstep(492,430,z))),z) for x,z in pts]
# 옆머리(파랑): 귀 위에서 뒤로 뻗는 가닥 둘 + 얼굴 옆선을 덮는 긴 가닥. 측면 그림의 y, 정면 그림의 x 를 함께 맞춤
h3=lambda a,z,o:tuple(hull(rad(a),z,o))
# 옆머리 2·3번: 사용자가 그린 빨간 선(측면의 y, z) 기준. 머리 곡면에 붙어서 내려오고 끝만 살짝 들림
def hy(y,z,o):   # 머리 곡면 위에서 앞뒤 위치가 y 인 점
    lo,hi=0.,180.
    for _ in range(26):
        m=(lo+hi)/2; lo,hi=(m,hi) if hull(rad(m),z,o)[1]<y else (lo,m)
    return tuple(hull(rad(lo),z,o))
SN=[hy(-6,489,-1),hy(1,470,.5),hy(13,446,3),hy(24,424,3.5)]
SU=[hy(8,489,-1),hy(14,470,1.5),hy(23,448,3),hy(35,431,2.5)]; SL=[h3(26,490,1),h3(41,470,3),hy(-19,438,0),hy(-3,402,-3),hy(7,381,2),hy(28,372,2)]
SN3=[hy(-6,489,-1),hy(-3,470,.5),hy(4,446,3),hy(13,424,3.5)]   # 3번의 앞쪽 가장자리: 2번 밑으로 5만큼 들어감
lk(SN+[hy(33,398,3),hy(41,382,2.5)],SL,hy(55,369,1.5),13,5.,0,True,root=(5,3))
lk(SU,SN3,hy(50,417,1.5),10,5.,0,True,root=(7,5))
# 옆머리 1번: 사용자가 측면·정면·비스듬한 앞모습 세 방향에 그린 주황 모양 기준 (뒤쪽 선)
_z=lambda z,t:float(np.interp(z,[q[0] for q in t],[q[1] for q in t]))
S1X=[(313.5,44.2),(322,55.2),(336,65.9),(357,72.9),(379,75.6),(403,76.2),(424.5,74.4),(444,68.9),(462,59.8)]      # 정면에서 x
S1Y=[(313.6,-57.6),(316,-50.6),(327,-34.5),(340.5,-18.3),(357,-7.5),(381,-2.7),(413,-4.9),(440,-12.9),(462,-23.7)]  # 측면에서 y
S1U=[(311,-8.6),(315,-19.4),(325,-31.8),(343,-42),(365,-48.5),(389,-49),(421,-43.6),(450,-35.6),(462,-31)]         # 비스듬한 앞모습의 가로 위치
def s1(z):   # 세 그림이 조금씩 달라 오차가 고르게 나뉘는 위치를 씀
    x,y=_z(z,S1X),_z(z,S1Y); d=(.819*x+.574*y+_z(z,S1U))/2; x-=d*.819; y-=d*.574
    h=hy(y,z,8.5); k=float(sstep(380,416,z)); print('S1',z,round(x,1),round(y,1),'hull',round(h[0],1)); return (x+max(0,h[0]-x)*k,y,z)
SIx=lambda z:float(np.interp(z,[329,345,370,394,418,446,469,491],[47.5,50.6,52.5,51.5,44,38,31,12]))
SI=[h3(fa(SIx(z),z,3),z,3) for z in (491,472,452,430,406,382,360,344,331)]
SO=[h3(36,490,5)]+[s1(z) for z in (466,446,424,400,376,354,336,322)]
lk(SI,SO,(44,-57,312.5),15,5.5,0,True,root=(2,3))
BL=[([(-22,490),(-42,468),(-51,444),(-53,418),(-53,400)],[(-6,490),(-13,468),(-19,446),(-25,425),(-37,401)],(-53.5,385),7.6),
    ([(-9,490),(-17,468),(-22,446),(-25,425),(-12,398)],[(3,490),(4,468),(3,444),(1,416),(4.5,396)],(8,384),8.6),
    ([(0,490),(1,468),(0,444),(1,414),(22,391)],[(16,490),(30,468),(38,444),(41,405),(45,390)],(47,376),9.4),
    ([(13,490),(26,468),(34,444),(41,402),(48,393)],[(22,490),(42,468),(51,444),(55,418),(55.5,400)],(55.5,384),7.6)]
for k_,(l_,r_,t_,lf_) in enumerate(BL): lk(fl_(l_,lf_),fl_(r_,lf_),fl_([t_],lf_)[0],14,6.,lf_,size=(84,180),seed=(-.2,.1,0,.2)[k_],tuck=8.,root=((30,31),(31,32),(0,1),(1,2))[k_])
# 땋은 머리

path=catmull(BP,80); L=[0]
for a,b in zip(path,path[1:]): L.append(L[-1]+np.linalg.norm(b-a))
at=lambda s:np.array([np.interp(s,L,[p[k] for p in path]) for k in range(3)])+(path[-1]-path[-2])/np.linalg.norm(path[-1]-path[-2])*max(0,s-L[-1])
# 땋은 머리 전체가 사각 격자 통 하나. 좌우 두 줄의 굴곡이 반 칸씩 엇갈리고, 이웃한 굴곡은 골의 점을 함께 씀
# 앞 가운데에서 오른쪽으로 돌아 뒤 가운데까지: (옆, 앞, 축 방향 밀림). 왼쪽 줄은 좌우 대칭
SEC=[(0,.46,.62),(.42,.76,.34),(.84,.66,-.02),(1.10,.08,-.32),(.84,-.56,-.02),(.42,-.66,.34),(0,-.42,.62)]
PH=[(.52,0.),(.98,-.14),(1.14,0.),(1.04,.18)]   # 한 굴곡 안의 네 줄: 굵기, 축 방향 밀림 (아래쪽이 더 가파르게 접힘)
_c=np.mean(BRING,0); S0=min(np.linspace(0,L[-1],200),key=lambda q:np.linalg.norm(at(q)-_c))+5; S1=L[-1]-3; NR=12; pit=(S1-S0)/NR*4
def frame(q):
    t=at(q+3)-at(max(0,q-3)); t/=np.linalg.norm(t); n=np.array([.55,-.83,0]); n-=t*(n@t); n/=np.linalg.norm(n); return t,n,np.cross(t,n)
B=[]
for i in range(NR+1):
    q=S0+(S1-S0)*i/NR; r_=23.5-4.5*i/NR; e=float(sstep(0,1.5,i)); z_=float(sstep(NR,NR-1.6,i)); row=[]
    for j in range(12):
        sg=1 if j<6 else -1; x,y,a=SEC[j] if j<=6 else SEC[12-j]; x*=sg
        if j%6==0: x=.11*math.cos(i*math.pi/2); m=1.; d=0.   # 가운데 선은 부푼 쪽에 밀려 지그재그가 됨
        else: m,d=PH[(i+(0 if sg>0 else 2))%4]; x=sg*.42+(x-sg*.42)*m; y*=m
        k=(.84+.16*e)*(.27+.73*z_); t,n,sd=frame(q); w=e*z_
        row.append(at(q)+t*((a*r_+d*pit/4)*w)+sd*x*r_*k+n*y*r_*k)
    B.append(row+[row[0]])
def outw(G,i,j,c): n=np.cross(G[i][j+1]-G[i][j],G[i+1][j]-G[i][j]); return n@(G[i][j]-c)>0
RV=not outw(B,2,3,np.mean(B[2][:12],0)); rv_=lambda G,f:([w[::-1] for w in G],lambda U,V,X,Y,Z:f(1-U,V,X,Y,Z)) if RV else (G,f)
def braid_paint(U,V,X,Y,Z):
    u=U*12; v=V*NR; lf=u>6; w=np.where(lf,12-u,u)/6; f=(v+lf*2)/4; id_=np.floor(f); f=f-id_
    c=hflow(flat(U,HC),f*3+id_*7+lf*3+.3*np.sin(w*6),w*75,(w-.30)*55,5.3,hi=.55,long=False)   # 가닥은 바깥에서 가운데로 흐름
    c=mix(c,hexc('452c2a'),np.clip((1-sstep(.02,.24,f))*.85+sstep(.86,1,f)*.85+(1-sstep(0,.10,w))*.45+sstep(.90,1,w)*.45,0,.9)); return mix(hcol(U,V,X,Y,Z),c,sstep(0,.13,V))
G_,f_=rv_(B,braid_paint); HAIR.grid(G_,(300,230),f_,w_braid,closed=True,flip=False,mirror=True,fin=True)
# 뒷머리 갈래의 끝 고리와 땋은 머리의 첫 고리를 삼각형으로 이음
A=BRING; D=B[0][:12]; ar=lambda R_:sum(np.cross(R_[i]-R_[0],R_[(i+1)%len(R_)]-R_[0]) for i in range(len(R_)))
if ar(A)@ar(D)<0: A=A[::-1]
ja=min(range(len(A)),key=lambda i:np.linalg.norm((A[i]-np.mean(A,0))/20-(D[0]-np.mean(D,0))/12)); A=A[ja:]+A[:ja]; na,nd=len(A),12; i=j=0; F=[]
while i<na or j<nd:
    da=np.linalg.norm(A[(i+1)%na]-D[j%nd]) if i<na else 1e9; db=np.linalg.norm(A[i%na]-D[(j+1)%nd]) if j<nd else 1e9
    if abs((i+1)/na-j/nd)>.22: da+=50
    if abs(i/na-(j+1)/nd)>.22: db+=50
    if da<=db: F.append([i%na,na+j%nd,(i+1)%na]); i+=1
    else: F.append([i%na,na+j%nd,na+(j+1)%nd]); j+=1
V_=A+list(D); c_=np.mean(V_,0)
if sum(np.cross(V_[f[1]]-V_[f[0]],V_[f[2]]-V_[f[0]])@(V_[f[0]]-c_) for f in F)<0: F=[f[::-1] for f in F]
rg=HAIR.at.alloc(20,20); HAIR.at.paint(rg,np.array([[V_[0],V_[1]],[V_[na],V_[na+1]]]),hcol); HAIR.add([np.array([v[0],v[1],float(unz(v[2]))]) for v in V_],F,[[HAIR.at.uv(rg,.5,.1 if k<na else .9) for k in f] for f in F],w_braid,True,False)
# 끝술: 땋은 머리의 마지막 고리에서 그대로 이어지고, 끝만 네 갈래로 뾰족하게 갈라짐
TL=[47,38,40,37]; t,n,sd=frame(S1); c0=np.mean(B[-1][:12],0); T=[B[-1]]
for q,rr in ((.16,9.),(.38,14.5),(.60,15.),(.80,0),(1.,0),(.62,3.)):
    row=[]
    for j in range(12):
        k=j%3; tip=k==0; g=(j+{0:0,1:.28,2:-.28}[k])*math.pi/6; ln=TL[((j+1)//3)%4]
        if q==.62: R_,l_=3.,20.
        elif q==1.: R_,l_=(8.5,ln) if tip else (9.,30.)
        elif q==.8: R_,l_=(13.8,ln*.78) if tip else (11.,27.)
        else: R_,l_=rr*(1.08 if tip else 1-.24*float(sstep(.1,.6,q))),q*40*(.94 if tip else .86)
        row.append(c0+np.array([0,0,-1.])*l_+sd*math.sin(g)*R_*1.02+n*math.cos(g)*R_*(.66 if math.cos(g)>0 else .86))
    T.append(row+[row[0]])
def tail_paint(U,V,X,Y,Z):
    u=U*4; e=np.abs(u-np.round(u)); c=hflow(flat(U,HC),U*12,V*60,(.34-V)*60,2.7,hi=.6,long=False); c=mix(c,HL,np.exp(-(e/.16)**2)*sstep(.15,.5,V)*.5)
    return mix(c,hexc('4a302d'),np.clip((1-sstep(0,.16,V))*.8+sstep(.28,.5,e)*sstep(.15,.45,V)*.75+sstep(.82,.90,V)*.9,0,.9))
G_,f_=rv_(T,tail_paint); HAIR.grid(G_,(200,110),f_,w_braid,closed=True,cap1=True,flip=False,mirror=True,fin=True)
bow(HAIR,(75,-62,247),(.93,.36,0),(.36,-.93,.05),.82,w_braid,mirror=True,tails=((.6,-1),),tl=24)

# ---------------------------------------------------------------- 씬 구성
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=BASE)
arm=next(o for o in bpy.data.objects if o.type=='ARMATURE')
for o in list(bpy.data.objects):
    if o is not arm: bpy.data.objects.remove(o,do_unlink=True)
for a in list(bpy.data.actions): bpy.data.actions.remove(a)
arm.animation_data_clear()
arm.location=(0,0,JF['Pelvis'][2]*S)
bpy.context.view_layer.update()
bpy.context.view_layer.objects.active=arm; arm.select_set(True)
bpy.ops.object.mode_set(mode='EDIT'); eb=arm.data.edit_bones; inv=arm.matrix_world.inverted()
targets={}
for k,p in JF.items():
    if k in ('Pelvis','Spine','Spine1','Spine2','Neck','Head'): targets['Bip001 '+k]=p
    else:
        for q,sg in (('L',1),('R',-1)): targets[f'Bip001 {q} {k}']=(p[0]*sg,p[1],p[2])
for k,pts in FJ.items():
    for i,p in enumerate(pts):
        for q,sg in (('L',1),('R',-1)): targets[f'Bip001 {q} Finger{k}'+('' if i==0 else str(i))]=(p[0]*sg,p[1],p[2])
palm=wr+H*12-HT_*6; targets['Bip001 Prop1']=(-palm[0],palm[1],palm[2])
missing=[k for k in targets if k not in eb]; assert not missing,missing
for b in eb: b.use_connect=False
delta={b.name:((b.tail-b.head).copy(),b.roll) for b in eb}   # 본 축 방향은 원본 유지
for n,p in targets.items():
    b=eb[n]; d,ro=delta[n]; b.head=inv@(Vector(p)*S); b.tail=b.head+d*.6; b.roll=ro
def nb(n,h,t,par): b=eb.new(n); b.head=inv@(Vector(fp(h))*S); b.tail=inv@(Vector(fp(t))*S); b.parent=eb[par]
for q,sg in (('L',1),('R',-1)):
    m=lambda p:(p[0]*sg,p[1],p[2]); c=[m((x,y,unz(z))) for x,y,z in BJ]
    for i in range(3): nb(f'SD_Braid_{q}_0{i+1}',c[i],c[i+1],'Bip001 Head' if i==0 else f'SD_Braid_{q}_0{i}')
    for a,k in CO:
        p=lambda W,D,B,z:tuple(ring(W,D,B,rad(a)*sg,z)); f=[p(62,60,50,272),p(95,75,70,212),p(138,62,93,130)]
        nb(f'SD_Coat_{k}_{q}_01',f[0],f[1],'Bip001 Pelvis'); nb(f'SD_Coat_{k}_{q}_02',f[1],f[2],f'SD_Coat_{k}_{q}_01')
bpy.ops.object.mode_set(mode='OBJECT')
os.makedirs(OUT,exist_ok=True); tot=0
for pt in (BODY,FACE,HAIR):
    ky={}; mp=[]; nv=[]; nw=[]
    for p,w in zip(pt.v,pt.w):
        k=tuple(np.round(p,2)+0.)
        if k not in ky: ky[k]=len(nv); nv.append(p); nw.append(w)
        mp.append(ky[k])
    nf=[]; nu=[]; seen=set()
    for f,u in zip(pt.f,pt.uv):
        g=[mp[i] for i in f]; h=frozenset(g)
        if len(h)<len(g) or h in seen: continue
        seen.add(h); nf.append(g); nu.append(u)
    pt.v,pt.w,pt.f,pt.uv=nv,nw,nf,nu
    N_=pt.at.n*pt.at.K; im=bpy.data.images.new('SDWitch_'+pt.name,N_,N_); px=np.ones((N_,N_,4),dtype=np.float32); px[...,:3]=pt.at.img[::-1]
    if int(pt.at.sky.max())<=pt.at.n//2:   # 아래 절반이 비어 있으면 잘라서 텍스처 메모리를 반으로 줄임
        px=px[N_//2:]; im.scale(N_,N_//2); pt.uv=[[(a,2*b-1) for a,b in u] for u in pt.uv]
    im.pixels.foreach_set(px.ravel())
    im.filepath_raw=os.path.join(OUT,f'SDWitch_{pt.name}.png'); im.file_format='PNG'; im.save()
    me=bpy.data.meshes.new('SDWitch_'+pt.name); me.from_pydata([tuple(arm.matrix_world.inverted()@Vector(p*S)) for p in pt.v],[],pt.f); ul=me.uv_layers.new(name='UVMap')
    assert len(me.polygons)==len(pt.f)
    for pl,u in zip(me.polygons,pt.uv):
        pl.use_smooth=True
        for li,x in zip(pl.loop_indices,u): ul.data[li].uv=x
    sa=rad(80 if pt.name=='Hair' else 62)
    if hasattr(me,'use_auto_smooth'): me.use_auto_smooth=True; me.auto_smooth_angle=sa
    else: me.set_sharp_from_angle(angle=sa)   # Blender 4.1+
    mat=bpy.data.materials.new('SDWitch_'+pt.name); mat.use_nodes=True; nt=mat.node_tree; tx=nt.nodes.new('ShaderNodeTexImage'); tx.image=im; bs=nt.nodes['Principled BSDF']; bs.inputs['Roughness'].default_value=1; bs.inputs['Specular' if 'Specular' in bs.inputs else 'Specular IOR Level'].default_value=0; nt.links.new(tx.outputs[0],bs.inputs['Base Color']); mat.use_backface_culling=True
    me.materials.append(mat); o=bpy.data.objects.new('SDWitch_'+pt.name,me); bpy.context.scene.collection.objects.link(o)
    for i,w in enumerate(pt.w):
        assert abs(sum(w.values())-1)<1e-3 and len(w)<=4,(pt.name,w)
        for g,x in w.items():
            assert g in arm.data.bones,g
            (o.vertex_groups.get(g) or o.vertex_groups.new(name=g)).add([i],x,'REPLACE')
    o.parent=arm; md=o.modifiers.new('Armature','ARMATURE'); md.object=arm
    t=sum(len(f)-2 for f in pt.f); tot+=t; print('TRIS',pt.name,t,'verts',len(pt.v),'atlas used',pt.at.y+pt.at.h,'/',pt.at.n)
print('TRIS total',tot)
sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); sys.dont_write_bytecode=True; import cull; cull.run([bpy.data.objects['SDWitch_'+n] for n in ('Face','Hair')])   # 머리 속에 묻혀 보이지 않는 면 제거
if len(ARGS)>2:   # 3번째 인자: Unity 쪽 FBX/텍스처 폴더
    import shutil; U3=ARGS[2]; os.makedirs(U3,exist_ok=True)
    for n in ('Body','Face','Hair'): shutil.copy(os.path.join(OUT,f'SDWitch_{n}.png'),U3)
    bpy.ops.export_scene.fbx(filepath=os.path.join(U3,'SDWitch.fbx'),object_types={'ARMATURE','MESH'},add_leaf_bones=False,bake_anim=False,mesh_smooth_type='FACE',use_mesh_modifiers=False,path_mode='STRIP')
bpy.ops.file.pack_all(); bpy.context.preferences.filepaths.save_version=0
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT,'SDWitch.blend'))
