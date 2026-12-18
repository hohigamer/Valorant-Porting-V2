"""List embedded content of a .blend before it is added to tools/check_package.py.

  blender --background --factory-startup FILE.blend --python-exit-code 1 \
      --python tests/blender/audit_blend.py

Fails on packed fonts, sounds, movies or linked libraries, and on packed
images other than the ones named after "--" (reviewed original images).
"""
import sys

import bpy

allowed_images = set(sys.argv[sys.argv.index("--") + 1:]) if "--" in sys.argv else set()
problems = []

for image in bpy.data.images:
    packed = image.packed_file is not None
    print(f"image {image.name!r} packed={packed} source={image.source} path={image.filepath!r}")
    if packed and image.name not in allowed_images:
        problems.append(f"packed image {image.name}")
for font in bpy.data.fonts:
    print(f"font {font.name!r} packed={font.packed_file is not None} path={font.filepath!r}")
    if font.filepath != "<builtin>":
        problems.append(f"font {font.name}")
for sound in bpy.data.sounds:
    problems.append(f"sound {sound.name}")
for clip in bpy.data.movieclips:
    problems.append(f"movie clip {clip.name}")
for library in bpy.data.libraries:
    problems.append(f"linked library {library.filepath}")
for text in bpy.data.texts:
    print(f"text block {text.name!r} ({len(text.as_string())} chars)")

print(f"{bpy.data.filepath}: {len(bpy.data.objects)} objects, {len(bpy.data.node_groups)} node groups, "
      f"{len(bpy.data.materials)} materials")
if problems:
    print("AUDIT FAILED:", "; ".join(problems))
    sys.exit(1)
print("AUDIT OK")
