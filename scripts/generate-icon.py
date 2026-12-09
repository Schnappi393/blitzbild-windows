#!/usr/bin/env python3
"""Generates a clean Windows 11 contact-sheet app icon (PNG + multi-size ICO)."""

import os
import struct
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "src", "Blitzbild.App", "Assets")


def make_png(width: int, height: int, rgba: bytearray) -> bytes:
    def chunk(tag: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    raw_rows = bytearray()
    stride = width * 4
    for y in range(height):
        raw_rows.append(0)
        raw_rows.extend(rgba[y * stride : (y + 1) * stride])

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    idat = zlib.compress(bytes(raw_rows), 9)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")


def blend(dst: bytearray, idx: int, r: float, g: float, b: float, a: float) -> None:
    if a <= 0.0:
        return
    a = min(1.0, a)
    dr = dst[idx] / 255.0
    dg = dst[idx + 1] / 255.0
    db = dst[idx + 2] / 255.0
    da = dst[idx + 3] / 255.0
    out_a = a + da * (1.0 - a)
    if out_a <= 1e-6:
        return
    out_r = (r * a + dr * da * (1.0 - a)) / out_a
    out_g = (g * a + dg * da * (1.0 - a)) / out_a
    out_b = (b * a + db * da * (1.0 - a)) / out_a
    dst[idx] = int(round(max(0.0, min(255.0, out_r * 255.0))))
    dst[idx + 1] = int(round(max(0.0, min(255.0, out_g * 255.0))))
    dst[idx + 2] = int(round(max(0.0, min(255.0, out_b * 255.0))))
    dst[idx + 3] = int(round(max(0.0, min(255.0, out_a * 255.0))))


def sd_round_box(px: float, py: float, cx: float, cy: float, hw: float, hh: float, r: float) -> float:
    qx = abs(px - cx) - (hw - r)
    qy = abs(py - cy) - (hh - r)
    ax = max(qx, 0.0)
    ay = max(qy, 0.0)
    return (ax * ax + ay * ay) ** 0.5 + min(max(qx, qy), 0.0) - r


def render_icon(size: int) -> bytearray:
    buf = bytearray(size * size * 4)
    s = float(size)

    # Rounded dark Windows 11 tile container
    margin = s * 0.06
    body_hw = s * 0.5 - margin
    body_r = s * 0.20

    # 2x2 photo contact grid inside body
    gap = s * 0.055
    tile_w = s * 0.285
    tile_h = s * 0.245
    grid_cx = s * 0.5
    grid_cy = s * 0.5
    tile_r = max(2.0, s * 0.032)
    centers = [
        (grid_cx - (tile_w * 0.5 + gap * 0.5), grid_cy - (tile_h * 0.5 + gap * 0.5)),
        (grid_cx + (tile_w * 0.5 + gap * 0.5), grid_cy - (tile_h * 0.5 + gap * 0.5)),
        (grid_cx - (tile_w * 0.5 + gap * 0.5), grid_cy + (tile_h * 0.5 + gap * 0.5)),
        (grid_cx + (tile_w * 0.5 + gap * 0.5), grid_cy + (tile_h * 0.5 + gap * 0.5)),
    ]

    # Yellow cursor on top-right tile (#FFCF1F) and red pick dot on bottom-left (#D64F3D)
    ring_thick = max(1.5, s * 0.038)
    dot_cx, dot_cy = centers[2]
    dot_r = s * 0.055

    for y in range(size):
        py = y + 0.5
        t_grad = y / max(1.0, s - 1.0)
        for x in range(size):
            px = x + 0.5
            idx = (y * size + x) * 4

            d_body = sd_round_box(px, py, s * 0.5, s * 0.5, body_hw, body_hw, body_r)
            if d_body < 1.0:
                cov = max(0.0, min(1.0, 0.5 - d_body))
                bg_r = 0.145 - 0.04 * t_grad
                bg_g = 0.145 - 0.04 * t_grad
                bg_b = 0.165 - 0.04 * t_grad
                blend(buf, idx, bg_r, bg_g, bg_b, cov)

                # Subtle inner sheen border
                if -1.5 < d_body < 0.8:
                    border_cov = max(0.0, min(1.0, 1.0 - abs(d_body + 0.3)))
                    blend(buf, idx, 1.0, 1.0, 1.0, border_cov * 0.12)

            for ti, (tcx, tcy) in enumerate(centers):
                d_tile = sd_round_box(px, py, tcx, tcy, tile_w * 0.5, tile_h * 0.5, tile_r)
                if d_tile < 1.0:
                    cov = max(0.0, min(1.0, 0.5 - d_tile))
                    if ti == 1:
                        blend(buf, idx, 0.24, 0.25, 0.28, cov)
                    else:
                        blend(buf, idx, 0.20, 0.20, 0.23, cov)

                if ti == 1:
                    # Yellow cursor border around top-right tile
                    d_ring = abs(d_tile) - ring_thick * 0.5
                    if d_ring < 1.0:
                        rcov = max(0.0, min(1.0, 0.5 - d_ring))
                        blend(buf, idx, 1.0, 0.812, 0.122, rcov)

            # Red pick dot in bottom-left tile
            dist_dot = ((px - dot_cx) ** 2 + (py - dot_cy) ** 2) ** 0.5 - dot_r
            if dist_dot < 1.0:
                dcov = max(0.0, min(1.0, 0.5 - dist_dot))
                blend(buf, idx, 0.839, 0.310, 0.239, dcov)

    return buf


def make_ico(png_frames: list[tuple[int, bytes]]) -> bytes:
    header = struct.pack("<HHH", 0, 1, len(png_frames))
    entries = bytearray()
    offset = 6 + 16 * len(png_frames)
    payload = bytearray()
    for sz, png in png_frames:
        w_byte = 0 if sz >= 256 else sz
        h_byte = 0 if sz >= 256 else sz
        entries.extend(struct.pack("<BBBBHHII", w_byte, h_byte, 0, 0, 1, 32, len(png), offset))
        payload.extend(png)
        offset += len(png)
    return header + bytes(entries) + bytes(payload)


def main() -> None:
    os.makedirs(ASSETS, exist_ok=True)
    sizes = [16, 32, 48, 64, 128, 256]
    frames: list[tuple[int, bytes]] = []
    for sz in sizes:
        rgba = render_icon(sz)
        png = make_png(sz, sz, rgba)
        frames.append((sz, png))
        if sz == 256:
            with open(os.path.join(ASSETS, "Blitzbild.png"), "wb") as f:
                f.write(png)

    ico_bytes = make_ico(frames)
    with open(os.path.join(ASSETS, "Blitzbild.ico"), "wb") as f:
        f.write(ico_bytes)
    print(f"Generated Blitzbild.png and Blitzbild.ico ({len(ico_bytes)} bytes)")


if __name__ == "__main__":
    main()
