"""Sample rendered poses into the FSH1 and HSF1 recognizer formats."""

from argparse import ArgumentParser
from collections import Counter
import json
from pathlib import Path
import struct

REPO_DATA_DIR = (Path(__file__).resolve().parents[1] / "data").resolve()
REPO_TEMPLATE_DIR = (REPO_DATA_DIR / "template").resolve()
POINT = struct.Struct("<bbBBB")


def load_expected_full_roster(data_dir: Path = REPO_DATA_DIR) -> dict[str, int]:
    roster = {}
    for filename in ("operators.json", "custom_operators.json"):
        for operator in json.loads((data_dir / filename).read_bytes())["operators"]:
            if not operator.get("isRotatedOut"):
                roster[operator["name"]] = operator["tier"]
    return roster


def validate_output_target(output: Path, roster_tiers: dict[str, int], *, data_dir: Path = REPO_DATA_DIR,
                           protected_template_dir: Path | None = None) -> None:
    protected = protected_template_dir.resolve() if protected_template_dir else REPO_TEMPLATE_DIR
    if output.resolve() not in (REPO_TEMPLATE_DIR, protected):
        return
    expected = load_expected_full_roster(data_dir)
    if roster_tiers == expected:
        return
    missing = sorted(expected.keys() - roster_tiers.keys())
    extra = sorted(roster_tiers.keys() - expected.keys())
    changed = sorted((name, expected[name], roster_tiers[name]) for name in expected.keys() & roster_tiers.keys()
                     if expected[name] != roster_tiers[name])
    raise ValueError(f"Full roster required for {output}: missing={missing[:5]}, extra={extra[:5]}, "
                     f"tier mismatches (name, expected, actual)={changed[:5]}")


def normalize_pose(image, ox, oy, raster_scale, pixels_per_unit):
    from PIL import Image

    # Anchor a binary foreground crop before quantizing to the recognizer's source resolution.
    mask = image.getchannel("A").point([0] * 101 + [255] * 155)
    bounds = mask.getbbox()
    if bounds is None:
        return image, ox, oy
    x, y, right, bottom = bounds
    width, height = right - x, bottom - y
    scale = pixels_per_unit / raster_scale
    w, h = max(1, round(width * scale)), max(1, round(height * scale))
    source = image.crop(bounds).load()

    def taps(length, count):
        denominator = 2 * count
        for i in range(count):
            center = min((length - 1) * denominator, max(0, (2 * i + 1) * length - count))
            index, fraction = divmod(center, denominator)
            yield index, min(index + 1, length - 1), round(fraction * 2048 / denominator), i * length // count

    cols = list(taps(width, w))
    output = bytearray()
    for y0, y1, wy, mask_y in taps(height, h):
        for x0, x1, wx, mask_x in cols:
            a, b, c, d = source[x0, y0], source[x1, y0], source[x0, y1], source[x1, y1]
            weights = (2048 - wx) * (2048 - wy), wx * (2048 - wy), (2048 - wx) * wy, wx * wy
            for channel in range(3):
                weighted = a[channel] * weights[0] + b[channel] * weights[1] + c[channel] * weights[2] + d[channel] * weights[3]
                output.append((weighted + 2097152) >> 22)
            output.append(255 if source[mask_x, mask_y][3] > 100 else 0)
    return Image.frombytes("RGBA", (w, h), bytes(output)), (ox - x) * w / width, (oy - y) * h / height


