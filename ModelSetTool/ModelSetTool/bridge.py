"""Background Blender FBX interchange. Coordinates are converted between Y-up GT and Z-up Blender."""
import bpy, sys, os, json, re
from mathutils import Vector

def xyz(p):
    return (p[0], -p[2], p[1])

def export(path, groups):
    parents = {}
    for g in groups:
        name = 'Shape%d' % g['Shape']
        if name not in parents:
            parents[name] = bpy.data.objects.new(name, None)
            bpy.context.collection.objects.link(parents[name])
        name2 = '%s_%d_%d' % (name, g['Material'], g['Texture'])
        mesh = bpy.data.meshes.new(name2)
        rows = g['Points']
        ii = g['Indices']
        mesh.from_pydata([xyz(p) for p in rows], [], [ii[i:i+3] for i in range(0,len(ii),3)])
        mesh.update()
        ob = bpy.data.objects.new(name2, mesh)
        bpy.context.collection.objects.link(ob)
        ob.parent = parents[name]
        ob['GTM1_slot'] = g['Slot']
        mesh.uv_layers.new(name='UVMap')
        color = mesh.color_attributes.new(name='Color',type='FLOAT_COLOR',domain='CORNER') if g['HasColors'] else None
        # Adding a corner attribute can relocate Blender's UV data.
        uv = mesh.uv_layers['UVMap']
        for loop in mesh.loops:
            p = rows[loop.vertex_index]
            uv.data[loop.index].uv = (p[3], 1-p[4])
            if color: color.data[loop.index].color = p[8:12]
        if any(any(v[5:8]) for v in rows):
            for poly in mesh.polygons: poly.use_smooth=True
            mesh.normals_split_custom_set_from_vertices([xyz(p[5:8]) for p in rows])
            if hasattr(mesh,'use_auto_smooth'): mesh.use_auto_smooth=True
        if any(len(p)>12 for p in rows):
            ob.shape_key_add(name='Basis')
            key = ob.shape_key_add(name='End')
            for i,p in enumerate(rows):
                key.data[i].co = xyz(p[12:15] if len(p)>12 else p)
        mat = bpy.data.materials.new(name2)
        mat.use_nodes = True
        img = os.path.join(os.path.dirname(path),'Textures','%d.%d.png'%(g['Slot'],g['Texture']-1))
        if g['Texture']>0 and os.path.isfile(img):
            nodes = mat.node_tree.nodes
            tex = nodes.new('ShaderNodeTexImage')
            tex.image = bpy.data.images.load(img,check_existing=True)
            shader = nodes.get('Principled BSDF')
            for src,dst in [('Color','Base Color'),('Alpha','Alpha')]:
                mat.node_tree.links.new(tex.outputs[src],shader.inputs[dst])
        mesh.materials.append(mat)
    bpy.ops.export_scene.fbx(filepath=path, use_mesh_modifiers=False, bake_anim=False, add_leaf_bones=False,
                             path_mode='COPY' if embed else 'RELATIVE', embed_textures=embed, colors_type='LINEAR', use_custom_props=True)

