"""
Reusable Blender (bpy) helper utilities for Unity Blender MCP.
Compatible with Blender 3.6 LTS and Blender 4.x (4.0 - 4.4+).
All functions must be executed on Blender's main thread.
"""

from __future__ import annotations

import json
import math
import os
import shutil
import traceback
from typing import Any, Dict, List, Optional, Tuple


def _require_bpy():
    import bpy  # type: ignore
    return bpy


def get_blender_version_tuple() -> Tuple[int, int, int]:
    bpy = _require_bpy()
    return tuple(bpy.app.version)


def is_blender_4() -> bool:
    return get_blender_version_tuple()[0] >= 4


def ensure_object_mode() -> None:
    """Safely switch Blender back to OBJECT mode if currently in EDIT/POSE/SCULPT mode."""
    bpy = _require_bpy()
    try:
        active = bpy.context.view_layer.objects.active
        if active is not None and active.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
    except Exception:
        pass


def _ensure_selectable(obj) -> None:
    """Ensure an object is visible in the viewport and selectable before ops."""
    try:
        obj.hide_viewport = False
    except Exception:
        pass
    try:
        obj.hide_set(False)
    except Exception:
        pass
    try:
        obj.hide_select = False
    except Exception:
        pass


def recalculate_outward_normals(obj) -> None:
    """Recalculate consistent outward-facing normals on a mesh object (fixes negative-scale flips)."""
    import bmesh  # type: ignore

    if obj is None or obj.type != "MESH" or not obj.data or len(obj.data.polygons) == 0:
        return
    bm = bmesh.new()
    try:
        bm.from_mesh(obj.data)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        bm.to_mesh(obj.data)
        obj.data.update()
    finally:
        bm.free()


def clear_scene(keep_camera_and_light: bool = False) -> Dict[str, Any]:
    """Reset the active Blender scene cleanly without leaving orphan datablocks."""
    bpy = _require_bpy()

    bpy.ops.wm.read_factory_settings(use_empty=not keep_camera_and_light)
    if keep_camera_and_light:
        for obj in list(bpy.data.objects):
            if obj.type not in ("CAMERA", "LIGHT"):
                bpy.data.objects.remove(obj, do_unlink=True)
    else:
        scene = bpy.context.scene
        scene.unit_settings.system = "METRIC"
        scene.unit_settings.scale_length = 1.0

    # Ensure metric meters so 1 Blender unit == 1 Unity meter
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0
    scene.render.fps = 30

    return {
        "cleared": True,
        "keep_camera_and_light": keep_camera_and_light,
        "object_count": len(bpy.data.objects),
    }


def _vec_to_list(vec) -> List[float]:
    return [round(float(v), 5) for v in vec]


def get_scene_info() -> Dict[str, Any]:
    """Return structured telemetry of the current Blender scene."""
    bpy = _require_bpy()
    from mathutils import Vector  # type: ignore

    objects_info = []
    min_pt = [float("inf"), float("inf"), float("inf")]
    max_pt = [float("-inf"), float("-inf"), float("-inf")]
    has_bounds = False

    for obj in bpy.data.objects:
        entry: Dict[str, Any] = {
            "name": obj.name,
            "type": obj.type,
            "parent": obj.parent.name if obj.parent else None,
            "location": _vec_to_list(obj.location),
            "rotation_deg": [round(math.degrees(a), 3) for a in obj.rotation_euler],
            "scale": _vec_to_list(obj.scale),
            "dimensions": _vec_to_list(obj.dimensions),
            "materials": [m.name for m in obj.data.materials if m] if hasattr(obj.data, "materials") and obj.data else [],
            "modifiers": [{"name": mod.name, "type": mod.type} for mod in obj.modifiers],
        }
        if obj.type == "MESH" and obj.data:
            mesh = obj.data
            entry["vertices"] = len(mesh.vertices)
            entry["polygons"] = len(mesh.polygons)
            entry["uv_layers"] = [uv.name for uv in mesh.uv_layers]
            for corner in obj.bound_box:
                world_corner = obj.matrix_world @ Vector(corner)
                has_bounds = True
                for i in range(3):
                    min_pt[i] = min(min_pt[i], float(world_corner[i]))
                    max_pt[i] = max(max_pt[i], float(world_corner[i]))
        elif obj.type == "ARMATURE" and obj.data:
            entry["bone_count"] = len(obj.data.bones)
            entry["bones"] = [b.name for b in obj.data.bones[:64]]

        objects_info.append(entry)

    actions_info = []
    for act in bpy.data.actions:
        f_start, f_end = act.frame_range
        actions_info.append({
            "name": act.name,
            "frame_start": round(float(f_start), 2),
            "frame_end": round(float(f_end), 2),
            "duration_sec": round(max(0.0, float(f_end - f_start)) / max(1, bpy.context.scene.render.fps), 3),
        })

    materials_info = []
    for mat in bpy.data.materials:
        materials_info.append(extract_material_metadata(mat))

    bounds = None
    if has_bounds:
        bounds = {
            "min": [round(v, 4) for v in min_pt],
            "max": [round(v, 4) for v in max_pt],
            "size": [round(max_pt[i] - min_pt[i], 4) for i in range(3)],
        }

    return {
        "blender_version": ".".join(str(x) for x in bpy.app.version),
        "fps": bpy.context.scene.render.fps,
        "object_count": len(objects_info),
        "objects": objects_info,
        "materials": materials_info,
        "actions": actions_info,
        "bounds_meters": bounds,
    }


def _find_principled_bsdf(mat):
    if mat is None or not mat.use_nodes or not mat.node_tree:
        return None
    for node in mat.node_tree.nodes:
        if node.type == "BSDF_PRINCIPLED":
            return node
    return None


