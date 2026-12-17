// Use one shared port per open edge. Even where the width of the hall
// changes, the tubes on both sides terminate at the very same ring.
function pipework(i, j, cell) {
    let x = (i + 0.5) * S,
        z = (j + 0.5) * S,
        offset = 1.32;
    let cx = x - offset,
        cz = z + offset;
    const edges = neighbors(i, j),
        joint = edges.length >= 3;
    const bend = edges.length === 2 && edges[0][0] * edges[1][0] + edges[0][1] * edges[1][1] === 0;
    const radius = 0.405;
    const hardware = (dx, dz, t, w, h, d, mat, shade = 1) => {
        const f = frame(cx + dx * t, cz + dz * t, -dz, dx);
        f.box(0, 3.4, 0, w, h, d, mat, shade, 0, true);
    };
    if (joint) {
        cell.box(-offset, 3.415, offset, 0.44, 0.672, 0.44, "black", 1, 0, true);
        cell.box(-offset, 3.423, offset, 0.457, 0.56, 0.457, "iron", 0.91, 0, true);
    }
    for (let [y, r, mat] of [
        [3.53, 0.131, "rust"],
        [3.244, 0.071, "steel"],
    ]) {
        function ring(x, z, u, v, R = r) {
            let a = [];
            for (let k = 0; k < 8; k++) {
                const t = (TAU * k) / 8,
                    s = Math.sin(t) * R;
                a.push([x - v * s, y + Math.cos(t) * R, z + u * s]);
            }
            return a;
        }
        function skin(a, b, m, len) {
            for (let k = 0; k < 8; k++) {
                let q = (k + 1) % 8;
                quad(
                    a[k],
                    b[k],
                    b[q],
                    a[q],
                    m,
                    0.52 + 0.55 * Math.cos(k * 0.25 * PI + 0.32) * 0.78,
                    0,
                    len / 1.5,
                    0.17,
                );
            }
        }
        function run(dx, dz, t0, t1, m = mat, R = r) {
            const cross = (t, k) => ring(cx + dx * t, cz + dz * t, dx, dz, k);
            let a = cross(t0, R),
                b = cross(t1, R);
            skin(a, b, m, t1 - t0);
            if (R > r) {
                skin(cross(t0, r), a, m, 0.04);
                skin(b, cross(t1, r), m, 0.04);
            }
        }
        for (let [dx, dz] of edges) {
            const length = S / 2 + offset * (dx - dz);
            run(dx, dz, bend ? radius : joint ? 0.199 : 0, length);
            if (joint || bend) run(dx, dz, 0.46, 0.55, "iron", r + 0.028);
            if (length > 2) {
                run(dx, dz, length - 0.69, length - 0.598, "black", r + 0.032);
                if (mat === "rust") hardware(dx, dz, length - 0.643, 0.095, 0.81, 0.066, "iron");
            }
        }
        if (bend) {
            const [[a, b], [u, v]] = edges;
            let prev;
            for (let k = 0; k <= 6; k++) {
                const theta = (PI * k) / 12,
                    s = Math.sin(theta),
                    c = Math.cos(theta);
                const ringHere = ring(
                    cx + radius * (a * (1 - s) + u * (1 - c)),
                    cz + radius * (b * (1 - s) + v * (1 - c)),
                    -a * c + u * s,
                    -b * c + v * s,
                );
                if (prev) skin(prev, ringHere, mat, (radius * PI) / 12);
                prev = ringHere;
            }
        } else if (edges.length === 1) {
            const [[dx, dz]] = edges;
            const reach = S / 2 - offset * (dx - dz);
            run(-dx, -dz, 0, reach);
            run(-dx, -dz, reach - 0.18, reach - 0.02, "iron", r + 0.052);
        }
    }
    // Penetrations through finished walls, e.g. into a waiting room.
    for (let [dx, dz] of edges)
        if (hallAt(i + dx, j + dz)) {
            const t = S / 2 + offset * (dx - dz);
            hardware(dx, dz, t - 0.12, 0.26, 0.94, 0.6, "iron", 0.85);
        }
}