def read(path):
    bpy.ops.import_scene.fbx(filepath=path, use_custom_normals=True, colors_type='LINEAR',use_anim=False)
    groups = []
    images = {}
    sources = {}
    def material_info(mat):
        if not mat: return None, [1,1,1,1]
        shader = next((n for n in mat.node_tree.nodes if n.type=='BSDF_PRINCIPLED'),None) if mat.use_nodes else None
        if not shader: return None,list(mat.diffuse_color)
        base = shader.inputs['Base Color']
        diffuse = list(base.default_value)
        diffuse[3] = shader.inputs['Alpha'].default_value
        todo = [link.from_node for link in base.links]
        seen = set()
        while todo:
            node=todo.pop()
            if node in seen: continue
            seen.add(node)
            if node.type=='TEX_IMAGE' and node.image:
                img=node.image
                if img not in images:
                    if not img.has_data and not img.packed_file:
                        img.reload()
                    if img.size[0]==0:
                        raise ValueError('Missing linked texture '+img.filepath)
                    filename='image%d_%d.png'%(task,len(images))
                    dst=os.path.join(os.path.dirname(job),filename)
                    if img.file_format=='PNG' and img.packed_file:
                        with open(dst,'wb') as f: f.write(img.packed_file.data)
                    elif img.file_format=='PNG' and os.path.isfile(bpy.path.abspath(img.filepath)):
                        import shutil
                        shutil.copyfile(bpy.path.abspath(img.filepath),dst)
                    else:
                        img.filepath_raw=dst
                        img.file_format='PNG'
                        img.save()
                    images[img] = filename
                    sources[filename] = re.fullmatch(r'(\d+)\.(\d+)\.png',os.path.basename(img.filepath),re.I)
                return images[img],[1,1,1,diffuse[3]]
            todo.extend(link.from_node for socket in node.inputs for link in socket.links)
        return None,diffuse
    objects = [o for o in bpy.context.scene.objects if o.type=='MESH']
    def ident(o):
        return re.fullmatch(r'(?i)shape(\d+)(?:_(\d+)_(\d+))?(?:\.\d+)?',o.name)
    next_id = max([int(ident(o)[1]) for o in objects if ident(o)]+[-1])+1
    for ob in objects:
        match = ident(ob)
        if match:
            shape,mat,tex = int(match[1]),int(match[2] or 1),int(match[3] or 0)
        else:
            shape,mat,tex = next_id,1,0
            next_id += 1
        mesh = ob.data
        mesh.calc_loop_triangles()
        if hasattr(mesh,'calc_normals_split'): mesh.calc_normals_split()
        uv = mesh.uv_layers.active
        colors = mesh.color_attributes.active_color
        keys = mesh.shape_keys.key_blocks if mesh.shape_keys else []
        if len(keys)>2: raise ValueError(ob.name+' needs Basis and one End key per shape')
        world = ob.matrix_world
        normal = world.to_3x3().inverted_safe().transposed()
        def gt(v): return [v.x,v.z,-v.y]
        batches={}
        for tri in mesh.loop_triangles:
            mi=mesh.polygons[tri.polygon_index].material_index
            pts,ii,lookup=batches.setdefault(mi,([],[],{}))
            for i in (reversed(tri.loops) if world.is_negative else tri.loops):
                loop=mesh.loops[i]
                j=loop.vertex_index
                p=gt(world @ (keys[0].data[j].co if keys else mesh.vertices[j].co))
                p+= [uv.data[i].uv.x,1-uv.data[i].uv.y] if uv else [0,0]
                p+=gt((normal @ loop.normal).normalized())
                p+=list(colors.data[i if colors.domain=='CORNER' else j].color) if colors else [1]*4
                if len(keys)>1: p+=gt(world @ keys[1].data[j].co)
                key=tuple(p)
                if key not in lookup:
                    lookup[key]=len(pts)
                    pts.append(p)
                ii.append(lookup[key])
        for mi,(pts,ii,_) in batches.items():
            material=ob.material_slots[mi].material if mi<len(ob.material_slots) else None
            image,diffuse=material_info(material) if extract else (None,None)
            # Blender drops custom properties by default on re-export. Recover
            # the slot from the original image name when that happens.
            slot = ob.get('GTM1_slot')
            source = sources.get(image)
            named = bool(match and match[2] and mi==0)
            if slot is None and source: slot=int(source[1])
            selector = tex if named or not extract else (int(source[2])+1 if source else 0)
            groups.append(dict(Shape=shape,Material=mat,Texture=selector,Points=pts,Indices=ii,Slot=int(slot or 0),
                               HasColors=colors is not None,Image=image,Diffuse=diffuse,
                               Named=named,MaterialName=material.name if extract and material else ''))
    return groups

job=sys.argv[sys.argv.index('--')+1]
extract='--images' in sys.argv
embed='--embed' in sys.argv
with open(job,encoding='utf8') as f: tasks=json.load(f)
for task,(path,groups) in enumerate(tasks.items()):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    if groups is None: tasks[path]=read(path)
    else: export(path,groups)
with open(job+'.out','w',encoding='utf8') as f: json.dump(tasks,f,allow_nan=False)
