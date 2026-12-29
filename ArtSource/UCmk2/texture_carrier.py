# 유니버설 캐리어 Mk II: 원본 FBX 의 UV 를 새로 펴고, 3D 위치를 기준으로 텍스처를 그린다.
# blender -b --factory-startup -P texture_carrier.py -- <원본 fbx> <출력 폴더> <미리보기 png> [Unity 폴더]
import bpy,sys,math,numpy as np
from mathutils import Vector
A=sys.argv[sys.argv.index('--')+1:]; SRC,OUT,PRE=A[:3]; UN=A[3] if len(A)>3 else None; N=2048
bpy.ops.object.select_all(action='SELECT'); bpy.ops.object.delete(); bpy.ops.import_scene.fbx(filepath=SRC)
s=bpy.context.scene; o=next(x for x in s.objects if x.type=='MESH'); me=o.data; W=o.matrix_world.copy()
bpy.context.view_layer.objects.active=o; o.select_set(True)
bpy.ops.object.mode_set(mode='EDIT'); bpy.ops.mesh.select_all(action='SELECT'); bpy.ops.uv.smart_project(angle_limit=math.radians(50),island_margin=.004,area_weight=0,correct_aspect=True,scale_to_bounds=False); bpy.ops.object.mode_set(mode='OBJECT')
uv=me.uv_layers.active.data; me.calc_loop_triangles()
V=np.array([W@v.co for v in me.vertices]); R=W.to_3x3().normalized(); FN=np.array([R@p.normal for p in me.polygons])
# 연결 조각 -> 부품 분류
key={}; par=[key.setdefault(tuple(np.round(v,4)),i) for i,v in enumerate(V)]
def f(i):
    while par[i]!=i: par[i]=par[par[i]]; i=par[i]
    return i
for e in me.edges: par[f(e.vertices[0])]=f(e.vertices[1])
G={}
for p in me.polygons: G.setdefault(f(p.vertices[0]),[]).append(p.index)
part=np.zeros(len(me.polygons),int); ctr=np.zeros((len(me.polygons),3)); kind={}
for r,ps in G.items():
    P=V[[i for q in ps for i in me.polygons[q].vertices]]; a,b=P.min(0),P.max(0); k=0 if len(ps)>200 else 1 if len(ps)>100 else 3 if b[2]-a[2]<.2 else 2
    part[ps]=k; ctr[ps]=(a+b)/2
# 꺾인 모서리 (볼록/오목)
canon=[key[tuple(np.round(v,4))] for v in V]; ed={}
for p in me.polygons:
    c=[canon[i] for i in p.vertices]
    for a,b in zip(c,c[1:]+c[:1]): ed.setdefault((min(a,b),max(a,b)),[]).append(p.index)
CX,CC=[],[]
FC=np.array([W@p.center for p in me.polygons])
for (a,b),q in ed.items():
    if a==b or len(q)!=2 or part[q[0]]!=0: continue
    if FN[q[0]]@FN[q[1]]<.9: (CC if FN[q[0]]@(FC[q[1]]-FC[q[0]])>0 else CX).append((V[a],V[b]))
print('EDGE convex',len(CX),'concave',len(CC))
# 텍셀마다 위치·법선·부품 기록
POS=np.zeros((N,N,3),np.float32); NOR=np.zeros((N,N,3),np.float32); PID=np.full((N,N),-1,np.int32); ov=0
for t in me.loop_triangles:
    q=np.array([uv[l].uv for l in t.loops])*N; P=V[list(t.vertices)]; a,b=np.floor(q.min(0)).astype(int)-1,np.ceil(q.max(0)).astype(int)+1
    a=np.clip(a,0,N-1); b=np.clip(b,0,N-1); X,Y=np.meshgrid(np.arange(a[0],b[0]+1),np.arange(a[1],b[1]+1)); d,e=q[1]-q[0],q[2]-q[0]; D=d[0]*e[1]-d[1]*e[0]
    if abs(D)<1e-6: continue
    x,y=X+.5-q[0,0],Y+.5-q[0,1]; u=(x*e[1]-y*e[0])/D; v=(y*d[0]-x*d[1])/D; m=(u>=-1e-4)&(v>=-1e-4)&(u+v<=1.0001); u,v,X,Y=u[m],v[m],X[m],Y[m]
    ov+=((PID[Y,X]>=0)&(PID[Y,X]!=t.polygon_index)).sum(); POS[Y,X]=P[0]+u[:,None]*(P[1]-P[0])+v[:,None]*(P[2]-P[0]); NOR[Y,X]=FN[t.polygon_index]; PID[Y,X]=t.polygon_index
