// One continuous connected floor. Coordinates run east and south.
const W = 44,
    D = 40,
    S = 4,
    H = 3.85;
const grid = Array.from({ length: D }, () => new Uint8Array(W));
function room(x, z, u, v) {
    for (let i = z; i <= v; i++) grid[i].fill(1, x, u + 1);
}
function lane(x, z, ...b) {
    for (let i = 0; i < b.length; i += 2) {
        let u = b[i],
            v = b[i + 1];
        if (u !== x && v !== z) throw Error("Non-axial passage");
        room(Math.min(x, u), Math.min(z, v), Math.max(x, u), Math.max(z, v));
        x = u;
        z = v;
    }
}
// Original service tunnels
room(7, 16, 8, 18);
lane(8, 16, 8, 9);
lane(8, 17, 12, 17, 12, 13, 8, 13);
lane(7, 18, 3, 18, 3, 15, 5, 15, 5, 13, 8, 13);
room(2, 12, 3, 13);
lane(5, 13, 3, 13);
lane(3, 12, 3, 9, 1, 9, 1, 6, 5, 6, 5, 10, 8, 10);
lane(5, 8, 3, 8, 3, 9);
lane(8, 10, 11, 10, 11, 7, 8, 7, 8, 4, 5, 4, 5, 6);
lane(12, 15, 15, 15, 15, 11, 14, 11, 14, 7, 11, 7);
room(14, 14, 15, 15);
lane(11, 10, 12, 10, 12, 12);
lane(15, 15, 15, 18, 14, 18);
lane(1, 6, 1, 2, 5, 2, 5, 4);
lane(8, 5, 10, 5, 10, 2, 13, 2, 13, 4, 15, 4, 15, 1);
lane(14, 7, 14, 6, 12, 6, 12, 4, 13, 4);
lane(10, 2, 8, 2, 8, 1);
room(5, 3, 6, 4);
room(8, 6, 9, 7);
// New wings, starting where the original lift was.
lane(
    15,
    1,
    21,
    1,
    21,
    6,
    27,
    6,
    27,
    2,
    36,
    2,
    36,
    9,
    31,
    9,
    31,
    13,
    23,
    13,
    23,
    17,
    18,
    17,
    18,
    23,
    24,
    23,
    24,
    20,
    32,
    20,
    32,
    16,
    39,
    16,
    39,
    27,
    33,
    27,
    33,
    32,
    25,
    32,
    25,
    28,
    16,
    28,
    16,
    35,
    7,
    35,
    7,
    30,
);
lane(18, 1, 18, 5, 19, 5, 19, 9, 24, 9, 24, 10, 22, 10);
lane(21, 3, 24, 3, 24, 1, 25, 1);
lane(27, 6, 29, 6, 29, 4, 32, 4, 32, 6, 34, 6, 34, 2);
lane(36, 4, 40, 4, 40, 1, 42, 1);
lane(36, 7, 40, 7, 40, 12, 37, 12, 37, 9, 36, 9);
lane(31, 9, 28, 9, 28, 10, 26, 10);
lane(31, 11, 34, 11, 34, 14, 38, 14);
lane(23, 13, 18, 13, 18, 11, 17, 11, 17, 8);
lane(23, 16, 28, 16, 28, 18, 30, 18);
lane(20, 17, 20, 20, 22, 20, 22, 21);
lane(18, 21, 13, 21, 13, 24, 8, 24, 8, 21, 5, 21, 5, 24, 2, 24);
lane(24, 23, 24, 25, 28, 25, 28, 23, 30, 23);
lane(32, 20, 32, 23, 36, 23, 36, 19, 34, 19, 34, 16);
lane(39, 19, 41, 19, 41, 14, 42, 14);
lane(39, 25, 41, 25, 41, 29, 39, 29, 39, 32, 37, 32, 37, 27);
lane(33, 32, 35, 32, 35, 36, 29, 36, 29, 32);
lane(33, 28, 30, 28, 30, 26, 32, 26);
lane(25, 30, 22, 30, 22, 34, 19, 34);
lane(16, 28, 12, 28, 12, 31, 10, 31, 10, 27, 6, 27, 6, 26);
lane(16, 35, 18, 35, 18, 37, 11, 37, 11, 35);
lane(7, 35, 5, 35, 5, 37, 2, 37, 2, 32, 4, 32, 4, 29, 2, 29);
room(6, 34, 7, 35);
// Four almost identical waiting halls.
const halls = [
    [22, 6, 1],
    [25, 13, -1],
    [26, 20, 1],
    [18, 28, -1],
];
const areas = grid.map((r) => new Uint8Array(r.length));
halls.forEach(([x, z, dz], index) => {
    let lo = Math.min(z, z + dz);
    room(x, lo, x + 4, lo + 1);
    for (let y = lo; y <= lo + 1; y++) areas[y].fill(index + 1, x, x + 5);
});
const isOpen = (x, z) => !!grid[z]?.[x],
    walk = (x, z) => isOpen(Math.floor(x / S), Math.floor(z / S));
const hallAt = (i, j) => areas[j]?.[i] || 0;
const exitCell = [7, 30],
    liftX = (exitCell[0] + 0.5) * S,
    liftZ = exitCell[1] * S;
const start = { x: 8.12 * S, z: 17.18 * S, yaw: 0.024, pitch: -0.026 };
const directions = [
    [1, 0],
    [0, -1],
    [-1, 0],
    [0, 1],
];
const neighbors = (i, j) => directions.filter(([x, z]) => isOpen(i + x, j + z));
const distance = grid.map((r) => new Int16Array(r.length).fill(-1)),
    queue = [exitCell];
distance[exitCell[1]][exitCell[0]] = 0;
for (let [i, j] of queue)
    for (let [x, z] of neighbors(i, j)) {
        if (distance[j + z][i + x] !== -1) continue;
        distance[j + z][i + x] = distance[j][i] + 1;
        queue.push([i + x, j + z]);
    }
const at = (i, j) => distance[j]?.[i] ?? -1;
// Only give directions where a sign can point at a real, shorter route.
function arrow(i, j, nx, nz) {
    let d = at(i, j);
    if (d <= 1 || hallAt(i, j) || ((i === 7 || i === 8) && j === 16) || (i === 6 && j === 34))
        return 0;
    let n = neighbors(i, j);
    if (n.length === 1) return 0;
    let turn = n.length === 2 && n[0][0] + n[1][0] !== 0 && n[0][1] + n[1][1] !== 0;
    if ((!turn && n.length < 3) || (turn && d % 3 !== 0 && i !== 15)) return 0;
    for (let k of [1, -1]) if (at(i + k * nz, j - k * nx) === d - 1) return k;
    return 0;
}
const lobbyPosters = halls.map(() => []),
    liftDirections = [];
const eyeStyle = [
    null,
    { radius: 9, pupil: 4.5 },
    { radius: 8, pupil: 4 },
    { radius: 10, pupil: 4.5 },
    { radius: 13, pupil: 2.5 },
];
