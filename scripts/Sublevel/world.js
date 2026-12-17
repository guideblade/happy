// Emit one record per quad. The ordering also identifies signs and moving eyes.
const quads = [],
    chunks = [],
    lights = [],
    glows = [];
const tint = (v, t) => (typeof v == "number" ? [t * v, t * v, t * v] : v.map((c) => c * t));
function quad(a, b, c, d, mat, col = 1, unlit = 0, u = 1, v = 1) {
    if (M[mat] === undefined) throw Error(mat);
    quads.push([...a, ...b, ...c, ...d, u, v, M[mat], ...tint(col, 1), unlit]);
}
function light(x, y, z, color, range = 6) {
    lights.push({ x, y, z, color, range });
}
function flare(x, y, z, r, col, flick = 0) {
    glows.push({ x, y, z, r, col, flick });
}
// Local axes place details on any wall.
function frame(cx, cz, nx, nz) {
    const p = (s, h, t = 0) => [cx + s * nz + t * nx, h, cz - s * nx + t * nz];
    function panel(s, h, t, w, b, mat, col = 1, e = 0, ru = 1, rv = 1) {
        quad(
            p(s - w / 2, h + b / 2, t),
            p(s + w / 2, h + b / 2, t),
            p(s + w / 2, h - b / 2, t),
            p(s - w / 2, h - b / 2, t),
            mat,
            col,
            e,
            ru,
            rv,
        );
    }
    function flat(s, h, t, w, b, mat, col = 1, e = 0, ru = 1, rv = 1) {
        quad(
            p(s - w / 2, h, t - b / 2),
            p(s + w / 2, h, t - b / 2),
            p(s + w / 2, h, t + b / 2),
            p(s - w / 2, h, t + b / 2),
            mat,
            col,
            e,
            ru,
            rv,
        );
    }
    function box(s, h, t, w, b, d, mat, col = 1, e = 0, back = false) {
        let top = h + b / 2,
            bot = h - b / 2,
            l = s - w / 2,
            r = s + w / 2,
            a = t - d / 2,
            f = t + d / 2;
        panel(s, h, f, w, b, mat, col, e);
        if (back) panel(s, h, a, w, b, mat, col, e);
        for (let i of [l, r])
            quad(p(i, top, a), p(i, top, f), p(i, bot, f), p(i, bot, a), mat, tint(col, 0.68), e);
        flat(s, top, t, w, d, mat, tint(col, 1.16), e);
        flat(s, bot, t, w, d, mat, tint(col, 0.45), e);
    }
    function pipe(s, h, t, length, r, mat, v = false, sides = 8) {
        let pt = (a, b) =>
            v
                ? p(s + Math.cos(a) * r, h + b, t + Math.sin(a) * r)
                : p(s + b, h + Math.cos(a) * r, t + Math.sin(a) * r);
        for (let k = 0; k < sides; k++) {
            let a = (k * TAU) / sides,
                b = ((k + 1) * TAU) / sides,
                half = length / 2;
            quad(
                pt(a, -half),
                pt(a, half),
                pt(b, half),
                pt(b, -half),
                mat,
                0.42 + 0.67 * Math.max(0, Math.cos(a - 0.12)),
                0,
                length / 1.7,
                0.16,
            );
            if (!v && length < 0.1)
                for (let end of [-half, half]) {
                    let middle = p(s + end, h, t);
                    quad(middle, pt(a, end), pt(b, end), middle, mat, 0.62);
                }
        }
    }
    function sign(s, h, t, w, b, mat, k = 1, e = 0) {
        box(s, h, t + 0.035, w + 0.08, b + 0.08, 0.086, "black");
        const first = quads.length;
        panel(s, h, t + 0.081, w, b, mat, k, e);
        return first;
    }
    function wallLamp(s, h, c, power) {
        box(s, h, 0.13, 0.91, 0.22, 0.32, "iron");
        box(s, h, 0.27, 0.79, 0.127, 0.17, "white", c, 1);
        for (let i = -3; i <= 3; i++) box(s + i * 0.105, h, 0.365, 0.018, 0.16, 0.03, "black");
        box(s, h + 0.105, 0.27, 0.96, 0.04, 0.33, "black");
        light(...p(s, h - 0.22, 0.65), power, 5.8);
        flare(...p(s, h - 0.06, 0.41), 1.22, tint(c, 0.33));
    }
    return { p, panel, flat, box, pipe, sign, wallLamp };
}
const cool = [0.94, 1.04, 1.35],
    warm = [1.58, 0.94, 0.39],
    hot = [1.65, 0.18, 0.04];
