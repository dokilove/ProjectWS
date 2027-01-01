# 땋은 머리(SD_Braid_*) 움직임 계산: 매 프레임 팔·몸통을 피하고, 되도록 원래 자리에 가깝고, 앞뒤 프레임과 부드럽게 이어지게 함
# 길이 단위는 모델 좌표(1 = 3mm). 좌표축: x 좌우, -y 앞, z 위
import numpy as np
from mathutils import Matrix
LOOP=('idle','run')   # 처음과 끝이 이어지는 클립
NS=5                  # 뼈 하나에서 검사하는 점 수
def expm(v):   # 회전 벡터 -> 회전 행렬 (..., 3)
    t=np.linalg.norm(v,axis=-1)[...,None,None]; k=v/np.maximum(t[...,0],1e-9); K=np.zeros(v.shape[:-1]+(3,3)); K[...,0,1]=-k[...,2]; K[...,0,2]=k[...,1]; K[...,1,0]=k[...,2]; K[...,1,2]=-k[...,0]; K[...,2,0]=-k[...,1]; K[...,2,1]=k[...,0]
    return np.eye(3)+np.sin(t)*K+(1-np.cos(t))*(K@K)
def capsule(p,a,b,ra,rb):   # 점 p(F,N,3) 과 선분 a-b(F,3) 사이 여유 거리
    d=(b-a)[:,None]; t=np.clip(((p-a[:,None])*d).sum(-1)/(d*d).sum(-1),0,1)[...,None]; return np.linalg.norm(p-a[:,None]-d*t,axis=-1)-(ra+(rb-ra)*t[...,0])
def chain(P0,seg,a):   # P0(F,3) 시작점, seg(F,3,3) 원래 자리의 뼈 벡터, a(F,9) 뼈마다 더하는 회전
    G=[expm(a[:,:3])]; G.append(G[0]@expm(a[:,3:6])); G.append(G[1]@expm(a[:,6:])); q=P0; out=[]
    for i in range(3):
        v=np.einsum('fij,fj->fi',G[i],seg[:,i]); out.append(q[:,None]+v[:,None]*(np.arange(1,NS+1)/NS)[None,:,None]); q=q+v
    return np.concatenate(out,1),G
def solve(name,J,P0,seg,sg,R_BRAID=(12,13,11),info=None):
    """J: 관절 이름 -> (F,3) 위치, 'T' -> (F,3,3) 몸통 회전. sg: 왼쪽 +1, 오른쪽 -1"""
    F=len(P0); loop=name.startswith(LOOP); rb=np.repeat(R_BRAID,NS).astype(float); rb[:2]-=(8,3)   # 뿌리 쪽은 머리에 붙어 있으므로 여유를 줄임
    def clear(a):
        p,_=chain(P0,seg,a); c=[]
        for q in 'LR':
            u,f,h,e=[J[k+q] for k in('U','F','H','E')]; c+=[capsule(p,u,f,21,22)-rb,capsule(p,f,h,22,21)-rb,capsule(p,h,e,13,10)-rb]
        l=np.einsum('fji,fnj->fni',J['T'],p-J['S'][:,None]); z=l[...,2]; W=np.interp(z,[-90,-50,-10,20],[78,64,58,40]); D=np.interp(z,[-90,-50,-10,20],[56,50,44,32]); c.append((np.hypot(l[...,0]/W,l[...,1]/D)-1)*D-rb*.75)
        return p,np.stack(c,1)   # (F,7,N)
    _,c0=clear(np.zeros((F,9))); rest=seg/np.linalg.norm(seg,axis=-1)[...,None]
    w=np.array([.9,.9,1.6,.7,.7,1.6,.7,.7,1.6])*4
    def res(a,nb,ws):
        p,c=clear(a); pen=np.minimum(c-1.5,0).reshape(F,-1); tip=(p[:,-1]-p[:,NS-1])/60; up=np.maximum(tip[:,2:]+.55,0)*14   # 끝이 들리지 않게
        return np.concatenate([pen,a*w,(a-nb)*ws,up],1)
    def run(a):
        for it in range(70):
            nb=(np.roll(a,1,0)+np.roll(a,-1,0))/2
            if not loop: nb[0]=a[min(1,F-1)]; nb[-1]=a[max(F-2,0)]
            ws=30.; r=res(a,nb,ws); Jm=np.stack([(res(a+np.eye(9)[k]*1e-4,nb,ws)-r)/1e-4 for k in range(9)],-1)
            H=np.einsum('fri,frj->fij',Jm,Jm)+np.eye(9)*3.; g=np.einsum('fri,fr->fi',Jm,r); st=np.linalg.solve(H,g[...,None])[...,0]; st*=np.minimum(1,.25/np.maximum(np.abs(st).max(1,keepdims=True),1e-9)); a=a-st*.8
        return a,(res(a,a,0)**2).sum(1).mean()
    best=None
    for k,x in (('제자리',(0,0,0)),('바깥',(0,-.6*sg,0)),('안쪽',(0,.5*sg,0)),('뒤',(-.6,0,0))):   # 여러 방향에서 시작해 가장 나은 쪽을 고름
        a,c=run(np.tile(np.r_[x,0,0,0,0,0,0],(F,1)).astype(float))
        if info is not None: info.append((k,round(float(c),1),round(float(-np.minimum(clear(a)[1],0).min()),1)))
        if best is None or c<best[1]: best=(a,c)
    a=best[0]; G=chain(P0,seg,a)[1]
    return a,G,float(-np.minimum(c0,0).min()),float(-np.minimum(clear(a)[1],0).min())