M=PID>=0; ys,xs=np.nonzero(M); P=POS[M].astype(float); n=NOR[M].astype(float); pid=PID[M]; K=part[pid]; C=ctr[pid]; x,y,z=P.T
print('UV fill',round(M.mean(),3),'overlap px',int(ov),'px/m',round(math.sqrt(M.sum()/sum(p.area for p in me.polygons)/W.to_scale()[0]**2)))
# ---- 도구
H=np.random.RandomState(7).rand(32,32,32)
def noise(p,fr):
    q=p*fr+100; i=np.floor(q).astype(int); t=q-i; t=t*t*(3-2*t); r=0
    for a in (0,1):
        for b in (0,1):
            for c in (0,1): r=r+H[(i[:,0]+a)%32,(i[:,1]+b)%32,(i[:,2]+c)%32]*(t[:,0] if a else 1-t[:,0])*(t[:,1] if b else 1-t[:,1])*(t[:,2] if c else 1-t[:,2])
    return r
def fbm(p,fr): return (noise(p,fr)*.5+noise(p,fr*2.1)*.3+noise(p,fr*4.3)*.2)
def ss(a,b,v): v=np.clip((v-a)/(b-a),0,1); return v*v*(3-2*v)
def mix(c,d,a): a=np.asarray(a,float)[...,None]; return c*(1-a)+np.asarray(d,float)*a
def hx(h): return np.array([int(h[i:i+2],16)/255 for i in (0,2,4)])
def edgedist(S,sel):
    d=np.full(len(P),9.); T=np.zeros(len(P)); Q=P[sel]; dd=d[sel]; tt=T[sel]
    for a,b in S:
        a=np.array(a); v=np.array(b)-a; L=np.linalg.norm(v)
        if L<1e-5: continue
        v=v/L; h=np.clip((Q-a)@v,0,L); r=np.linalg.norm(Q-a-h[:,None]*v,axis=1); m=r<dd; dd=np.where(m,r,dd); tt=np.where(m,h-L/2,tt)
    d[sel]=dd; T[sel]=tt; return d,T
def rect(a,b,ca,cb,w,h): return np.maximum(np.abs(a-ca)-w/2,np.abs(b-cb)-h/2)   # 음수 = 안쪽
hull=K==0; n1,n2,n3=fbm(P,2.2),fbm(P,9),noise(P,45)
dx,tx=edgedist(CX,hull); dc,tc=edgedist(CC,hull)
# ---- 차체: 카키 그린 + 짙은 '미키마우스' 위장
KH,DK,MET,MUD,RUST,WH=hx('7b7a4c'),hx('45483a'),hx('a9a58c'),hx('86704f'),hx('7a4a2c'),hx('dcd6be')
col=np.tile(KH,(len(P),1))*(1+(.16*(n1-.5)+.10*(n2-.5)))[:,None]
bl=np.full(len(P),9.); rs=np.random.RandomState(11)
for cx,cy,cz in [(sx,cy,cz) for sx in (-1.05,1.05) for cy,cz in ((-.95,1.42),(-.1,1.62),(.62,1.55),(1.3,1.25))]+[(-.6,-1.1,1.45),(.45,-1.2,1.55),(-.35,1.35,1.55),(.55,1.35,1.5),(0,-1.6,.8)]:
    for k in range(4):
        q=np.array([cx,cy,cz])+(rs.rand(3)-.5)*np.array([.2,.42,.3]); r=.15+.13*rs.rand(); bl=np.minimum(bl,np.linalg.norm(P-q,axis=1)-r)
