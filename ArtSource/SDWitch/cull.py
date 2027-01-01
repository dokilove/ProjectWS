# 안 보이는 면 제거. 머리뼈에만 붙은 면 가운데, 같은 머리뼈에 붙은 다른 면에 어느 방향에서나 가려지는 것을 지움
# 가리는 쪽과 가려지는 쪽이 늘 함께 움직이므로, 어떤 애니메이션에서도 지운 자리가 드러나지 않음
import bmesh
import numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree
N=160   # 시선 방향 수
def run(ms,bone='Bip001 Head'):
    V=[]; T=[]; O=[]
    for k,o in enumerate(ms):
        me=o.data; me.calc_loop_triangles(); g=o.vertex_groups[bone].index; rg=[sum(x.weight for x in v.groups if x.group==g)>.999 for v in me.vertices]; n0=len(V); V+=[tuple(o.matrix_world@v.co) for v in me.vertices]
        for t in me.loop_triangles:
            if all(rg[i] for i in t.vertices): T.append([i+n0 for i in t.vertices]); O.append((k,t.polygon_index))
    P=np.array(V); T=np.array(T); tree=BVHTree.FromPolygons(V,T.tolist()); nn=np.cross(P[T[:,1]]-P[T[:,0]],P[T[:,2]]-P[T[:,0]]); nn/=np.linalg.norm(nn,axis=1,keepdims=True).clip(1e-12)
    i=np.arange(N)+.5; z=1-2*i/N; a=2*np.pi*i/((1+5**.5)/2); DIR=np.stack([np.sqrt(1-z*z)*np.cos(a),np.sqrt(1-z*z)*np.sin(a),z],1)
    BC=np.array([(1/3,1/3,1/3),(.9,.05,.05),(.05,.9,.05),(.05,.05,.9),(.48,.48,.04),(.04,.48,.48),(.48,.04,.48)])
    def free(q,d):
        q=Vector(q); dv=Vector(d)
        for _ in range(12):
            h=tree.ray_cast(q,dv)
            if h[0] is None: return True
            if nn[h[2]]@d>0: return False   # 보는 쪽에서 앞면일 때만 가려짐 (뒷면은 그려지지 않으므로 통과)
            q=h[0]+dv*1e-4
        return False
    seen=set()
    for f,o in enumerate(O):
        if o not in seen and any(free(b@P[T[f]]+nn[f]*2e-4,d) for b in BC for d in DIR[DIR@nn[f]>.03]): seen.add(o)
    for k,o in enumerate(ms):
        kill={p for j,p in O if j==k and (j,p) not in seen}; bm=bmesh.new(); bm.from_mesh(o.data); bm.faces.ensure_lookup_table(); n=lambda:sum(len(f.verts)-2 for f in bm.faces); a_=n()
        bmesh.ops.delete(bm,geom=[bm.faces[i] for i in kill],context='FACES'); b_=n(); bm.to_mesh(o.data); bm.free(); o.data.update(); print('CULL',o.name,a_,'->',b_)
