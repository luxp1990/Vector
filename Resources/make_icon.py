from PIL import Image, ImageDraw
import os
import struct
import sys

def make_gradient_triangle(size, color_top, color_bot):
    """Draw a gradient triangle at given size"""
    img = Image.new('RGBA', (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)
    scale = size / 32.0
    pts = [(int(2 * scale),  int(3 * scale)),
           (int(30 * scale), int(3 * scale)),
           (int(16 * scale), int(29 * scale))]

    for y in range(size):
        t = y / size
        r = int(color_top[0] + t * (color_bot[0] - color_top[0]))
        g = int(color_top[1] + t * (color_bot[1] - color_top[1]))
        b = int(color_top[2] + t * (color_bot[2] - color_top[2]))
        draw.line([(0, y), (size, y)], fill=(r, g, b, 255))

    mask = Image.new('L', (size, size), 0)
    mdraw = ImageDraw.Draw(mask)
    mdraw.polygon(pts, fill=255)

    result = Image.new('RGBA', (size, size), (0, 0, 0, 0))
    result.paste(img, (0, 0), mask)
    return result

def _and_row_stride(width):
    return ((width + 31) // 32) * 4


def _dib_32_with_mask(im):
    """Classic ICO DIB: bottom-up 32-bit BGRA XOR plus a 1-bit AND mask.

    biHeight is XOR height + AND height. A 32-bit image without the mask is
    rejected by some icon loaders, including older resource compilers.
    """
    im = im.convert('RGBA')
    width, height = im.size
    bgra = im.tobytes('raw', 'BGRA')
    rgba = im.tobytes('raw', 'RGBA')
    row = width * 4
    xor = b''.join(bgra[y * row:(y + 1) * row] for y in range(height - 1, -1, -1))
    stride = _and_row_stride(width)
    and_rows = []
    for y in range(height - 1, -1, -1):
        mask_row = bytearray(stride)
        for x in range(width):
            if rgba[(y * width + x) * 4 + 3] == 0:
                mask_row[x // 8] |= 0x80 >> (x % 8)
        and_rows.append(bytes(mask_row))
    and_mask = b''.join(and_rows)
    header = struct.pack(
        '<IiiHHIIiiII',
        40,
        width,
        height * 2,
        1,
        32,
        0,
        len(xor) + len(and_mask),
        0,
        0,
        0,
        0,
    )
    return header + xor + and_mask


def save_ico(path, images_by_size):
    """Write 16/32/48/256 as BMP-in-ICO. Pillow's ICO saver drops sizes larger than the first frame."""
    sizes = [(16, 16), (32, 32), (48, 48), (256, 256)]
    blobs = [_dib_32_with_mask(images_by_size[size]) for size in sizes]
    offset = 6 + 16 * len(sizes)
    entries = bytearray()
    body = bytearray()
    for (width, height), blob in zip(sizes, blobs):
        entries += struct.pack(
            '<BBBBHHII',
            0 if width >= 256 else width,
            0 if height >= 256 else height,
            0,
            0,
            1,
            32,
            len(blob),
            offset,
        )
        body += blob
        offset += len(blob)
    data = struct.pack('<HHH', 0, 1, len(sizes)) + bytes(entries) + bytes(body)
    with open(path, 'wb') as fh:
        fh.write(data)
    found = read_ico_sizes(path)
    if found != sizes:
        raise SystemExit(f'{path} has sizes {found}, expected {sizes}')
    for (width, height), blob in zip(sizes, blobs):
        expected = 40 + width * height * 4 + _and_row_stride(width) * height
        if len(blob) != expected:
            raise SystemExit(f'{path} {width}x{height} DIB is {len(blob)} bytes, expected {expected}')

def read_ico_sizes(path):
    data = open(path, 'rb').read()
    reserved, kind, count = struct.unpack_from('<HHH', data, 0)
    if reserved != 0 or kind != 1:
        raise SystemExit(f'{path} is not an ICO (reserved={reserved}, type={kind})')
    sizes = []
    for i in range(count):
        w, h = struct.unpack_from('<BB', data, 6 + i * 16)
        sizes.append((w or 256, h or 256))
    return sizes

# 监听中：紫色 #6366F1 → #818CF8
listening_top = (99, 102, 241)
listening_bot = (129, 140, 248)

# 暂停：红色 #EF4444 → #F87171
paused_top = (239, 68, 68)
paused_bot = (248, 113, 113)

sizes = [16, 32, 48, 256]
out_dir = os.path.dirname(os.path.abspath(__file__))

listening_imgs = {s: make_gradient_triangle(s, listening_top, listening_bot) for s in sizes}
paused_imgs = {s: make_gradient_triangle(s, paused_top, paused_bot) for s in sizes}

save_ico(os.path.join(out_dir, 'app.ico'), {(s, s): listening_imgs[s] for s in sizes})
save_ico(os.path.join(out_dir, 'app_paused.ico'), {(s, s): paused_imgs[s] for s in sizes})

listening_imgs[32].save(os.path.join(out_dir, 'app_listening_preview.png'))
paused_imgs[32].save(os.path.join(out_dir, 'app_paused_preview.png'))

print('生成完成:')
for name in ['app.ico', 'app_paused.ico', 'app_listening_preview.png', 'app_paused_preview.png']:
    full = os.path.join(out_dir, name)
    extra = ''
    if name.endswith('.ico'):
        extra = ' sizes=' + ','.join(f'{w}x{h}' for w, h in read_ico_sizes(full))
    print(f'  {name}: {os.path.getsize(full)} bytes{extra}')