col=mix(col,DK*1.0,hull*ss(.012,-.012,bl+.02*(n2-.5))*.92)
inside=hull&(((np.abs(x)<1.035)&(z>.80)&(y>-1.0)&(y<1.33)&((np.abs(n[:,2])>.5)&(z<1.3)|((n@np.array([0,0,1.])<.5)&((-(x*n[:,0])>.3)|((y>-.5)&(y<-.40)&(n[:,1]>.5))|((y>1.2)&(n[:,1]<-.5)))))))
col=np.where(inside[:,None],KH*.80*(1+.15*(n2-.5))[:,None],col)
inside|=hull&(n[:,2]>.7)&(z<1.0)&(x>0)&(y>-1.0-.28*np.clip(np.minimum(x/.33,(1.05-x)/.3),0,1)+.02)&(y<-.9)
floor=inside&(n[:,2]>.7)
pl=np.abs(((x+.11)%.22)-.11); col=mix(col,hx('6b5638')*(1),floor*.75); col=mix(col,hx('33291d'),floor*ss(.105,.109,pl))
# 판 이음선·리벳
def line(d,w=.006): return ss(w,w*.4,np.abs(d))
side=hull&(np.abs(n[:,0])>.9)&(np.abs(x)>1.03)&(z>.80); front=hull&(n[:,1]<-.9)&(y<-.9)&(z>.80); rear=hull&(n[:,1]>.9)&(y>1.3)&(z>.80); low=hull&(z<.78)
dark=np.zeros(len(P)); lite=np.zeros(len(P))
def rivets(d,t,sel,sp=.115,off=.045,r=.0125):
    global dark,lite
    u=(t+sp/2)%sp-sp/2; q=np.hypot(d-off,u); dark=np.maximum(dark,sel*ss(r*1.7,r,q)*.55); q2=np.hypot(d-off+.003,u+.003); lite=np.maximum(lite,sel*ss(r*.8,r*.4,q2)*.8)
rivets(dx,tx,hull&~inside)
for yy in (.12,.74): dark=np.maximum(dark,side*line(y-yy)*.8); rivets(np.abs(y-yy),z,side,off=.035)
dark=np.maximum(dark,rear*line(x)*.8); rivets(np.abs(x),z,rear,off=.035)
# 옆면 공구함 문
for yy,ww in ((.43,.42),):
    r=rect(y,z,yy,1.12,ww,.30); dark=np.maximum(dark,side*line(r,.008)*.9); lite=np.maximum(lite,side*line(r+.012,.005)*.35)
    for hy in (-.12,.12): dark=np.maximum(dark,side*ss(.004,-.004,rect(y,z,yy+hy,1.27,.05,.035))*.6)
    dark=np.maximum(dark,side*ss(.004,-.004,rect(y,z,yy,1.03,.09,.022))*.75)
# 뒷면 환기 그릴 / 앞면 운전수 관측창(차량 기준 오른쪽)과 기관총구
g=rect(x,z,-.52,1.15,.5,.34); dark=np.maximum(dark,rear*ss(.004,-.004,g)*(.45+.45*(np.abs(((z*18)%1)-.5)<.28))); lite=np.maximum(lite,rear*line(g,.012)*.5)
g=rect(x,z,-.55,1.20,.46,.20); dark=np.maximum(dark,front*line(g,.009)*.95); lite=np.maximum(lite,front*line(g+.014,.006)*.4); dark=np.maximum(dark,front*ss(.003,-.003,rect(x,z,-.55,1.215,.28,.030))*1.0)
for hx_ in (-.70,-.40): dark=np.maximum(dark,front*ss(.003,-.003,rect(x,z,hx_,1.305,.06,.03))*.6)
g=rect(x,z,.55,1.24,.20,.16); dark=np.maximum(dark,front*(line(g,.009)*.95+ss(.003,-.003,rect(x,z,.55,1.24,.08,.09))*.95).clip(0,1))
# 표식: 차량 번호와 부대 표지
s.render.engine='BLENDER_WORKBENCH'; td=bpy.data.curves.new('t','FONT'); td.body='T 84021'; td.align_x='CENTER'; td.align_y='CENTER'; to=bpy.data.objects.new('t',td); s.collection.objects.link(to); o.hide_render=True
cd=bpy.data.cameras.new('c'); cd.type='ORTHO'; cd.ortho_scale=4.6; co=bpy.data.objects.new('c',cd); s.collection.objects.link(co); co.location=(0,0,5); s.camera=co; s.render.resolution_x=512; s.render.resolution_y=128; s.render.film_transparent=True
s.render.filepath=PRE+'.txt.png'; bpy.ops.render.render(write_still=True); im=bpy.data.images.load(PRE+'.txt.png'); TX=np.array(im.pixels[:]).reshape(128,512,4)[...,3]; bpy.data.objects.remove(to); o.hide_render=False
def text(a,b,w,sel):
    u=a/w+.5; v=b/(w/4)+.5; ok=sel&(u>0)&(u<1)&(v>0)&(v<1); r=np.zeros(len(P)); r[ok]=TX[np.clip((v[ok]*128).astype(int),0,127),np.clip((u[ok]*512).astype(int),0,511)]; return r
