# ConformSpike: a slice.pgm from "conform ... slice" as a picture (land green, air pale, free space blue / dark blue where it cut land).
import sys, zlib, struct
import numpy as np
data = open(sys.argv[1], 'rb').read()
head, rest = data.split(b'\n', 1)
_, w, h, _ = head.split()
a = np.frombuffer(rest, dtype=np.uint8)[:int(w) * int(h)].reshape(int(h), int(w))
pal = np.array([[235, 238, 245], [110, 160, 90], [40, 70, 150], [170, 200, 240]], dtype=np.uint8)
img = pal[a]
k = int(sys.argv[3]) if len(sys.argv) > 3 else 2
img = img.repeat(k, 0).repeat(k, 1)
hh, ww, _ = img.shape
raw = b''.join(b'\x00' + img[y].tobytes() for y in range(hh))
def chunk(tag, d): return struct.pack('>I', len(d)) + tag + d + struct.pack('>I', zlib.crc32(tag + d) & 0xffffffff)
open(sys.argv[2], 'wb').write(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', ww, hh, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 6)) + chunk(b'IEND', b''))
