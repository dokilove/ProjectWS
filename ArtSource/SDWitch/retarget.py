# CharBase 애니메이션을 SD 캐릭터 뼈대로 옮김. 본 축이 같으므로 월드 회전을 그대로 쓰고 이동만 다리 길이 비율로 줄임
import bpy,sys,math
from mathutils import Vector,Matrix,Quaternion
SK=.01
def load_anim(path):
    n=set(bpy.data.objects); bpy.ops.import_scene.fbx(filepath=path); new=[o for o in bpy.data.objects if o not in n]
    a=next(o for o in new if o.type=='ARMATURE')
    for o in new:
        if o is not a: bpy.data.objects.remove(o,do_unlink=True)
    return a
def rest_pelvis(o): return (o.matrix_world@o.data.bones['Bip001 Pelvis'].head_local).z
def apply(dst,src,k,first=[None]):
    # 현재 프레임의 src 자세를 dst 에 적용
    M=src.matrix_world; loc=M.to_translation()*k; R=M.to_quaternion().to_matrix()
    dst.rotation_mode='QUATERNION'; dst.location=loc; dst.rotation_quaternion=M.to_quaternion(); dst.scale=(SK,)*3
    W={}; H={}
    for b in dst.data.bones:   # 부모가 항상 먼저 옴
        pb=dst.pose.bones[b.name]; pb.rotation_mode='QUATERNION'; pr=W[b.parent.name] if b.parent else Matrix.Identity(3)
        rl=(b.parent.matrix_local.to_3x3().inverted()@b.matrix_local.to_3x3()) if b.parent else b.matrix_local.to_3x3()
        s=src.pose.bones.get(b.name)
        if s: w=s.matrix.to_3x3().normalized(); basis=(pr@rl).inverted()@w
        else: basis=Matrix.Identity(3); w=pr@rl
        H[b.name]=H[b.parent.name]+pr@(b.parent.matrix_local.to_3x3().inverted()@(b.head_local-b.parent.head_local)) if b.parent else (s.matrix.to_translation()*k if s else b.head_local.copy())
        W[b.name]=w; pb.rotation_quaternion=basis.to_quaternion(); pb.location=(0,0,0)
        if s and not b.parent:   # 골반 이동
            pb.location=b.matrix_local.to_3x3().inverted()@(s.matrix.to_translation()*k-b.head_local)
    # 무기 본: 오른손과의 간격을 손 크기 비율로 유지
    n='Bip001 Prop1'; h='Bip001 R Hand'
    if n in dst.pose.bones and n in src.pose.bones:
        b=dst.data.bones[n]; t=H[h]+(src.pose.bones[n].matrix.to_translation()-src.pose.bones[h].matrix.to_translation())*k
        dst.pose.bones[n].location=b.matrix_local.to_3x3().inverted()@(t-b.head_local); return (src.pose.bones[n].matrix.to_translation()-src.pose.bones[h].matrix.to_translation()).length
