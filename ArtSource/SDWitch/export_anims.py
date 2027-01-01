# CharBase 애니메이션을 SDWitch 뼈대로 옮겨 SDWitch@이름.fbx 로 내보냄: blender -b SDWitch.blend -P export_anims.py -- <CharBase 폴더> <출력 폴더>
import bpy,sys,os,glob
sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); import retarget as R, braid
src,out=sys.argv[-2:]; sc=bpy.context.scene; d=next(o for o in bpy.data.objects if o.type=='ARMATURE')
sc.render.fps=30; REST=braid.np.array(d.matrix_world)
for f in sorted(glob.glob(os.path.join(src,'CharBase_01@*.fbx'))):
    n=os.path.basename(f).split('@')[1][:-4]; s=R.load_anim(f); a,b=[int(round(x)) for x in s.animation_data.action.frame_range]
    d.animation_data_clear(); act=bpy.data.actions.new(n); d.animation_data_create().action=act; pq={}; br=braid.Recorder(d,REST)
    for fr in range(a,b+1):
        sc.frame_set(fr); bpy.context.view_layer.update(); gap=R.apply(d,s,.564)
        for o in [d]+list(d.pose.bones):   # 쿼터니언 부호 뒤집힘 방지
            q=o.rotation_quaternion.copy()
            if o.name in pq and pq[o.name].dot(q)<0: q.negate(); o.rotation_quaternion=q
            pq[o.name]=q; o.keyframe_insert('rotation_quaternion',frame=fr)
        d.keyframe_insert('location',frame=fr); d.keyframe_insert('scale',frame=fr); [d.pose.bones[x].keyframe_insert('location',frame=fr) for x in ('Bip001 Pelvis','Bip001 Prop1')]
        bpy.context.view_layer.update(); br.add(fr)
    print('BRAID',n,'겹침 전/후',br.key(n))   # 땋은 머리가 팔과 몸통을 피하게 함
    sa=s.animation_data.action; bpy.data.objects.remove(s,do_unlink=True); bpy.data.actions.remove(sa)
    sc.frame_start,sc.frame_end=a,b
    bpy.ops.object.select_all(action='DESELECT'); d.select_set(True); bpy.context.view_layer.objects.active=d
    bpy.ops.export_scene.fbx(filepath=os.path.join(out,f'SDWitch@{n}.fbx'),use_selection=True,object_types={'ARMATURE'},add_leaf_bones=False,bake_anim=True,bake_anim_use_all_bones=True,bake_anim_use_nla_strips=False,bake_anim_use_all_actions=False,bake_anim_simplify_factor=0,path_mode='STRIP')
    print('CLIP',n,a,b,'무기-손',gap,sc.render.fps); d.animation_data_clear(); bpy.data.actions.remove(act)
