# ConformSpike: pictures of OBJ meshes without any 3D software (numpy only): a z-buffer with flat shading and the
# triangles' edges drawn.
#   python render.py out.png --eye x,y,z --target x,y,z [--fov 50] [--size 1600x1000] [--box x0,z0,x1,z1] mesh.obj:r,g,b[:wire] ...
import sys, zlib, struct
import numpy as np

def load(path):
    vs, fs = [], []
    for line in open(path):
        if line.startswith('v '): vs.append([float(x) for x in line.split()[1:4]])
        elif line.startswith('f '): fs.append([int(x.split('/')[0]) - 1 for x in line.split()[1:4]])
    return np.array(vs, dtype=np.float64).reshape(-1, 3), np.array(fs, dtype=np.int64).reshape(-1, 3)

def png(path, img):
    h, w, _ = img.shape
    raw = b''.join(b'\x00' + img[y].tobytes() for y in range(h))
    def chunk(tag, data): return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data) & 0xffffffff)
    open(path, 'wb').write(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 6)) + chunk(b'IEND', b''))

args = sys.argv[1:]
out = args.pop(0)
eye = target = None; fov = 50.0; W, Hh = 1600, 1000; meshes = []; box = None
while args:
    a = args.pop(0)
    if a == '--eye': eye = np.array([float(x) for x in args.pop(0).split(',')])
    elif a == '--target': target = np.array([float(x) for x in args.pop(0).split(',')])
    elif a == '--fov': fov = float(args.pop(0))
    elif a == '--box': box = [float(x) for x in args.pop(0).split(',')]
    elif a == '--size': W, Hh = [int(x) for x in args.pop(0).split('x')]
    else:
        parts = a.rsplit(':', 2) if a.endswith(':wire') else a.rsplit(':', 1) + ['']
        meshes.append((parts[0], np.array([float(x) for x in parts[1].split(',')]), parts[2] == 'wire'))

fwd = target - eye; fwd /= np.linalg.norm(fwd)
right = np.cross(fwd, [0, 1, 0]); right /= np.linalg.norm(right)
up = np.cross(right, fwd)
f = 0.5 * Hh / np.tan(np.radians(fov) / 2)
img = np.full((Hh, W, 3), 232, dtype=np.float64); img[:, :, 2] = 240
zbuf = np.full((Hh, W), np.inf)
light = np.array([0.35, 0.85, 0.4]); light /= np.linalg.norm(light)
for path, color, wire in meshes:
    V, F = load(path)
    if len(F) == 0: continue
    if box:
        mid = V[F].mean(axis=1)
        F = F[(mid[:, 0] > box[0]) & (mid[:, 0] < box[2]) & (mid[:, 2] > box[1]) & (mid[:, 2] < box[3])]
    rel = V - eye
    cam = np.stack([rel @ right, rel @ up, rel @ fwd], axis=1)
    for tri in F:
        c = cam[tri]
        if (c[:, 2] < 0.5).any(): continue
        px = W / 2 + f * c[:, 0] / c[:, 2]; py = Hh / 2 - f * c[:, 1] / c[:, 2]
        x0, x1 = int(max(0, np.floor(px.min()))), int(min(W - 1, np.ceil(px.max())))
        y0, y1 = int(max(0, np.floor(py.min()))), int(min(Hh - 1, np.ceil(py.max())))
        if x0 > x1 or y0 > y1: continue
        area = (px[1] - px[0]) * (py[2] - py[0]) - (px[2] - px[0]) * (py[1] - py[0])
        if abs(area) < 1e-9: continue
        xs, ys = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
        b0 = ((px[1] - xs) * (py[2] - ys) - (px[2] - xs) * (py[1] - ys)) / area
        b1 = ((px[2] - xs) * (py[0] - ys) - (px[0] - xs) * (py[2] - ys)) / area
        b2 = 1 - b0 - b1
        inside = (b0 >= -1e-6) & (b1 >= -1e-6) & (b2 >= -1e-6)
        if not inside.any(): continue
        z = 1 / (b0 / c[0, 2] + b1 / c[1, 2] + b2 / c[2, 2])
        sub = zbuf[y0:y1 + 1, x0:x1 + 1]
        hit = inside & (z < sub)
        if not hit.any(): continue
        n = np.cross(V[tri[1]] - V[tri[0]], V[tri[2]] - V[tri[0]]); ln = np.linalg.norm(n)
        shade = 0.45 + 0.55 * abs(n @ light) / ln if ln > 0 else 0.5
        col = np.broadcast_to(color * shade, hit.shape + (3,)).copy()
        if wire:
            # distance to each edge in pixels
            e = [np.hypot(px[2] - px[1], py[2] - py[1]), np.hypot(px[0] - px[2], py[0] - py[2]), np.hypot(px[1] - px[0], py[1] - py[0])]
            d = np.minimum(np.minimum(b0 * abs(area) / max(e[0], 1e-9), b1 * abs(area) / max(e[1], 1e-9)), b2 * abs(area) / max(e[2], 1e-9))
            line = np.clip(1 - d / 0.9, 0, 1)[..., None]
            col = col * (1 - 0.75 * line)
        sub[hit] = z[hit]
        img[y0:y1 + 1, x0:x1 + 1][hit] = col[hit]
png(out, np.clip(img, 0, 255).astype(np.uint8))
print('wrote', out)