def _get_input_socket(node, *candidate_names):
    for name in candidate_names:
        sock = node.inputs.get(name)
        if sock is not None:
            return sock
    return None


def _trace_linked_image_node(socket, visited=None):
    """Walk upstream through simple converter/normal-map nodes to find an Image Texture node."""
    if socket is None or not socket.is_linked:
        return None
    if visited is None:
        visited = set()
    link = socket.links[0]
    from_node = link.from_node
    if from_node in visited:
        return None
    visited.add(from_node)
    if from_node.type == "TEX_IMAGE" and getattr(from_node, "image", None) is not None:
        return from_node.image
    # Traverse common passthrough nodes (NormalMap, Bump, HueSat, ColorRamp, Mix, SeparateColor)
    for inp in from_node.inputs:
        if inp.is_linked:
            img = _trace_linked_image_node(inp, visited)
            if img is not None:
                return img
    return None


def extract_material_metadata(mat) -> Dict[str, Any]:
    """Extract PBR scalar values, alpha mode, and linked texture names for Unity mapping.

    Note on Blender 4.2+ (EEVEE Next):
    Blender 4.2+ deprecated Material.blend_method and defaults every newly created
    opaque material to blend_method='HASHED' / surface_render_method='DITHERED'.
    We therefore only classify a material as Transparent when it actually uses
    transparency (alpha < 1, linked Alpha socket, Transmission > 0, or explicit
    ubm_render_mode='Transparent').
    """
    meta: Dict[str, Any] = {
        "name": mat.name,
        "base_color": [1.0, 1.0, 1.0, 1.0],
        "metallic": 0.0,
        "roughness": 0.5,
        "smoothness": 0.5,
        "emission_color": [0.0, 0.0, 0.0],
        "emission_strength": 0.0,
        "alpha": 1.0,
        "render_mode": "Opaque",
        "alpha_cutoff": 0.5,
        "double_sided": bool(mat.get("ubm_double_sided", False)) if hasattr(mat, "get") else False,
        "textures": {},
        "has_procedural_nodes": False,
        "procedural_slots": [],
    }

    bsdf = _find_principled_bsdf(mat)
    if bsdf is None:
        if hasattr(mat, "diffuse_color"):
            c = mat.diffuse_color
            meta["base_color"] = [round(float(c[0]), 4), round(float(c[1]), 4), round(float(c[2]), 4), round(float(c[3]) if len(c) > 3 else 1.0, 4)]
        return meta

    base_sock = _get_input_socket(bsdf, "Base Color")
    if base_sock is not None:
        c = base_sock.default_value
        img = _trace_linked_image_node(base_sock)
        if img:
            meta["textures"]["albedo"] = img.name
            # In Blender, a linked Base Color image overrides default_value; keep white tint
            # so Unity URP/Standard does not double-darken _BaseMap by multiplying _BaseColor.
            meta["base_color"] = [1.0, 1.0, 1.0, 1.0]
        else:
            meta["base_color"] = [round(float(c[0]), 4), round(float(c[1]), 4), round(float(c[2]), 4), round(float(c[3]), 4)]
            if base_sock.is_linked:
                meta["has_procedural_nodes"] = True
                meta["procedural_slots"].append("albedo")

    met_sock = _get_input_socket(bsdf, "Metallic")
    if met_sock is not None:
        meta["metallic"] = round(float(met_sock.default_value), 4)
        img = _trace_linked_image_node(met_sock)
        if img:
            meta["textures"]["metallic"] = img.name
        elif met_sock.is_linked:
            meta["has_procedural_nodes"] = True
            meta["procedural_slots"].append("metallic")

    rough_sock = _get_input_socket(bsdf, "Roughness")
    if rough_sock is not None:
        r = float(rough_sock.default_value)
        meta["roughness"] = round(r, 4)
        meta["smoothness"] = round(max(0.0, min(1.0, 1.0 - r)), 4)
        img = _trace_linked_image_node(rough_sock)
        if img:
            meta["textures"]["roughness"] = img.name
        elif rough_sock.is_linked:
            meta["has_procedural_nodes"] = True
            meta["procedural_slots"].append("roughness")

    norm_sock = _get_input_socket(bsdf, "Normal")
    if norm_sock is not None:
        img = _trace_linked_image_node(norm_sock)
        if img:
            meta["textures"]["normal"] = img.name
        elif norm_sock.is_linked:
            meta["has_procedural_nodes"] = True
            meta["procedural_slots"].append("normal")

    em_color_sock = _get_input_socket(bsdf, "Emission Color", "Emission")
    em_str_sock = _get_input_socket(bsdf, "Emission Strength")
    if em_color_sock is not None:
        ec = em_color_sock.default_value
        meta["emission_color"] = [round(float(ec[0]), 4), round(float(ec[1]), 4), round(float(ec[2]), 4)]
        img = _trace_linked_image_node(em_color_sock)
        if img:
            meta["textures"]["emission"] = img.name
        elif em_color_sock.is_linked:
            meta["has_procedural_nodes"] = True
            meta["procedural_slots"].append("emission")
    if em_str_sock is not None:
        meta["emission_strength"] = round(float(em_str_sock.default_value), 4)

    alpha_linked = False
    alpha_sock = _get_input_socket(bsdf, "Alpha")
    if alpha_sock is not None:
        meta["alpha"] = round(float(alpha_sock.default_value), 4)
        meta["base_color"][3] = meta["alpha"]
        alpha_linked = bool(alpha_sock.is_linked)

    transmission_val = 0.0
    trans_sock = _get_input_socket(bsdf, "Transmission Weight", "Transmission")
    if trans_sock is not None:
        transmission_val = float(trans_sock.default_value)

    explicit_mode = mat.get("ubm_render_mode") if hasattr(mat, "get") else None
    if isinstance(explicit_mode, str) and explicit_mode.lower() in ("opaque", "cutout", "transparent"):
        meta["render_mode"] = explicit_mode.capitalize()
        if meta["render_mode"] == "Cutout":
            meta["alpha_cutoff"] = round(float(getattr(mat, "alpha_threshold", 0.5)), 4)
    else:
        blend_method = getattr(mat, "blend_method", "OPAQUE")
        surface_render_method = getattr(mat, "surface_render_method", None)
        has_actual_transparency = (meta["alpha"] < 0.999) or alpha_linked or (transmission_val > 0.05)

        if blend_method == "CLIP" and has_actual_transparency:
            meta["render_mode"] = "Cutout"
            meta["alpha_cutoff"] = round(float(getattr(mat, "alpha_threshold", 0.5)), 4)
        elif has_actual_transparency or blend_method == "BLEND" or surface_render_method == "BLENDED":
            # In Blender 4.2+, surface_render_method='BLENDED' indicates true alpha blending,
            # while default 'DITHERED' / legacy 'HASHED' is used for standard opaque materials.
            if has_actual_transparency or surface_render_method == "BLENDED" or (surface_render_method is None and blend_method == "BLEND"):
                meta["render_mode"] = "Transparent"
            else:
                meta["render_mode"] = "Opaque"
        else:
            meta["render_mode"] = "Opaque"

    return meta