def field_shape(image, ox, oy, step):
    from PIL import Image

    bounds = (ox - 16.5 * step, oy - 34.5 * step, ox + 16.5 * step, oy + 4.5 * step)
    patch = image.convert("RGBa").transform((33, 39), Image.Transform.EXTENT,
                                             bounds, Image.Resampling.BILINEAR).convert("RGBA")
    return b"".join(POINT.pack(i % 33 - 16, i // 33 - 34, red, green, blue)
                    for i, (red, green, blue, alpha) in enumerate(patch.getdata()) if alpha >= 220)


def field_sprite(image, ox, oy, step):
    from PIL import ImageFilter

    alpha = image.getchannel("A")
    box = alpha.getbbox()
    if box is None:
        return b""
    left, top, right, bottom = box
    width, height = right - left, bottom - top
    color = image.convert("RGBa").filter(ImageFilter.BoxBlur(1)).convert("RGBA")
    mask = alpha.filter(ImageFilter.MinFilter(3))
    points = []
    for row in range(8):
        for col in range(7):
            x, y = left + int((col + .5) * width / 7), top + int((row + .5) * height / 8)
            dx, dy = round((x - ox) * 5 / step), round((y - oy) * 5 / step)
            if -72 < dx < 72 and -124 < dy < 14 and mask.getpixel((x, y)) > 150:
                points.append(POINT.pack(dx, dy, *color.getpixel((x, y))[:3]))
    return b"".join(points)


def pack(work, output, pixels_per_unit=.25, *, data_dir=REPO_DATA_DIR, protected_template_dir=None):
    entries = json.loads((work / "rendered.json").read_bytes())
    roster_tiers = {}
    for entry in entries:
        name, tier = entry["name"], entry["tier"]
        if name in roster_tiers and roster_tiers[name] != tier:
            raise ValueError(f"Conflicting tiers for {name}: {roster_tiers[name]} and {tier}")
        roster_tiers[name] = tier
    validate_output_target(output, roster_tiers, data_dir=data_dir, protected_template_dir=protected_template_dir)

    from PIL import Image

    shapes, sprites = [], []
    shape_counts, sprite_counts = Counter(), Counter()
    narrow_sprites = {}
    seen = set()
    expected = roster_tiers.keys()
    for entry in entries:
        name = entry["name"].encode()
        label = bytes([len(name)]) + name
        skin = entry["skin"].encode()
        shape_label = label + bytes([len(skin)]) + skin
        tier = entry["tier"]
        for filename, (raw_ox, raw_oy) in zip(entry["files"], entry["origins"], strict=True):
            with Image.open(work / "frames" / filename) as frame:
                rgba = frame.convert("RGBA")
            rgba, ox, oy = normalize_pose(rgba, raw_ox, raw_oy, entry["rasterScale"], pixels_per_unit)
            origin = struct.pack("<ff", ox, oy)
            pose_key = shape_label, tier, rgba.size, origin, rgba.tobytes()
            if pose_key in seen:
                continue
            seen.add(pose_key)
            ox, oy = struct.unpack("<ff", origin)
            step = pixels_per_unit / .0542
            shape = field_shape(rgba, ox, oy, step)
            if len(shape) >= 32 * POINT.size:
                shapes.append(shape_label + struct.pack("<BH", tier, len(shape) // POINT.size) + shape)
                shape_counts[entry["name"]] += 1
            sprite = field_sprite(rgba, ox, oy, step)
            if len(sprite) < 8 * POINT.size and len(shape) >= 32 * POINT.size and entry["name"] not in narrow_sprites:
                # Narrow models can fall between the 7×8 crop samples.
                interior = [(x * 5, y * 5, r, g, b) for x, y, r, g, b in POINT.iter_unpack(shape)
                            if -72 < x * 5 < 72 and -124 < y * 5 < 14]
                stride = max(1, len(interior) // 12)
                points = interior[stride // 2::stride][:12]
                if len(points) >= 8:
                    narrow_sprites[entry["name"]] = label + bytes([tier, len(points)]) + b"".join(POINT.pack(*point) for point in points)
            if len(sprite) >= 8 * POINT.size:
                sprites.append(label + bytes([tier, len(sprite) // POINT.size]) + sprite)
                sprite_counts[entry["name"]] += 1
    for name in sorted(expected - sprite_counts.keys()):
        if name in narrow_sprites:
            sprites.append(narrow_sprites[name])
            sprite_counts[name] += 1
    calibration = json.loads(Path(__file__).with_name("field-sprite-calibration.json").read_bytes())
    for record in calibration:
        name, tier, samples = record["name"], record["tier"], record["samples"]
        if roster_tiers.get(name) != tier:
            continue
        label = name.encode()
        sprites.append(bytes([len(label)]) + label + bytes([tier, len(samples)]) +
                       b"".join(POINT.pack(*sample) for sample in samples))
        sprite_counts[name] += 1
    missing_shapes, missing_sprites = sorted(expected - shape_counts.keys()), sorted(expected - sprite_counts.keys())
    stats = {"shapes": dict(shape_counts), "sprites": dict(sprite_counts),
             "missing_shapes": missing_shapes, "missing_sprites": missing_sprites}
    (work / "pack-stats.json").write_text(json.dumps(stats, ensure_ascii=False, indent=2), encoding="utf-8")
    if missing_shapes or missing_sprites:
        raise ValueError(f"No valid pose for shapes {missing_shapes} or sprites {missing_sprites}")
    output.mkdir(parents=True, exist_ok=True)
    for name, magic, poses in (("field-shapes.bin", b"FSH1", shapes), ("field-sprites.bin", b"HSF1", sprites)):
        destination = output / name
        temporary = destination.with_suffix(".bin.part")
        temporary.write_bytes(magic + struct.pack("<H", len(poses)) + b"".join(poses))
        temporary.replace(destination)
        print(f"{name}: {len(expected)} operators and {len(poses)} poses")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--pixels-per-unit", type=float, default=.25)
    args = parser.parse_args()
    pack(args.work, args.output, args.pixels_per_unit)