mk=text(np.sign(x)*(y+.18),z-1.40,.66,side)+text(.52-x,z-1.42,.50,rear); worn=ss(.30,.42,n2+.15*n3)
col=mix(col,WH,np.clip(mk,0,1)*worn*.95)
for sel,ca in ((front,-.88),(rear,.86)):
    g=rect(x,z,ca,.955,.17,.17); col=mix(col,hx('a63a30'),sel*ss(.003,-.003,g)*(z>.955)*worn*.95); col=mix(col,hx('35507e'),sel*ss(.003,-.003,g)*(z<=.955)*worn*.95)
# 마모: 볼록한 모서리의 벗겨짐, 오목한 곳의 때
wear=hull*ss(.022,.004,dx+.030*(n2-.42)+.012*(n3-.5)); col=mix(col,MET,wear*.75)
col=mix(col,hx('2b2a20'),hull*ss(.05,.0,dc)*.45)
chip=hull*ss(.70,.76,n3)*ss(.60,.72,fbm(P+7,3)); col=mix(col,hx('4a4032'),chip*.7)
st=noise(np.c_[x*26,y*26,z*1.6],1)*ss(.55,.75,noise(np.c_[x*9,y*9,z*.6],1)); col=mix(col,hx('4d4230'),hull*(np.abs(n[:,2])<.4)*~inside*ss(.35,.7,st)*.35)
col=mix(col,hx('23231b'),dark); col=mix(col,hx('c4bf9b'),lite*.6)
# 차체 하부·흙받이의 진흙
mud=hull*ss(.95,.45,z+.45*(n1-.5)+.12*(n2-.5))*(~inside); col=mix(col,MUD*(.86+.3*n2[:,None]),mud*.72)
# ---- 궤도: 둘레 길이를 따라 링크를 나눔
tr=K==1; L2=V[[i for q in np.nonzero(part==1)[0] for i in me.polygons[q].vertices]][:,1:]; c2=(L2.min(0)+L2.max(0))/2; ang=np.arctan2(L2[:,1]-c2[1],L2[:,0]-c2[0]); od=np.argsort(ang); hp=[]
for a in np.linspace(-math.pi,math.pi,360,endpoint=False): d=np.array([math.cos(a),math.sin(a)]); hp.append(L2[np.argmax((L2-c2)@d)])
hp=[q for i,q in enumerate(hp) if np.linalg.norm(q-hp[i-1])>1e-4]; seg=[(hp[i],hp[(i+1)%len(hp)]) for i in range(len(hp))]; per=sum(np.linalg.norm(b-a) for a,b in seg); nl=round(per/.105); lk=per/nl
Q=P[tr][:,1:]; bd=np.full(len(Q),9.); S=np.zeros(len(Q)); acc=0
for a,b in seg:
    v=b-a; L=np.linalg.norm(v); v=v/L; h=np.clip((Q-a)@v,0,L); r=np.linalg.norm(Q-a-h[:,None]*v,axis=1); m=r<bd; bd=np.where(m,r,bd); S=np.where(m,acc+h,S); acc+=L
