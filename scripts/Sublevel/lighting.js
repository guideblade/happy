// Bake local light into a volume to keep the software-era lighting inexpensive.
function bake() {
    const n = 10;
    const w = W * n,
        h = D * n,
        d = 8,
        step = S / n,
        sy = H / d;
    let out = new Uint8Array(w * h * d * 4),
        rgb = new Float32Array(out.length);
    for (let l of lights) {
        let { x, y, z, color, range: r } = l,
            offset = 1 / (1 + r * r * 0.25);
        for (let k = Math.max(0, Math.floor((z - r) / step)); k < Math.min(h, (z + r) / step); k++)
            for (
                let i = Math.max(0, Math.floor((x - r) / step));
                i < Math.min(w, (x + r) / step);
                i++
            ) {
                let a = (i + 0.5) * step - x,
                    b = (k + 0.5) * step - z,
                    h2 = a * a + b * b;
                if (h2 >= r * r) continue;
                let blocked = false,
                    ds = 0.24 / Math.sqrt(h2);
                for (let t = ds; t < 1 - 0.38 * ds; t += ds)
                    if (!walk(x + t * a, z + t * b)) {
                        blocked = true;
                        break;
                    }
                if (blocked) continue;
                for (let j = 0; j < d; j++) {
                    let diff = (j + 0.5) * sy - y,
                        idx = 4 * (i + w * (k + h * j)),
                        intensity = Math.max(0, 1 / (1 + (h2 + diff * diff) * 0.25) - offset);
                    for (let q = 0; q < 3; q++) rgb[idx + q] += intensity * color[q];
                }
            }
    }
    const ambient = [0.166, 0.167, 0.218];
    for (let z = 0; z < h; z++)
        for (let x = 0; x < w; x++) {
            let px = (x + 0.5) * step,
                pz = (z + 0.5) * step,
                ao = 1;
            for (let [u, v] of directions) {
                if (!walk(px + u * 0.34, pz + v * 0.34)) ao *= 0.89;
                else if (!walk(px + u * 0.68, pz + v * 0.68)) ao *= 0.974;
            }
            for (let i = 4 * (x + z * w); i < out.length; i += 4 * w * h) {
                for (let q = 0; q < 3; q++)
                    out[i + q] = Math.min(255, Math.round(80 * ao * (ambient[q] + rgb[i + q])));
                out[i + 3] = 255;
            }
        }
    return { w, h, d, out };
}
