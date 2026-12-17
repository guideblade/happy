// The same waiting room recurs with a slightly different memory of daylight.
material("paper", ({ rect, stain }) => {
    rect(0, 0, 128, 128, "#d8cbb8");
    for (let x = 0; x < 128; x += 16) {
        rect(x, 0, 1, 128, "#ada492");
        rect(x + 1, 0, 1, 128, "#f3e5cf");
    }
    rect(0, 86, 128, 42, "#866257");
    rect(0, 86, 128, 2, "#603525");
    for (let y of [75, 79]) rect(0, y, 128, 2, "#b16839");
    rect(0, 122, 128, 6, "#493c34");
    stain(0.38, 0.41);
});
material("carpet", ({ rect, stain }) => {
    rect(0, 0, 128, 128, "#645365");
    for (let j = 0; j < 128; j += 16)
        for (let i = 0; i < 128; i += 16) {
            rect(i, j, 14, 14, "#56485b");
            rect(i + 2, j + 2, 10, 10, "#685469");
            rect(i + 4, j + 4, 6, 6, "#514455");
            rect(i + 6, j + 6, 2, 2, "#a67356");
        }
    stain(0.9, 0.55);
});
material("acoustic", ({ rect, stain }) => {
    rect(0, 0, 128, 128, "#888179");
    for (let x = 0; x < 128; x += 32)
        for (let y = 0; y < 128; y += 32) {
            rect(x + 1, y + 1, 30, 30, "#d1caba");
            rect(x + 1, y + 1, 30, 1, "#4f4b47");
            for (let i = 0; i < 58; i++) rect(x + ri(30), y + ri(30), 1, 1, "#6a625b85");
        }
    stain(0.37, 0.23);
});
function disc(c, x, y, r, col) {
    c.fillStyle = col;
    c.beginPath();
    c.arc(x, y, r, 0, TAU);
    c.fill();
}
for (let stage = 1; stage <= 4; stage++) {
    material("window" + stage, ({ rect, c }) => {
        let night = stage === 4;
        for (let y = 0; y < 128; y++)
            for (let x = 0; x < 128; x++) {
                let h = stage === 3 ? 127 - y : y,
                    u = h / 100;
                let cloud =
                    noise(x / 18, h / 8, 43) +
                    0.51 * noise(x / 8, h / 4, 13) +
                    0.21 * noise(x / 2, h / 2, 24);
                let sky = [77 + u * 176, 124 + u * 101, 200 + u * 2];
                if (cloud > 0.105) sky = cloud > 0.185 ? [255, 248, 225] : [194, 201, 220];
                let m = Math.sin(x / 20) * 4 + Math.sin(x / 13) * 2;
                if (h > 91 + m) sky = [116, 132, 158];
                if (h > 98 - m * 0.88) sky = [83, 88, 108];
                if (h > 108 + m * 0.73) sky = [66, 67, 81];
                if (h > 118 + noise(x / 7, 9, 9) * 9) sky = [55, 41, 51];
                let k = night ? 0.102 : 1;
                rect(
                    x,
                    y,
                    1,
                    1,
                    "rgb(" + sky.map((v) => Math.min(255, Math.round(v * k))).join(",") + ")",
                );
            }
        disc(c, 81, 36, 12, night ? "#efe0bb" : "#fff6c2");
        for (let x = 0; x < 128; x += 4) rect(x, 0, 1, 128, "#372c4415");
        for (let y = 0; y < 128; y += 2) rect(0, y, 128, 1, "#1d132b10");
    });
    material("poster" + stage, ({ c, rect, stain }) => {
        let ink = "#201e2e",
            cream = "#fff1cb";
        rect(0, 0, 128, 128, ink);
        rect(3, 3, 122, 122, "#b64c25");
        rect(6, 6, 116, 116, "#dd652b");
        for (let j = 0; j < 5; j++) rect(6, 57 + j * 7, 116, 3, ink);
        disc(c, 64, 54, 42, ink);
        disc(c, 64, 54, 39, "#ffd267");
        for (let i of [-1, 1]) {
            const x = 64 + i * 15;
            const { radius, pupil } = eyeStyle[stage];
            disc(c, x, 47, radius + 1, ink);
            disc(c, x, 47, radius, cream);
            disc(c, x + (stage === 2 ? 2 : 0), 47, pupil, ink);
            if (stage === 3) rect(x, 44, 2, 2, cream);
        }
        c.strokeStyle = ink;
        c.lineWidth = stage === 4 ? 2 : 4;
        c.beginPath();
        c.moveTo(40, 62);
        c.quadraticCurveTo(64, stage === 4 ? 69 : 92, 88, 62);
        c.stroke();
        rect(7, 96, 114, 21, ink);
        pixelText(c, "WELCOME BACK", 17, 103, 1, cream, 3);
        stain(0.27, 0.17);
    });
    material("dial" + stage, ({ c, rect, line, stain }) => {
        rect(0, 0, 128, 128, "#28262d");
        disc(c, 64, 64, 60, "#93725d");
        disc(c, 64, 64, 56, "#eee1bd");
        for (let i = 0; i < 60; i++) {
            let a = (i * TAU) / 60,
                s = Math.sin(a),
                v = Math.cos(a),
                r = i % 5 ? 49 : 43;
            line(64 + r * s, 64 + r * v, 64 + 53 * s, 64 + 53 * v, "#241e27", i % 5 ? 1 : 4);
        }
        stain(0.22, 0.16);
    });
}
label("lobby", "LOBBY", "#392730", "#ffeac9", 4, false);
// Keep the small second line readable at the doorway's wide aspect ratio.
material("company", ({ c, rect, bolt }) => {
    const ink = "#fff1d8";
    rect(0, 0, 128, 128, "#1b2844");
    for (let u of [4, 123]) for (let v of [6, 121]) bolt(u, v);
    c.save();
    c.translate(15, 11);
    c.scale(3, 7);
    pixelText(c, "HAPPY", 0, 0, 1, ink, 2);
    c.restore();
    rect(10, 70, 108, 4, ink);
    c.save();
    c.translate(11, 79);
    c.scale(1.5, 4.5);
    pixelText(c, "incorporated", 0, 0, 1, ink);
    c.restore();
    for (let v = 0; v < 128; v++)
        for (let u = 0; u < 128; u++) {
            const wear = noise(u / 4, v / 5, 29) + noise(u, v, 31);
            if (wear > 0.31) rect(u, v, 1, 1, "#301e1c2b");
            else if (wear < -0.48) rect(u, v, 1, 1, "#fff2dc16");
        }
});
const benches = [];
function waitingHall(i, j, cell, stage) {
    let [startX, row, dir] = halls[stage - 1],
        index = i - startX,
        x = (i + 0.5) * S,
        z = (j + 0.5) * S;
    const night = stage === 4;
    cell.flat(0, 0, 0, 4, 4, "carpet", 0.83);
    cell.flat(0, H, 0, 4, 4, "acoustic", 0.74);
    let lamp = night ? [1.04, 0.89, 0.68] : [1.1, 1.04, 0.98];
    cell.box(0, H - 0.066, 0, 2.1, 0.12, 1.05, "steel", 0.9, 0, true);
    for (let side of [-1, 1]) cell.flat(side * 0.502, H - 0.131, 0, 0.93, 0.91, "white", lamp, 1);
    light(x, 3.28, z, night ? [1.13, 0.93, 0.82] : [1.49, 1.33, 1.23], 6.5);
    for (let [nx, nz] of directions) {
        let a = i - nx,
            b = j - nz;
        if (hallAt(a, b)) continue;
        let wall = frame(x - 2 * nx, z - 2 * nz, nx, nz);
        let { panel, box, sign, p } = wall;
        function poster(height, depth, size, shade, lit) {
            const first = sign(0, height, depth, size, size, "poster" + stage, shade, lit);
            const [x, y, z] = p(0, height + (size * (64 - 47)) / 128, depth + 0.081);
            const r = size / 2 + 0.04;
            const corners = [
                [-r, -r],
                [r, -r],
                [r, r],
                [-r, r],
            ].map(([u, v]) => p(u, height + v, depth + 0.081));
            lobbyPosters[stage - 1].push({ first, x, y, z, nx, nz, stage, corners });
        }
        if (isOpen(a, b)) {
            for (let k of [-1, 1]) box(1.91 * k, 1.52, 0, 0.18, 3.04, 0.24, "iron", 1, 0, true);
            box(0, 3.45, 0, 4, 0.81, 0.34, "iron", 1, 0, true);
            if (at(a, b) < at(i, j)) panel(0, 3.45, 0.18, 1.51, 0.63, "company", 1, 0.73);
            else panel(0, 3.45, 0.18, 1.28, 0.54, "lobby", 1, 0.69);
            panel(0, 3.45, -0.18, 1.28, 0.54, "lobby", 1, 0.69, -1);
            continue;
        }
        panel(0, H / 2, 0, S, H, "paper", 0.91);
        box(0, 0.093, 0.033, 4, 0.186, 0.077, "iron");
        if (nz === dir) {
            box(0, 2.01, 0.045, 3.68, 2.43, 0.09, "black");
            panel(0, 2.01, 0.104, 3.54, 2.31, "window" + stage, 1, 1);
            for (let k of [-1, 1]) box(k * 0.6, 2.01, 0.139, 0.064, 2.4, 0.066, "iron");
            box(0, 2.61, 0.156, 3.64, 0.056, 0.075, "iron");
            box(0, 0.808, 0.15, 3.89, 0.105, 0.29, "cream");
            for (let k = 0; k < 4; k++)
                box(0, 3.11 - k * 0.07, 0.167, 3.61, 0.036, 0.129, "cream", 0.82);
            if (!night) light(...p(0, 2.08, 0.82), [0.54, 0.66, 0.86], 5.7);
        } else if (nz === -dir) {
            if (index % 2 === 1) poster(2.36, 0.06, 1.62, 1.18, 0.54);
            else sign(0, 2.44, 0.06, 0.89, 0.89, "dial" + stage, 1.08, 0.42);
            if (night && index !== 2) continue;
            let seats = night ? [0] : [-1.23, -0.41, 0.41, 1.23];
            let width = seats.length * 0.82;
            const [bx, , bz] = p(0, 0, 0.465);
            benches.push({ x: bx, z: bz, w: width * 0.5, d: 0.37 });
            box(0, 0.39, 0.46, width, 0.121, 0.135, "iron", 1, 0, true);
            for (let seat of seats) {
                let mat = stage === 3 ? "cream" : "rust";
                box(seat, 0.51, 0.49, 0.751, 0.117, 0.662, mat, 1.15, 0, true);
                box(seat, 0.87, 0.228, 0.751, 0.703, 0.136, mat, 1.27, 0, true);
                box(seat, 1.21, 0.223, 0.69, 0.07, 0.139, mat, 1.23, 0, true);
                for (let k of [-1, 1])
                    box(seat + k * 0.344, 0.708, 0.52, 0.052, 0.074, 0.538, "iron", 1, 0, true);
                box(seat, 0.21, 0.451, 0.099, 0.411, 0.099, "iron", 1, 0, true);
                box(seat, 0.046, 0.453, 0.118, 0.079, 0.545, "steel", 1, 0, true);
            }
        } else {
            poster(1.858, 0.04, 2.34, 1.15, 0.72);
            wall.wallLamp(0, 3.34, [1.31, 0.99, 0.62], [1, 0.58, 0.38]);
        }
    }
}