function side(ix, iz, nx, nz) {
    const x = (ix + 0.5) * S - (nx * S) / 2,
        z = (iz + 0.5) * S - (nz * S) / 2;
    const { p, panel, flat, box, pipe, sign, wallLamp } = frame(x, z, nx, nz);
    const here = (u, v, i, j) => ix === u && iz === v && i === nx && j === nz;
    panel(0, H / 2, 0, S, H, "wall" + ri(4));
    box(0, 0.105, 0.044, 4, 0.21, 0.095, "iron", 0.75);
    box(0, 3.64, 0.064, 4, 0.42, 0.13, "iron", 0.72);
    if (here(7, 16, 0, 1) || here(6, 34, 0, 1)) {
        sign(0.055, 1.76, 0.015, 2.13, 2.23, "mark", 0.99);
        wallLamp(0.055, 3.13, warm, [2.11, 1.23, 0.61]);
        for (let n of [-1.64, -1.45]) pipe(n, H / 2, 0.13, H, 0.056, "steel", true);
        for (let y of [0.43, 2.72]) box(-1.55, y, 0.16, 0.42, 0.08, 0.08, "iron");
        return;
    }
    if (here(...exitCell, 0, 1)) {
        box(0, 1.44, 0.024, 3.16, 2.88, 0.1, "black");
        panel(0, 1.38, 0.082, 2.66, 2.76, "white", [1.1, 1.12, 0.95], 1);
        for (let k of [-1, 1]) {
            box(k * 1.37, 1.4, 0.178, 0.21, 2.8, 0.31, "steel");
            box(k * 1.56, 1.38, 0.165, 0.16, 2.76, 0.21, "stripe");
            box(k * 0.79, 1.39, 0.12, 0.07, 2.77, 0.06, "white", [0.94, 0.95, 0.81], 1);
        }
        sign(0, 3.12, 0.025, 1.55, 0.58, "lift", 1, 1);
        light(...p(0, 1.85, 0.49), [2.42, 2.54, 1.86], 8);
        flare(...p(0, 1.5, 0.44), 3.9, [0.52, 0.58, 0.38]);
        return;
    }
    let r = ri(15);
    const way = arrow(ix, iz, nx, nz);
    if (way) {
        liftDirections.push({ x, z, nx, nz, way });
        wallLamp(0, 2.76, cool, [0.97, 1.01, 1.27]);
        return;
    }
    if (
        here(8, 9, 0, 1) ||
        here(3, 9, -1, 0) ||
        here(12, 13, 0, 1) ||
        here(5, 2, -1, 0) ||
        here(15, 15, -1, 0) ||
        r === 0
    ) {
        sign(0, 1.36, 0.004, 2.43, 2.68, "bulk");
        for (let i of [-1, 1]) {
            box(1.32 * i, 1.41, 0.102, 0.18, 2.82, 0.22, "iron");
            panel(1.32 * i, 1.13, 0.216, 0.16, 1.92, "stripe");
        }
        box(0, 2.79, 0.105, 2.84, 0.19, 0.25, "iron");
        sign(0, 1.69, 0.09, 0.89, 0.47, "danger", 1.25);
        wallLamp(0, 3.14, hot, [2.12, 0.197, 0.07]);
        return;
    }
    if (here(8, 16, -1, 0)) r = 4;
    if (here(8, 15, -1, 0)) r = 8;
    if (here(8, 14, -1, 0)) r = 11;
    if (here(7, 16, 1, 0)) r = 7;
    if (here(8, 17, -1, 0)) r = 7;
    if (r < 5) {
        for (let i of [-0.54, 0.54]) pipe(i, (H + 2.18) / 2, 0.09, H - 2.18, 0.049, "steel", true);
        box(0, 1.48, 0.105, 1.82, 1.73, 0.24, "iron");
        panel(0, 1.48, 0.233, 1.78, 1.69, "cabinet");
        box(0.995, 1.58, 0.1, 0.17, 0.41, 0.21, "black");
        for (let i = 0; i < 3; i++)
            panel(
                0.994,
                1.68 - 0.102 * i,
                0.215,
                0.065,
                0.046,
                "white",
                i ? [0.29, 0.12, 0.04] : [1.18, 0.34, 0.02],
                1,
            );
        for (let k of [-1, 1]) pipe(1.45 * k, H / 2, 0.085, H, 0.045, "iron", true);
        if (r === 2) sign(0, 2.86, 0.078, 1.06, 0.48, "power");
    } else if (r < 9) {
        for (let [y, v, m] of [
            [2.94, 0.127, "rust"],
            [2.63, 0.068, "steel"],
            [0.48, 0.077, "iron"],
        ]) {
            pipe(0, y, 0.18, 3.59, v, m);
            for (let i of [-1.61, 1.61]) pipe(i, y, 0.18, 0.084, v + 0.033, "iron");
        }
        for (let k of [-1, 1]) {
            box(k * 1.798, 1.72, 0.172, 0.265, 3.44, 0.354, "iron", 0.77);
            box(k * 1.798, 1.63, 0.366, 0.173, 2.88, 0.04, "black");
        }
        for (let i of [-1.75, 0.98]) box(i, 2.82, 0.092, 0.133, 0.77, 0.123, "black");
        if (r === 7 || r === 5) {
            box(-0.3, 1.43, 0.058, 2.24, 1.34, 0.112, "black");
            panel(-0.3, 1.43, 0.128, 2.12, 1.24, "grate", 0.85);
        }
    } else if (r < 12) {
        sign(
            0,
            1.85,
            0.022,
            1.21,
            0.74,
            "zone" + (iz >= 34 ? "A" : ix > 32 ? "D" : ix > 18 ? "C" : iz > 13 ? "A" : "B"),
            1.2,
        );
    } else if (r === 14) {
        wallLamp(0.85, 2.62, warm, [1.43, 0.72, 0.27]);
        sign(-0.6, 1.54, 0.024, 0.83, 0.51, "danger");
    }
    if (rand() < 0.43) {
        for (let i of [-1, 1]) box(i * 1.84, H / 2, 0.107, 0.24, H, 0.22, "iron", 0.88);
    }
}
function buildCell(i, j) {
    const x = S * (i + 0.5),
        z = S * (j + 0.5);
    const first = quads.length,
        cell = frame(x, z, 0, 1);
    if (hallAt(i, j)) {
        waitingHall(i, j, cell, hallAt(i, j));
        chunks.push({ x, z, first, count: quads.length - first });
        return;
    }
    cell.flat(0, 0, 0, S, S, "stone" + ri(3));
    cell.flat(0, H, 0, S, S, "roof", 0.97);
    for (let [a, b] of [
        [0, 1],
        [1, 0],
        [-1, 0],
        [0, -1],
    ])
        if (!isOpen(i - a, j - b)) side(i, j, a, b);
    const ns = isOpen(i, j + 1) || isOpen(i, j - 1);
    const { p, box, flat, panel, pipe } = ns ? cell : frame(x, z, 1, 0);
    const startHall = i === 8 && j >= 9 && j <= 17;
    const tunnel = ns
        ? !isOpen(i + 1, j) && !isOpen(i - 1, j)
        : !isOpen(i, j + 1) && !isOpen(i, j - 1);
    const arch = (tunnel && ((i + j) % 3 === 0 || startHall)) || (i === 8 && j === 15);
    if (arch) {
        let t = 1.82;
        box(0, H - 0.24, t, 4, 0.48, 0.29, "iron", 0.87, 0, true);
        box(0, H - 0.48, t, 4, 0.094, 0.38, "black", 1, 0, true);
        for (let s of [-1, 1]) {
            box(s * 1.85, 1.75, t, 0.3, 3.5, 0.29, "iron", 0.86, 0, true);
            box(s * 1.85, 1.72, t, 0.22, 3.43, 0.32, "black", 1, 0, true);
            box(s * 1.85, 0.27, t, 0.38, 0.54, 0.41, "steel", 0.67, 0, true);
            if ((i + j) % 2 === 1)
                for (let e of [1, -1]) panel(s * 1.85, 1.36, t + 0.166 * e, 0.216, 1.44, "stripe");
            box(s * 1.73, 3.23, t, 0.51, 0.32, 0.335, "iron", 0.8, 0, true);
        }
    }
    if (tunnel || startHall) {
        for (let a of [-1, 1])
            if (a !== -1 || j < 16 || !startHall) {
                flat(a * 1.39, 0.0031, 0, 0.076, 4, "yellow", 0.78, 0, 0.15, 2);
                for (let k = -1.5; k < 2; k++) flat(a * 1.28, 0.003, k, 0.053, 0.45, "yellow", 0.7);
            }
        if (j % 4 === 2 || (!ns && i % 3 === 0))
            flat(0, 0.006, 1.27, 3.68, 0.31, "grate", 0.83, 0, 3, 0.5);
    }
    pipework(i, j, cell);
    const lamp = startHall
        ? [15, 12, 10].includes(j)
        : i === 7 && j === 16
          ? false
          : (i * 2 + j) % 3 === 0 || (!tunnel && rand() < 0.27);
    if (lamp) {
        let amber = !startHall && (i + 2 * j) % 5 === 2;
        let c = amber ? warm : cool;
        let t = i === 8 && j === 15 ? 0.06 : 0;
        box(0, H - 0.17, t, 2.21, 0.34, 0.52, "iron", 0.48, 0, true);
        box(0, H - 0.356, t, 2.28, 0.076, 0.6, "black", 1, 0, true);
        let flick = (i === 8 && j === 12) || (!startHall && ri(4) === 1);
        for (let a of [-0.153, 0.153]) {
            box(0, H - 0.444, t + a, 1.935, 0.079, 0.086, "white", c, flick ? 2 : 1, true);
            for (let b of [-1.017, 1.017])
                box(b, H - 0.433, t + a, 0.099, 0.118, 0.141, "steel", 0.75, 0, true);
        }
        light(...p(0, 3.042, t), amber ? [2.12, 1.13, 0.45] : [1.23, 1.36, 1.81], 7.7);
        for (let u of [-0.55, 0.54]) flare(...p(u, H - 0.516, t), 1.42, tint(c, 0.206), flick);
    } else if (rand() < 0.28) {
        box(0, H - 0.105, 0, 4, 0.21, 0.24, "iron", 1, 0, true);
    }
    chunks.push({ x, z, first, count: quads.length - first });
}
for (let j = 0; j < D; j++) for (let i = 0; i < W; i++) if (isOpen(i, j)) buildCell(i, j);
// Both plaques and their frames share a draw range, separate from the wall.
for (let board of liftDirections) {
    const { x, z, nx, nz, way } = board,
        { sign } = frame(x, z, nx, nz);
    board.first = quads.length;
    sign(-0.43, 1.79, 0.03, 1.5, 0.81, "lift", 1.22, 0.3);
    sign(0.75, 1.79, 0.03, 0.76, 0.81, way < 0 ? "left" : "right", 1.3, 0.28);
    board.count = quads.length - board.first;
    chunks.push(board);
}
light(8.15 * S, 2, 17 * S, [0.42, 0.42, 0.54], 5);
light(8.85 * S, 1.58, 16.18 * S, [0.19, 0.18, 0.28], 3.6);