def create_primitive(
    primitive_type: str = "cube",
    name: Optional[str] = None,
    location: Optional[List[float]] = None,
    rotation_deg: Optional[List[float]] = None,
    scale: Optional[List[float]] = None,
    size: float = 1.0,
    segments: int = 32,
    smooth_shading: bool = True,
    auto_uv: bool = True,
    modifiers: Optional[List[Dict[str, Any]]] = None,
) -> Dict[str, Any]:
    """Create a mesh primitive with optional transforms, modifiers, shading, and UV unwrap."""
    bpy = _require_bpy()
    ensure_object_mode()

    loc = tuple(location or [0.0, 0.0, 0.0])
    rot = tuple(math.radians(a) for a in (rotation_deg or [0.0, 0.0, 0.0]))
    ptype = primitive_type.lower().strip()

    if ptype == "cube":
        bpy.ops.mesh.primitive_cube_add(size=size, location=loc, rotation=rot)
    elif ptype in ("sphere", "uv_sphere"):
        bpy.ops.mesh.primitive_uv_sphere_add(segments=segments, ring_count=max(8, segments // 2), radius=size * 0.5, location=loc, rotation=rot)
    elif ptype == "ico_sphere":
        bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=3, radius=size * 0.5, location=loc, rotation=rot)
    elif ptype == "cylinder":
        bpy.ops.mesh.primitive_cylinder_add(vertices=segments, radius=size * 0.5, depth=size, location=loc, rotation=rot)
    elif ptype == "cone":
        bpy.ops.mesh.primitive_cone_add(vertices=segments, radius1=size * 0.5, depth=size, location=loc, rotation=rot)
    elif ptype == "torus":
        bpy.ops.mesh.primitive_torus_add(major_segments=segments, minor_segments=max(12, segments // 2), major_radius=size * 0.5, minor_radius=size * 0.15, location=loc, rotation=rot)
    elif ptype == "plane":
        bpy.ops.mesh.primitive_plane_add(size=size, location=loc, rotation=rot)
    elif ptype == "monkey":
        bpy.ops.mesh.primitive_monkey_add(size=size, location=loc, rotation=rot)
    else:
        raise ValueError(f"Unsupported primitive_type: {primitive_type}")

    obj = bpy.context.active_object
    if name:
        obj.name = name
        if obj.data:
            obj.data.name = f"{name}_Mesh"

    if scale:
        obj.scale = tuple(scale)

    if modifiers:
        for mod_spec in modifiers:
            mtype = str(mod_spec.get("type", "")).upper()
            mname = str(mod_spec.get("name", mtype.title()))
            mod = obj.modifiers.new(name=mname, type=mtype)
            for k, v in mod_spec.items():
                if k in ("type", "name", "apply"):
                    continue
                if hasattr(mod, k):
                    setattr(mod, k, v)
            if mod_spec.get("apply", False):
                bpy.context.view_layer.objects.active = obj
                bpy.ops.object.modifier_apply(modifier=mod.name)

    if smooth_shading and obj.type == "MESH":
        set_smooth_shading(obj, True)

    if auto_uv and obj.type == "MESH":
        ensure_uv_map(obj)

    return {
        "name": obj.name,
        "type": obj.type,
        "vertices": len(obj.data.vertices),
        "polygons": len(obj.data.polygons),
        "location": _vec_to_list(obj.location),
        "dimensions": _vec_to_list(obj.dimensions),
    }


def set_smooth_shading(obj, smooth: bool = True) -> None:
    bpy = _require_bpy()
    if obj.type != "MESH" or not obj.data:
        return
    for poly in obj.data.polygons:
        poly.use_smooth = smooth


def ensure_uv_map(obj, angle_limit_deg: float = 66.0, island_margin: float = 0.02) -> bool:
    """Ensure a mesh object has a valid UV map using Smart UV Project if none exists."""
    bpy = _require_bpy()
    if obj.type != "MESH" or not obj.data or len(obj.data.polygons) == 0:
        return False
    if len(obj.data.uv_layers) > 0:
        return True

    ensure_object_mode()
    _ensure_selectable(obj)
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    try:
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(angle_limit_deg), island_margin=island_margin)
    finally:
        ensure_object_mode()
    return True


def create_pbr_material(
    name: str,
    base_color: Optional[List[float]] = None,
    metallic: float = 0.0,
    roughness: float = 0.5,
    emission_color: Optional[List[float]] = None,
    emission_strength: float = 0.0,
    alpha: float = 1.0,
    render_mode: str = "Opaque",
    double_sided: bool = False,
    textures: Optional[Dict[str, str]] = None,
    assign_to: Optional[List[str]] = None,
) -> Dict[str, Any]:
    """Create or update a Principled BSDF PBR material and optionally assign it to objects."""
    bpy = _require_bpy()

    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name=name)
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    nodes.clear()

    out_node = nodes.new(type="ShaderNodeOutputMaterial")
    out_node.location = (400, 0)

    bsdf = nodes.new(type="ShaderNodeBsdfPrincipled")
    bsdf.location = (0, 0)
    links.new(bsdf.outputs["BSDF"], out_node.inputs["Surface"])

    if base_color is not None:
        bc = list(base_color)
        if len(bc) == 3:
            bc.append(alpha)
        _get_input_socket(bsdf, "Base Color").default_value = tuple(bc[:4])

    _get_input_socket(bsdf, "Metallic").default_value = float(metallic)
    _get_input_socket(bsdf, "Roughness").default_value = float(roughness)

    em_c = _get_input_socket(bsdf, "Emission Color", "Emission")
    if emission_color is not None and em_c is not None:
        ec = list(emission_color)
        if len(ec) == 3:
            ec.append(1.0)
        em_c.default_value = tuple(ec[:4])
    em_s = _get_input_socket(bsdf, "Emission Strength")
    if em_s is not None:
        em_s.default_value = float(emission_strength)

    alpha_sock = _get_input_socket(bsdf, "Alpha")
    if alpha_sock is not None:
        alpha_sock.default_value = float(alpha)

    rm = render_mode.lower()
    mat["ubm_render_mode"] = "Cutout" if rm == "cutout" else ("Transparent" if rm == "transparent" else "Opaque")
    mat["ubm_double_sided"] = bool(double_sided)

    if hasattr(mat, "surface_render_method"):
        mat.surface_render_method = "BLENDED" if rm == "transparent" else "DITHERED"
    elif hasattr(mat, "blend_method"):
        if rm == "cutout":
            mat.blend_method = "CLIP"
        elif rm == "transparent":
            mat.blend_method = "BLEND"
        else:
            mat.blend_method = "OPAQUE"

    mat.use_backface_culling = not double_sided

    # Load and connect optional external image textures
    if textures:
        y_offset = 250
        for slot, img_path in textures.items():
            if not img_path or not os.path.exists(img_path):
                continue
            img = bpy.data.images.load(img_path, check_existing=True)
            tex_node = nodes.new(type="ShaderNodeTexImage")
            tex_node.image = img
            tex_node.location = (-450, y_offset)
            y_offset -= 280

            slot_l = slot.lower()
            if slot_l in ("albedo", "base_color", "diffuse"):
                img.colorspace_settings.name = "sRGB"
                links.new(tex_node.outputs["Color"], _get_input_socket(bsdf, "Base Color"))
            elif slot_l == "metallic":
                img.colorspace_settings.name = "Non-Color"
                links.new(tex_node.outputs["Color"], _get_input_socket(bsdf, "Metallic"))
            elif slot_l == "roughness":
                img.colorspace_settings.name = "Non-Color"
                links.new(tex_node.outputs["Color"], _get_input_socket(bsdf, "Roughness"))
            elif slot_l == "normal":
                img.colorspace_settings.name = "Non-Color"
                norm_map = nodes.new(type="ShaderNodeNormalMap")
                norm_map.location = (-200, y_offset + 280)
                links.new(tex_node.outputs["Color"], norm_map.inputs["Color"])
                links.new(norm_map.outputs["Normal"], _get_input_socket(bsdf, "Normal"))
            elif slot_l == "emission":
                img.colorspace_settings.name = "sRGB"
                if em_c is not None:
                    links.new(tex_node.outputs["Color"], em_c)

    assigned = []
    if assign_to:
        for obj_name in assign_to:
            obj = bpy.data.objects.get(obj_name)
            if obj and hasattr(obj.data, "materials"):
                if len(obj.data.materials) == 0:
                    obj.data.materials.append(mat)
                else:
                    obj.data.materials[0] = mat
                assigned.append(obj.name)

    result = extract_material_metadata(mat)
    result["assigned_to"] = assigned
    return result


def bake_pbr_textures(
    object_name: str,
    output_dir: str,
    resolution: int = 1024,
    maps: Optional[List[str]] = None,
    margin: int = 8,
) -> Dict[str, str]:
    """
    Bake procedural or node-based PBR maps (albedo, metallic, roughness, normal, emission, ao)
    to PNG files using Cycles CPU in headless mode.

    Note: While baking albedo (DIFFUSE color pass), Principled BSDF Metallic is temporarily
    zeroed out so metallic shaders bake their true Base Color instead of pure black.
    """
    bpy = _require_bpy()
    ensure_object_mode()
    obj = bpy.data.objects.get(object_name)
    if obj is None or obj.type != "MESH":
        raise ValueError(f"Mesh object not found: {object_name}")

    _ensure_selectable(obj)
    ensure_uv_map(obj)
    os.makedirs(output_dir, exist_ok=True)
    maps = maps or ["albedo", "roughness", "normal"]

    scene = bpy.context.scene
    prev_engine = scene.render.engine
    prev_samples = getattr(scene.cycles, "samples", 16)

    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 16
    scene.render.bake.margin = margin

    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj

    baked_files: Dict[str, str] = {}
    safe_name = "".join(c if c.isalnum() or c in ("_", "-") else "_" for c in object_name)

    try:
        for map_type in maps:
            mt = map_type.lower()
            is_color = mt in ("albedo", "emission")
            img_name = f"{safe_name}_{mt}"
            img = bpy.data.images.new(img_name, width=resolution, height=resolution, alpha=False)
            img.colorspace_settings.name = "sRGB" if is_color else "Non-Color"

            # Add an active bake target image node to every material on the object
            temp_nodes = []
            saved_metallic = []
            saved_surface_links = []
            for mat in obj.data.materials:
                if not mat or not mat.use_nodes:
                    continue
                nodes = mat.node_tree.nodes
                links = mat.node_tree.links
                bake_node = nodes.new("ShaderNodeTexImage")
                bake_node.image = img
                nodes.active = bake_node
                temp_nodes.append((nodes, bake_node))

                bsdf = _find_principled_bsdf(mat)
                if mt == "albedo" and bsdf is not None:
                    met_sock = _get_input_socket(bsdf, "Metallic")
                    if met_sock is not None:
                        old_links = [(l.from_socket, l.to_socket) for l in list(met_sock.links)]
                        saved_metallic.append((links, met_sock, float(met_sock.default_value), old_links))
                        for l in list(met_sock.links):
                            links.remove(l)
                        met_sock.default_value = 0.0
                elif mt == "metallic" and bsdf is not None:
                    met_sock = _get_input_socket(bsdf, "Metallic")
                    out_node = next((n for n in nodes if n.type == "OUTPUT_MATERIAL"), None)
                    if met_sock is not None and out_node is not None:
                        surf_sock = out_node.inputs.get("Surface")
                        old_surf = [(l.from_socket, l.to_socket) for l in list(surf_sock.links)] if surf_sock else []
                        em_node = nodes.new("ShaderNodeEmission")
                        if met_sock.is_linked:
                            links.new(met_sock.links[0].from_socket, em_node.inputs["Color"])
                        else:
                            v = float(met_sock.default_value)
                            em_node.inputs["Color"].default_value = (v, v, v, 1.0)
                        if surf_sock:
                            for l in list(surf_sock.links):
                                links.remove(l)
                            links.new(em_node.outputs["Emission"], surf_sock)
                        saved_surface_links.append((nodes, links, em_node, surf_sock, old_surf))

            if not temp_nodes:
                bpy.data.images.remove(img)
                continue

            try:
                if mt == "albedo":
                    scene.render.bake.use_pass_direct = False
                    scene.render.bake.use_pass_indirect = False
                    scene.render.bake.use_pass_color = True
                    bpy.ops.object.bake(type="DIFFUSE")
                elif mt == "metallic":
                    bpy.ops.object.bake(type="EMIT")
                elif mt == "roughness":
                    bpy.ops.object.bake(type="ROUGHNESS")
                elif mt == "normal":
                    bpy.ops.object.bake(type="NORMAL")
                elif mt == "emission":
                    bpy.ops.object.bake(type="EMIT")
                elif mt == "ao":
                    bpy.ops.object.bake(type="AO")
                else:
                    bpy.data.images.remove(img)
                    continue

                out_path = os.path.join(output_dir, f"{safe_name}_{mt}.png")
                img.filepath_raw = out_path
                img.file_format = "PNG"
                img.save()
                baked_files[mt] = out_path
            finally:
                for links_ref, msock, old_val, old_links in saved_metallic:
                    msock.default_value = old_val
                    for f_sock, t_sock in old_links:
                        links_ref.new(f_sock, t_sock)
                for nodes_ref, links_ref, em_node, surf_sock, old_surf in saved_surface_links:
                    if surf_sock:
                        for l in list(surf_sock.links):
                            links_ref.remove(l)
                        for f_sock, t_sock in old_surf:
                            links_ref.new(f_sock, t_sock)
                    nodes_ref.remove(em_node)
                for nodes_ref, bn in temp_nodes:
                    nodes_ref.remove(bn)
    finally:
        scene.render.engine = prev_engine
        if hasattr(scene, "cycles"):
            scene.cycles.samples = prev_samples

    return baked_files


def create_animation_action(
    object_name: str,
    action_name: str,
    keyframes: List[Dict[str, Any]],
    fps: int = 30,
) -> Dict[str, Any]:
    """
    Create a named Animation Action with object-level or pose-bone keyframes.
    Each keyframe entry:
      {
        "frame": 1,
        "bone": optional bone name (for Armature pose bones),
        "location": [x, y, z],
        "rotation_deg": [x, y, z],
        "scale": [x, y, z]
      }
    """
    bpy = _require_bpy()
    obj = bpy.data.objects.get(object_name)
    if obj is None:
        raise ValueError(f"Object not found: {object_name}")

    bpy.context.scene.render.fps = fps
    if obj.animation_data is None:
        obj.animation_data_create()

    action = bpy.data.actions.get(action_name) or bpy.data.actions.new(name=action_name)
    action.use_fake_user = True
    obj.animation_data.action = action
    # Blender 4.4+ Slotted Actions compatibility: bind an OBJECT slot if available
    if hasattr(action, "slots") and hasattr(obj.animation_data, "action_slot"):
        try:
            if len(action.slots) == 0:
                slot = action.slots.new(id_type="OBJECT", name=obj.name)
            else:
                slot = action.slots[0]
            obj.animation_data.action_slot = slot
        except Exception:
            pass

    # Ensure NLA strip doesn't interfere while keying
    for kf in keyframes:
        frame = float(kf["frame"])
        bone_name = kf.get("bone")
        target = obj.pose.bones.get(bone_name) if (bone_name and obj.type == "ARMATURE") else obj
        if target is None:
            raise ValueError(f"Pose bone '{bone_name}' not found on armature '{object_name}'")

        if "location" in kf and kf["location"] is not None:
            target.location = tuple(kf["location"])
            target.keyframe_insert(data_path="location", frame=frame)

        if "rotation_deg" in kf and kf["rotation_deg"] is not None:
            if hasattr(target, "rotation_mode"):
                target.rotation_mode = "XYZ"
            target.rotation_euler = tuple(math.radians(a) for a in kf["rotation_deg"])
            target.keyframe_insert(data_path="rotation_euler", frame=frame)

        if "scale" in kf and kf["scale"] is not None:
            target.scale = tuple(kf["scale"])
            target.keyframe_insert(data_path="scale", frame=frame)

    f_start, f_end = action.frame_range
    return {
        "object": obj.name,
        "action": action.name,
        "frame_start": round(float(f_start), 2),
        "frame_end": round(float(f_end), 2),
        "keyframe_count": len(keyframes),
    }


def render_preview(
    output_path: str,
    width: int = 768,
    height: int = 768,
    samples: int = 24,
    camera_distance_factor: float = 2.4,
    elevation_deg: float = 25.0,
    azimuth_deg: float = 40.0,
) -> Dict[str, Any]:
    """
    Render a headless preview PNG using Cycles CPU (guaranteed to work in --background
    without an X11/OpenGL display). Automatically frames all mesh objects.
    """
    bpy = _require_bpy()
    from mathutils import Vector  # type: ignore

    ensure_object_mode()
    os.makedirs(os.path.dirname(os.path.abspath(output_path)), exist_ok=True)
    scene = bpy.context.scene

    # Compute scene bounds from visible renderable meshes with geometry
    meshes = [
        o for o in bpy.data.objects
        if o.type == "MESH" and not o.hide_render and o.data is not None and len(o.data.vertices) > 0
    ]
    if not meshes:
        raise ValueError("EMPTY_SCENE: No mesh objects in Blender scene to render. Ask AI to create a model first.")

    min_v = Vector((float("inf"), float("inf"), float("inf")))
    max_v = Vector((float("-inf"), float("-inf"), float("-inf")))
    for o in meshes:
        for corner in o.bound_box:
            wc = o.matrix_world @ Vector(corner)
            min_v.x = min(min_v.x, wc.x)
            min_v.y = min(min_v.y, wc.y)
            min_v.z = min(min_v.z, wc.z)
            max_v.x = max(max_v.x, wc.x)
            max_v.y = max(max_v.y, wc.y)
            max_v.z = max(max_v.z, wc.z)

    center = (min_v + max_v) * 0.5
    radius = max(0.25, (max_v - min_v).length * 0.5)
    dist = radius * camera_distance_factor

    el = math.radians(elevation_deg)
    az = math.radians(azimuth_deg)
    cam_pos = center + Vector((
        dist * math.cos(el) * math.sin(az),
        -dist * math.cos(el) * math.cos(az),
        dist * math.sin(el),
    ))

    # Create temporary preview camera and 3-point lighting
    temp_objs = []
    cam_data = bpy.data.cameras.new("_UBM_PreviewCam")
    cam_data.lens = 50
    cam_data.clip_start = max(0.005, dist * 0.01)
    cam_data.clip_end = max(1000.0, dist * 20.0)
    cam_obj = bpy.data.objects.new("_UBM_PreviewCam", cam_data)
    scene.collection.objects.link(cam_obj)
    cam_obj.location = cam_pos
    direction = center - cam_pos
    cam_obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    temp_objs.append(cam_obj)

    key_data = bpy.data.lights.new("_UBM_KeyLight", type="SUN")
    key_data.energy = 3.5
    key_obj = bpy.data.objects.new("_UBM_KeyLight", key_data)
    scene.collection.objects.link(key_obj)
    key_obj.rotation_euler = (math.radians(50), 0.0, math.radians(35))
    temp_objs.append(key_obj)

    fill_data = bpy.data.lights.new("_UBM_FillLight", type="SUN")
    fill_data.energy = 1.2
    fill_obj = bpy.data.objects.new("_UBM_FillLight", fill_data)
    scene.collection.objects.link(fill_obj)
    fill_obj.rotation_euler = (math.radians(60), 0.0, math.radians(-135))
    temp_objs.append(fill_obj)

    prev_cam = scene.camera
    prev_engine = scene.render.engine
    prev_res_x = scene.render.resolution_x
    prev_res_y = scene.render.resolution_y
    prev_fp = scene.render.filepath

    try:
        scene.camera = cam_obj
        scene.render.engine = "CYCLES"
        scene.cycles.device = "CPU"
        scene.cycles.samples = samples
        scene.render.resolution_x = width
        scene.render.resolution_y = height
        scene.render.resolution_percentage = 100
        scene.render.image_settings.file_format = "PNG"
        scene.render.film_transparent = False
        if scene.world is None:
            scene.world = bpy.data.worlds.new("_UBM_World")
        scene.world.use_nodes = True
        if scene.world.node_tree is not None:
            bg = scene.world.node_tree.nodes.get("Background")
            if bg is not None and len(bg.inputs) >= 2:
                bg.inputs[0].default_value = (0.14, 0.16, 0.20, 1.0)
                bg.inputs[1].default_value = 0.7

        scene.render.filepath = os.path.abspath(output_path)
        bpy.ops.render.render(write_still=True)
    finally:
        scene.camera = prev_cam
        scene.render.engine = prev_engine
        scene.render.resolution_x = prev_res_x
        scene.render.resolution_y = prev_res_y
        scene.render.filepath = prev_fp
        for o in temp_objs:
            data = o.data
            bpy.data.objects.remove(o, do_unlink=True)
            if isinstance(data, bpy.types.Camera):
                bpy.data.cameras.remove(data)
            elif isinstance(data, bpy.types.Light):
                bpy.data.lights.remove(data)

    return {
        "preview_path": os.path.abspath(output_path),
        "width": width,
        "height": height,
        "samples": samples,
    }


def _export_or_copy_image(img, textures_dir: str, prefix: str = "") -> Optional[str]:
    """Save or copy a Blender bpy.types.Image into textures_dir and return the filename."""
    os.makedirs(textures_dir, exist_ok=True)
    base = os.path.basename(img.filepath_from_user()) if img.filepath else ""
    if not base:
        safe = "".join(c if c.isalnum() or c in ("_", "-", ".") else "_" for c in img.name)
        base = safe if safe.lower().endswith((".png", ".jpg", ".jpeg", ".tga", ".exr")) else f"{safe}.png"
    if prefix and not base.startswith(prefix):
        base = f"{prefix}_{base}"
    dest = os.path.join(textures_dir, base)

    try:
        src = img.filepath_from_user() if img.filepath else ""
        if src and os.path.isfile(src) and not img.packed_file:
            if os.path.abspath(src) != os.path.abspath(dest):
                shutil.copy2(src, dest)
            return base
        # Save in-memory / packed image
        prev_fp = img.filepath_raw
        prev_fmt = img.file_format
        img.filepath_raw = dest
        if not dest.lower().endswith((".jpg", ".jpeg", ".tga", ".exr")):
            img.file_format = "PNG"
        img.save()
        img.filepath_raw = prev_fp
        img.file_format = prev_fmt
        return base
    except Exception:
        return None


def export_for_unity(
    fbx_path: str,
    textures_dir: str,
    blend_backup_path: Optional[str] = None,
    object_names: Optional[List[str]] = None,
    apply_transforms: bool = True,
    auto_uv_missing: bool = True,
    bake_procedural_materials: bool = True,
    bake_resolution: int = 1024,
    export_animations: bool = True,
    target_max_triangles: int = 0,
) -> Dict[str, Any]:
    """
    Export current scene (or specified objects) as a Unity-calibrated FBX alongside
    clean external textures and rich PBR/Animation metadata for Unity's Auto-Assembly Pipeline.
    """
    bpy = _require_bpy()
    ensure_object_mode()

    os.makedirs(os.path.dirname(os.path.abspath(fbx_path)), exist_ok=True)
    # Do NOT pre-create textures_dir here; _export_or_copy_image and bake_pbr_textures
    # create it lazily only when texture files are actually written (avoids empty Textures/ folders).

    # Save backup .blend BEFORE destructive/export transforms so the user can inspect in Blender GUI
    if blend_backup_path:
        os.makedirs(os.path.dirname(os.path.abspath(blend_backup_path)), exist_ok=True)
        bpy.ops.wm.save_as_mainfile(filepath=blend_backup_path, copy=True)

    # Determine objects to export (exclude lights/cameras unless explicitly named)
    if object_names:
        targets = [bpy.data.objects[n] for n in object_names if n in bpy.data.objects]
    else:
        targets = [o for o in bpy.data.objects if o.type in ("MESH", "ARMATURE", "EMPTY")]

    if not targets:
        raise ValueError("No exportable objects (MESH, ARMATURE, EMPTY) found in the Blender scene.")

    for obj in targets:
        _ensure_selectable(obj)

    has_armature = any(o.type == "ARMATURE" for o in targets)
    mesh_targets = [o for o in targets if o.type == "MESH"]
    export_warnings: List[str] = []

    # Optional auto-decimation for huge models when target_max_triangles > 0
    if target_max_triangles and target_max_triangles > 0 and mesh_targets:
        total_tris_before = sum(
            sum(max(1, len(p.vertices) - 2) for p in o.data.polygons)
            for o in mesh_targets if o.data
        )
        if total_tris_before > target_max_triangles:
            ratio = max(0.02, min(1.0, float(target_max_triangles) / float(total_tris_before)))
            for obj in mesh_targets:
                if not obj.data or len(obj.data.polygons) < 64:
                    continue
                try:
                    if obj.data.users > 1:
                        obj.data = obj.data.copy()
                    mod = obj.modifiers.new(name="_UBM_AutoDecimate", type="DECIMATE")
                    mod.decimate_type = "COLLAPSE"
                    mod.ratio = ratio
                    bpy.ops.object.select_all(action="DESELECT")
                    obj.select_set(True)
                    bpy.context.view_layer.objects.active = obj
                    bpy.ops.object.modifier_apply(modifier=mod.name)
                except Exception as exc:
                    export_warnings.append(f"Auto-decimate skipped on '{obj.name}': {exc}")

    # Ensure UV maps (skip auto Smart UV on ultra-dense >80k-poly meshes to avoid multi-minute hangs),
    # handle multi-user meshes, safely apply rotation/scale, and fix negative-scale normals.
    for obj in mesh_targets:
        if auto_uv_missing and obj.data and len(obj.data.uv_layers) == 0:
            poly_count = len(obj.data.polygons)
            if poly_count > 80000:
                export_warnings.append(
                    f"Skipped auto Smart UV on high-poly mesh '{obj.name}' ({poly_count} polys > 80,000) to avoid hangs; unwrap explicitly or use target_max_triangles."
                )
            else:
                ensure_uv_map(obj)
        if apply_transforms and not has_armature:
            sx, sy, sz = float(obj.scale[0]), float(obj.scale[1]), float(obj.scale[2])
            has_negative_scale = (sx * sy * sz) < 0.0
            try:
                if obj.data is not None and obj.data.users > 1:
                    obj.data = obj.data.copy()
                bpy.ops.object.select_all(action="DESELECT")
                obj.select_set(True)
                bpy.context.view_layer.objects.active = obj
                bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
                if has_negative_scale:
                    recalculate_outward_normals(obj)
            except Exception:
                # If a parented/instanced mesh refuses transform_apply, fall back safely to FBX bake_space_transform
                pass

    # Collect materials used by target meshes
    used_materials = []
    seen_mats = set()
    for obj in mesh_targets:
        for mat in obj.data.materials:
            if mat and mat.name not in seen_mats:
                seen_mats.add(mat.name)
                used_materials.append((obj, mat))

    materials_manifest = []
    for owner_obj, mat in used_materials:
        meta = extract_material_metadata(mat)
        exported_textures: Dict[str, str] = {}

        # Export linked image textures
        for slot, img_name in list(meta.get("textures", {}).items()):
            img = bpy.data.images.get(img_name)
            if img is not None:
                fname = _export_or_copy_image(img, textures_dir)
                if fname:
                    exported_textures[slot] = fname

        # Bake any procedural shader channels that don't yet have an exported image texture
        missing_proc_slots = [s for s in meta.get("procedural_slots", []) if s not in exported_textures]
        if bake_procedural_materials and missing_proc_slots:
            try:
                baked = bake_pbr_textures(
                    object_name=owner_obj.name,
                    output_dir=textures_dir,
                    resolution=bake_resolution,
                    maps=missing_proc_slots,
                )
                for slot, full_path in baked.items():
                    exported_textures[slot] = os.path.basename(full_path)
                if "albedo" in baked:
                    meta["base_color"] = [1.0, 1.0, 1.0, meta.get("alpha", 1.0)]
            except Exception as exc:
                meta["bake_warning"] = str(exc)

        meta["textures"] = exported_textures
        materials_manifest.append(meta)

    # Select only target objects for FBX export
    ensure_object_mode()
    bpy.ops.object.select_all(action="DESELECT")
    for obj in targets:
        _ensure_selectable(obj)
        obj.select_set(True)
    bpy.context.view_layer.objects.active = targets[0]

    # Collect animation clip info
    animations_manifest = []
    if export_animations:
        fps = max(1, bpy.context.scene.render.fps)
        for act in bpy.data.actions:
            f_start, f_end = act.frame_range
            clip_lower = act.name.lower()
            is_loop = any(k in clip_lower for k in ("idle", "walk", "run", "loop", "breathe", "swim", "fly", "patrol"))
            animations_manifest.append({
                "name": act.name,
                "frame_start": round(float(f_start), 2),
                "frame_end": round(float(f_end), 2),
                "duration_sec": round(max(0.0, float(f_end - f_start)) / fps, 3),
                "loop": is_loop,
            })

    # Unity-calibrated FBX export settings (path_mode='AUTO' avoids duplicate .fbm folders)
    fbx_kwargs: Dict[str, Any] = dict(
        filepath=fbx_path,
        use_selection=True,
        global_scale=1.0,
        apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_UNITS",
        use_space_transform=True,
        bake_space_transform=not has_armature,
        object_types={"MESH", "ARMATURE", "EMPTY"},
        use_mesh_modifiers=True,
        mesh_smooth_type="FACE",
        use_tspace=True,
        add_leaf_bones=False,
        primary_bone_axis="Y",
        secondary_bone_axis="X",
        armature_nodetype="NULL",
        bake_anim=export_animations and len(animations_manifest) > 0,
        bake_anim_use_all_bones=True,
        bake_anim_use_nla_strips=False,
        bake_anim_use_all_actions=True,
        bake_anim_force_startend_keying=True,
        axis_forward="-Z",
        axis_up="Y",
        path_mode="AUTO",
        embed_textures=False,
    )

    bpy.ops.export_scene.fbx(**fbx_kwargs)

    # Infer Unity rig type
    rig_type = "None"
    if has_armature:
        armatures = [o for o in targets if o.type == "ARMATURE"]
        bone_names = {b.name.lower() for a in armatures for b in a.data.bones}
        humanoid_hints = {"hips", "spine", "head", "leftupperarm", "rightupperarm", "leftfoot", "rightfoot"}
        if len(bone_names.intersection(humanoid_hints)) >= 4:
            rig_type = "Humanoid"
        else:
            rig_type = "Generic"
    elif len(animations_manifest) > 0:
        rig_type = "Generic"

    total_verts = sum(len(o.data.vertices) for o in mesh_targets if o.data)
    total_tris = sum(
        sum(max(1, len(p.vertices) - 2) for p in o.data.polygons)
        for o in mesh_targets if o.data
    )

    manifest = {
        "fbx_path": fbx_path,
        "textures_dir": textures_dir,
        "blend_backup_path": blend_backup_path,
        "object_count": len(targets),
        "mesh_names": [o.name for o in mesh_targets],
        "vertex_count": total_verts,
        "triangle_count": total_tris,
        "has_armature": has_armature,
        "rig_type": rig_type,
        "materials": materials_manifest,
        "animations": animations_manifest,
        "warnings": export_warnings,
    }
    return manifest
