const { createRequire } = require('node:module');
const { readFile, writeFile, mkdir } = require('node:fs/promises');
const { join, dirname } = require('node:path');
const [cache, manifest] = process.argv.slice(2);
const resolveRuntime = createRequire(join(cache, 'native-runtime', 'package.json'));
const { createCanvas, loadImage } = resolveRuntime('@napi-rs/canvas');
const { BaseTexture, TextureMatrix } = resolveRuntime('@pixi/core');
const { TextureAtlas, settings } = resolveRuntime('@pixi-spine/base');
const { SkeletonJson, SkeletonBinary, AtlasAttachmentLoader, Skeleton, AnimationState, AnimationStateData,
    RegionAttachment, MeshAttachment, ClippingAttachment } = resolveRuntime('@pixi-spine/runtime-3.8');
settings.yDown = false;

function polygon(ctx, vertices) {
    ctx.moveTo(vertices[0], -vertices[1]);
    for (let i = 2; i < vertices.length; i += 2) ctx.lineTo(vertices[i], -vertices[i + 1]);
    ctx.closePath();
}

function triangle(ctx, xy, uv, image, first, second, third) {
    const ids = [first * 2, second * 2, third * 2];
    const [x, x1, x2] = ids.map(i => xy[i]);
    const [y, y1, y2] = ids.map(i => -xy[i + 1]);
    const [u, u1, u2] = ids.map(i => uv[i] * image.width);
    const [v, v1, v2] = ids.map(i => uv[i + 1] * image.height);
    const du1 = u1 - u, du2 = u2 - u, dv1 = v1 - v, dv2 = v2 - v;
    const det = du1 * dv2 - du2 * dv1;
    if (Math.abs(det) < 1e-8) return;
    const a = ((x1 - x) * dv2 - (x2 - x) * dv1) / det;
    const b = ((y1 - y) * dv2 - (y2 - y) * dv1) / det;
    const c = (du1 * (x2 - x) - du2 * (x1 - x)) / det;
    const d = (du1 * (y2 - y) - du2 * (y1 - y)) / det;
    ctx.save();
    ctx.beginPath();
    polygon(ctx, [x, -y, x1, -y1, x2, -y2]);
    ctx.clip();
    ctx.transform(a, b, c, d, x - a * u - c * v, y - b * u - d * v);
    ctx.drawImage(image, 0, 0);
    ctx.restore();
}

async function render(entry, root) {
    const { atlas: atlasFile, skel, pages, phaseCount } = entry;
    const images = new Map(await Promise.all(Object.entries(pages).map(async ([page, path]) => [page, await loadImage(await readFile(join(root, 'assets', path)))])));
    const atlasText = await readFile(join(root, 'assets', atlasFile), 'utf8');
    const atlas = new TextureAtlas(atlasText, (page, accept) => {
        const image = images.get(page);
        accept(new BaseTexture(null, { width: image.width, height: image.height }));
    });
    const loader = new AtlasAttachmentLoader(atlas);
    const source = await readFile(join(root, 'assets', skel));
    try {
        const data = source[0] === 123
            ? new SkeletonJson(loader).readSkeletonData(JSON.parse(source.toString()))
            : new SkeletonBinary(loader).readSkeletonData(source);
        const animation = data.animations.find(item => /^idle$/i.test(item.name)) ?? data.animations.find(item => /idle/i.test(item.name));
        if (!animation) throw Error(skel + ' has no idle animation');
        const files = [], origins = [], rasterScale = .5;
        for (let frame = 0; frame < phaseCount; frame++) {
            const skeleton = new Skeleton(data);
            const state = new AnimationState(new AnimationStateData(data));
            state.setAnimation(0, animation.name, true);
            state.update(animation.duration * frame / phaseCount);
            state.apply(skeleton);
            skeleton.updateWorldTransform();
            const draws = [];
            let clip, clipEnd;
            let left = Infinity, right = -Infinity, top = -Infinity, bottom = Infinity;
            for (const slot of skeleton.drawOrder) {
                const attachment = slot.getAttachment();
                if (attachment instanceof ClippingAttachment) {
                    clip = new Float32Array(attachment.worldVerticesLength);
                    attachment.computeWorldVertices(slot, 0, clip.length, clip, 0, 2);
                    clipEnd = attachment.endSlot;
                    continue;
                }
                const region = attachment instanceof RegionAttachment;
                if (region || attachment instanceof MeshAttachment) {
                    const xy = new Float32Array(region ? 8 : attachment.worldVerticesLength);
                    let uv;
                    if (region) {
                        attachment.updateOffset();
                        attachment.computeWorldVertices(slot.bone, xy, 0, 2);
                        const corners = attachment.region.texture._uvs;
                        uv = [corners.x3, corners.y3, corners.x0, corners.y0, corners.x1, corners.y1, corners.x2, corners.y2];
                    } else {
                        attachment.computeWorldVertices(slot, 0, xy.length, xy, 0, 2);
                        const matrix = new TextureMatrix(attachment.region.texture);
                        matrix.update();
                        uv = matrix.multiplyUvs(attachment.regionUVs, new Float32Array(attachment.regionUVs.length));
                    }
                    for (let n = 0; n < xy.length; n += 2) {
                        left = Math.min(left, xy[n]);
                        right = Math.max(right, xy[n]);
                        top = Math.max(top, xy[n + 1]);
                        bottom = Math.min(bottom, xy[n + 1]);
                    }
                    draws.push({ xy, uv, indices: region ? [0, 1, 2, 2, 3, 0] : attachment.triangles,
                        image: images.get(attachment.region.page.name), alpha: slot.color.a * attachment.color.a, clip });
                }
                if (slot.data === clipEnd) clip = null;
            }
            const canvas = createCanvas(Math.ceil((right - left) * rasterScale) + 8, Math.ceil((top - bottom) * rasterScale) + 8);
            const ctx = canvas.getContext('2d');
            const origin = [4 - left * rasterScale, 4 + top * rasterScale];
            ctx.translate(...origin);
            ctx.scale(rasterScale, rasterScale);
            for (const { xy, uv, indices, image, alpha, clip } of draws) {
                ctx.save();
                if (clip) {
                    ctx.beginPath();
                    polygon(ctx, clip);
                    ctx.clip();
                }
                ctx.globalAlpha = alpha;
                for (let i = 0; i < indices.length; i += 3) triangle(ctx, xy, uv, image, indices[i], indices[i + 1], indices[i + 2]);
                ctx.restore();
            }
            const file = entry.key + '-' + frame + '.png';
            await writeFile(join(root, 'frames', file), canvas.toBuffer('image/png'));
            files.push(file);
            origins.push(origin);
        }
        return { ...entry, origins, rasterScale, animation: animation.name, duration: animation.duration, files };
    } finally {
        atlas.dispose();
    }
}

(async () => {
    const root = dirname(manifest);
    const entries = JSON.parse(await readFile(manifest, 'utf8'));
    await mkdir(join(root, 'frames'), { recursive: true });
    const result = [], failures = [];
    for (const entry of entries) {
        try { result.push(await render(entry, root)); }
        catch (error) { failures.push({ name: entry.name, skin: entry.skin, key: entry.key, error: error.message }); }
        if (result.length % 50 === 0) console.log('Rendered', result.length, '/', entries.length);
    }
    await writeFile(join(root, 'rendered.json'), JSON.stringify(result));
    await writeFile(join(root, 'render-failures.json'), JSON.stringify(failures, null, 2));
    if (failures.length) process.exitCode = 1;
})().catch(error => { console.error(error); process.exitCode = 1; });
