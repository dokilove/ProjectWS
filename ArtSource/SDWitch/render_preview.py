# blender -b SDWitch.blend -P render_preview.py -- <출력 png 접두어> [뷰 이름...]
import bpy,sys,math
from mathutils import Vector
a=sys.argv[sys.argv.index('--')+1:]; pre=a[0]
V={'front':(0,0),'right':(-90,0),'back':(180,0),'left':(90,0),'q1':(-35,8),'q2':(145,15),'face':(0,0),'low':(-25,-20),'q3':(35,30)}
s=bpy.context.scene; s.render.engine='BLENDER_EEVEE'; s.eevee.taa_render_samples=16; s.view_settings.view_transform='Standard'
w=bpy.data.worlds.new('w'); s.world=w; w.use_nodes=True; w.node_tree.nodes['Background'].inputs[0].default_value=(.68,.70,.78,1)
line=bpy.data.materials.new('Line'); line.use_nodes=True; n=line.node_tree; n.nodes.clear(); e=n.nodes.new('ShaderNodeEmission'); e.inputs[0].default_value=(.03,.018,.015,1); u=n.nodes.new('ShaderNodeOutputMaterial'); n.links.new(e.outputs[0],u.inputs[0]); line.use_backface_culling=True; line.shadow_method='NONE'
for o in [o for o in bpy.data.objects if o.type=='MESH']:
    m=o.data.materials[0]; nt=m.node_tree; tx=next(x for x in nt.nodes if x.type=='TEX_IMAGE'); out=next(x for x in nt.nodes if x.type=='OUTPUT_MATERIAL')
    d=nt.nodes.new('ShaderNodeBsdfDiffuse'); d.inputs[0].default_value=(1,1,1,1); r=nt.nodes.new('ShaderNodeShaderToRGB'); c=nt.nodes.new('ShaderNodeValToRGB'); c.color_ramp.elements[0].position=.30; c.color_ramp.elements[1].position=.36
    c.color_ramp.elements[0].color=(.93,.82,.80,1) if 'Face' in o.name else (.62,.56,.60,1)
    mx=nt.nodes.new('ShaderNodeMixRGB'); mx.blend_type='MULTIPLY'; mx.inputs[0].default_value=1; em=nt.nodes.new('ShaderNodeEmission')
    nt.links.new(d.outputs[0],r.inputs[0]); nt.links.new(r.outputs[0],c.inputs[0]); nt.links.new(tx.outputs[0],mx.inputs[1]); nt.links.new(c.outputs[0],mx.inputs[2]); nt.links.new(mx.outputs[0],em.inputs[0]); nt.links.new(em.outputs[0],out.inputs[0])
    o.data.materials.append(line); k=o.modifiers.new('ol','SOLIDIFY'); k.thickness=-.32; k.offset=-1 ; k.use_flip_normals=True; k.material_offset=1; k.use_rim=False
    if 'Face' in o.name:   # 눈·속눈썹·눈썹·입에는 외곽선을 덧그리지 않음 (라인이 두꺼워 보이는 것을 막음)
        me=o.data; W=o.matrix_world; par=list(range(len(me.vertices)))
        def fd(i):
            while par[i]!=i: par[i]=par[par[i]]; i=par[i]
            return i
        for ed in me.edges: par[fd(ed.vertices[0])]=fd(ed.vertices[1])
        G={}
        for v in me.vertices: G.setdefault(fd(v.index),[]).append(v.index)
        g=o.vertex_groups.new(name='ol')
        for vs in G.values():
            C=[W@me.vertices[i].co for i in vs]; sm=max(c.x for c in C)-min(c.x for c in C)<.15 and min(c.z for c in C)>.97 and max(c.z for c in C)<1.25 and max(c.y for c in C)<-.05
            if not sm: g.add(vs,1,'REPLACE')
        k.vertex_group='ol'
su=bpy.data.lights.new('s','SUN'); su.energy=2.6; su.use_shadow=False; so=bpy.data.objects.new('s',su); s.collection.objects.link(so)
cd=bpy.data.cameras.new('c'); cd.type='ORTHO'; co=bpy.data.objects.new('c',cd); s.collection.objects.link(co); s.camera=co
s.render.resolution_x=620; s.render.resolution_y=1000
for v in (a[1:] or V):
    az,el=V[v]; z=.75; cd.ortho_scale=1.62
    if v=='face': z=1.06; cd.ortho_scale=.92
    d=Vector((math.sin(math.radians(az))*math.cos(math.radians(el)),-math.cos(math.radians(az))*math.cos(math.radians(el)),math.sin(math.radians(el))))
    co.location=Vector((0,0,z))+d*5; co.rotation_euler=d.to_track_quat('Z','Y').to_euler()
    l=(co.rotation_euler.to_matrix()@Vector((-.35,.75,1))); so.rotation_euler=l.to_track_quat('Z','Y').to_euler()
    s.render.filepath=f'{pre}_{v}.png'; bpy.ops.render.render(write_still=True)
import numpy as np
fs=[f'{pre}_{v}.png' for v in (a[1:] or V)]; I=[]
for f in fs: i=bpy.data.images.load(f); I.append(np.array(i.pixels[:],dtype=np.float32).reshape(i.size[1],i.size[0],4))
for k in range(0,len(I),4):
    A=np.concatenate(I[k:k+4],1); o=bpy.data.images.new('m',A.shape[1],A.shape[0]); o.pixels.foreach_set(A.ravel()); o.filepath_raw=f'{pre}_sheet{k//4}.png'; o.file_format='PNG'; o.save()