u=(S/lk)%1; w=np.abs(P[tr][:,0])-.89; tc_=hx('5b554b')*(.85+.35*n2[tr][:,None]); tc_=mix(tc_,RUST,ss(.5,.7,n1[tr])*.45)
tc_=mix(tc_,hx('1f1c18'),ss(.09,.05,np.minimum(u,1-u))); tc_=mix(tc_,hx('a19c8e'),ss(.07,.04,np.abs(u-.5))*.75); tc_=mix(tc_,hx('26221d'),ss(.012,.008,np.abs(np.abs(w)-.055))*(np.abs(u-.5)>.12)*.8)
tc_=mix(tc_,MUD,ss(.48,.66,n2[tr])*.5); col[tr]=tc_; print('TRACK per',round(per,2),'links',nl)
# ---- 바퀴
for k in (2,3):
    m=K==k; r=np.hypot(P[m][:,1]-C[m][:,1],P[m][:,2 if k==2 else 0]-C[m][:,2 if k==2 else 0]); a=np.arctan2(P[m][:,2 if k==2 else 0]-C[m][:,2 if k==2 else 0],P[m][:,1]-C[m][:,1]); face=np.abs(n[m][:,0 if k==2 else 2])>.7; end=np.abs(C[m][:,1])>1.3 if k==2 else np.zeros(m.sum(),bool)
    c=np.tile(hx('33302b'),(m.sum(),1))*(.85+.35*n2[m][:,None]); rim=np.where(end,.225,.185); body=KH*.92*(1+.14*(n2[m]-.5))[:,None]
    c=np.where((face&(r<rim))[:,None],body,c); c=mix(c,hx('23231b'),face*ss(.008,.003,np.abs(r-rim))*.9); c=mix(c,hx('c4bf9b'),face*ss(.006,.002,np.abs(r-rim+.013))*.4)
    nh=np.where(end,8,6); aa=((a/(2*math.pi)*nh)%1-.5)*2*math.pi/nh; hr=np.where(end,.150,.125); hd=np.hypot(r*np.cos(aa)-hr,r*np.sin(aa)); c=mix(c,hx('1f1e18'),face*ss(.030,.025,hd))
    c=mix(c,hx('23231b'),face*ss(.007,.003,np.abs(r-.062))*.85); ab=((a/(2*math.pi)*6)%1-.5)*2*math.pi/6; bd_=np.hypot(r*np.cos(ab)-.042,r*np.sin(ab)); c=mix(c,MET,face*ss(.010,.006,bd_)*.8); c=mix(c,MET,face*ss(.02,.014,r)*.5)
    c=mix(c,MET,(~face)*end*.35)
    c=mix(c,MUD*(.86+.3*n2[m][:,None]),ss(.40,.62,n1[m]*.5+n2[m]*.5+(.12 if k==2 else -.1))*.55); col[m]=c