TIP=(73,-54,167)      # 땋은 머리 끝 (왼쪽 기준, 머리끝 술까지)
class Recorder:
    """export_anims.py 에서 프레임마다 add() 로 자세를 모으고, key() 로 땋은 머리 뼈의 키를 찍음"""
    def __init__(s,arm,rest0=None):
        s.arm=arm; s.names=[b.name for b in arm.data.bones]; s.rest={b.name:np.array(b.matrix_local) for b in arm.data.bones}; s.M=[]; s.fr=[]; s.rest0=rest0
    def add(s,frame): w=np.array(s.arm.matrix_world); s.M.append([w@np.array(s.arm.pose.bones[n].matrix) for n in s.names]); s.fr.append(frame)
    def key(s,name):
        M=np.array(s.M); ix=s.names.index; unit=lambda X:X/np.cbrt(np.linalg.det(X))[...,None,None]
        R={n:s.rest0@m for n,m in s.rest.items()}; rr=lambda n:unit(R[n][:3,:3][None])[0]; rot=lambda n:unit(M[:,ix(n),:3,:3])@rr(n).T
        L=lambda X:np.linalg.norm(X,axis=-1).mean(); k='Bip001 L '; u=L(M[:,ix(k+'Forearm'),:3,3]-M[:,ix(k+'UpperArm'),:3,3])/L(R[k+'Forearm'][:3,3]-R[k+'UpperArm'][:3,3])*.003; P=lambda n:M[:,ix(n),:3,3]/u; J={}
        for q,sg in (('L',1),('R',-1)):
            J['U'+q],J['F'+q],J['H'+q]=[P(f'Bip001 {q} {x}') for x in ('UpperArm','Forearm','Hand')]; J['E'+q]=J['H'+q]+rot(f'Bip001 {q} Hand')@np.array([.762*sg,0,-.647])*24
        J['S']=P('Bip001 Spine2'); J['T']=rot('Bip001 Spine2'); H=rot('Bip001 Head'); rep=[]
        for q,sg in (('L',1),('R',-1)):
            bn=[f'SD_Braid_{q}_0{i}' for i in (1,2,3)]; c=np.array([R[n][:3,3]/.003 for n in bn]+[np.array(TIP)*[sg,1,1]]); seg=np.einsum('fij,nj->fni',H,np.diff(c,axis=0))
            a,G,x,y=solve(name,J,P(bn[0]),seg,sg); rep.append((q,round(x,1),round(y,1)))
            W=[G[i]@H@rr(n) for i,n in enumerate(bn)]; par=unit(M[:,ix('Bip001 Head'),:3,:3]); pr='Bip001 Head'
            for i,n in enumerate(bn):   # 원하는 방향을 부모 기준 회전으로 바꿔 키를 찍음
                loc=rr(pr).T@rr(n); B_=np.swapaxes(par@loc,1,2)@W[i]; pb=s.arm.pose.bones[n]; pb.rotation_mode='QUATERNION'; last=None
                for f,m in zip(s.fr,B_):
                    z=Matrix(m.tolist()).to_quaternion()
                    if last is not None and last.dot(z)<0: z.negate()
                    last=z.copy(); pb.rotation_quaternion=z; pb.keyframe_insert('rotation_quaternion',frame=f)
                par=W[i]; pr=n
        return rep