# ---- 주변광 차폐
s.render.engine='CYCLES'; s.cycles.device='CPU'; s.cycles.samples=24; s.world=s.world or bpy.data.worlds.new('w'); s.world.light_settings.distance=.55
ao=bpy.data.images.new('ao',1024,1024); mt=bpy.data.materials.new('UCmk2'); mt.use_nodes=True; nd=mt.node_tree.nodes.new('ShaderNodeTexImage'); nd.image=ao; mt.node_tree.nodes.active=nd; me.materials.clear(); me.materials.append(mt)
for p in me.polygons: p.material_index=0
bpy.ops.object.bake(type='AO',margin=6); AO=np.array(ao.pixels[:],dtype=np.float32).reshape(1024,1024,4)[...,0]; AO=(AO+np.roll(AO,1,0)+np.roll(AO,-1,0)+np.roll(AO,1,1)+np.roll(AO,-1,1))/5
av=AO[ys//2,xs//2]; print('AO',round(float(av.min()),2),round(float(av.mean()),2)); sh=.45+.55*np.clip(av,0,1)**.8; col=col*(sh[:,None]*np.array([1,.985,.96])+(1-sh[:,None])*np.array([.10,.11,.16]))
top=np.where(n[:,2]>.7,1.06,1.0); col=np.clip(col*top[:,None],0,1)
IMG=np.zeros((N,N,3),np.float32); IMG[M]=col; F=M.copy()
for _ in range(10):   # 가장자리 번짐
    for ax,sg in ((0,1),(0,-1),(1,1),(1,-1)):
        g_=np.roll(F,sg,ax)&~F; IMG[g_]=np.roll(IMG,sg,ax)[g_]; F|=g_
IMG[~F]=KH; out=bpy.data.images.new('UCmk2_D',N,N); out.pixels.foreach_set(np.dstack([IMG,np.ones((N,N),np.float32)]).astype(np.float32).ravel()); out.filepath_raw=OUT+'/UCmk2_D.png'; out.file_format='PNG'; out.save()
# ---- 외곽선용 부드러운 법선을 정점 색에 저장 (유니티 메시 좌표: -x, z, -y)
acc={}
for p in me.polygons:
    L=p.vertices; 
    for j,i in enumerate(L):
        a,b,c=(Vector(V[L[j-1]])-Vector(V[i])),(Vector(V[L[(j+1)%len(L)]])-Vector(V[i])),None
        if a.length<1e-6 or b.length<1e-6: continue
        acc[canon[i]]=acc.get(canon[i],np.zeros(3))+FN[p.index]*a.angle(b)
vc=me.vertex_colors.new(name='smoothN')
for p in me.polygons:
    for l in p.loop_indices:
        q=acc.get(canon[me.loops[l].vertex_index],FN[p.index]); q=q/(np.linalg.norm(q)+1e-9); q=np.array([-q[0],q[2],-q[1]]); vc.data[l].color=list(q*.5+.5)+[1]
nd.image=out; mt.node_tree.links.new(nd.outputs[0],next(x_ for x_ in mt.node_tree.nodes if x_.type=='BSDF_PRINCIPLED').inputs[0])
# 원본 FBX 처럼 원점 기준이 되도록 물체 위치를 메시에 반영
from mathutils import Matrix
T=o.matrix_world.copy(); Rs=T.copy(); Rs.translation=(0,0,0); me.transform(Rs.inverted()); o.location=(0,0,0); bpy.context.view_layer.update()
bpy.ops.wm.save_as_mainfile(filepath=OUT+'/UCmk2_Tex.blend')
if UN:
    bpy.ops.object.select_all(action='DESELECT'); o.select_set(True); bpy.ops.export_scene.fbx(filepath=UN+'/UCmk2_Tex.fbx',use_selection=True,object_types={'MESH'},mesh_smooth_type='OFF',bake_anim=False,add_leaf_bones=False,path_mode='STRIP')
    import shutil; shutil.copy(OUT+'/UCmk2_D.png',UN+'/UCmk2_D.png')
# ---- 미리보기
s.render.engine='BLENDER_WORKBENCH'; d=s.display.shading; d.light='STUDIO'; d.color_type='TEXTURE'; d.show_cavity=False; s.render.resolution_x=760; s.render.resolution_y=540; s.render.film_transparent=False; cd.ortho_scale=4.3; s.view_settings.view_transform='Standard'
c0=Vector((V.min(0)+V.max(0))/2); I=[]
for az,el in ((35,30),(90,0),(215,30),(0,8),(0,89.9),(-40,50)):
    a,b=math.radians(az),math.radians(el); q=Vector((math.sin(a)*math.cos(b),-math.cos(a)*math.cos(b),math.sin(b))); co.location=c0+q*10; co.rotation_euler=q.to_track_quat('Z','Y').to_euler(); s.render.filepath=PRE+'.t.png'; bpy.ops.render.render(write_still=True); i=bpy.data.images.load(PRE+'.t.png',check_existing=False); I.append(np.array(i.pixels[:],dtype=np.float32).reshape(540,760,4))
Z=np.concatenate([np.concatenate(I[3:],1),np.concatenate(I[:3],1)],0); im=bpy.data.images.new('m',Z.shape[1],Z.shape[0]); im.pixels.foreach_set(Z.ravel()); im.filepath_raw=PRE; im.file_format='PNG'; im.save()
import os; os.remove(PRE+'.t.png'); os.remove(PRE+'.txt.png'); print('DONE')
