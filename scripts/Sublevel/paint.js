// Hand-built material atlas. Each layer has a 128 by 128 pixel canvas.
const pixels = [],
    M = {},
    N = 128;
const field = Float32Array.from({ length: 65536 }, () => rand() - 0.5);
function noise(x, y, z = 0) {
    const ix = Math.floor(x),
        iy = Math.floor(y),
        fx = x - ix,
        fy = y - iy;
    const get = (u, v) => field[((u & 255) + ((v & 255) << 8) + z * 173) & 65535];
    return lerp(
        lerp(get(ix, iy), get(ix + 1, iy), fx),
        lerp(get(ix, iy + 1), get(ix + 1, iy + 1), fx),
        fy,
    );
}
function material(name, paint) {
    let c = makeCanvas();
    c.imageSmoothingEnabled = false;
    const rect = (x, y, w, h, col) => {
        c.fillStyle = col;
        c.fillRect(Math.floor(x), Math.floor(y), Math.ceil(w), Math.ceil(h));
    };
    const poly = (pts, col) => {
        c.fillStyle = col;
        c.beginPath();
        for (let [x, y] of pts) c.lineTo(x, y);
        c.closePath();
        c.fill();
    };
    const line = (x, y, u, v, col, w = 1) => {
        c.beginPath();
        c.strokeStyle = col;
        c.lineWidth = w;
        c.moveTo(x, y);
        c.lineTo(u, v);
        c.stroke();
    };
    const bolt = (x, y) => {
        rect(x - 1, y - 1, 3, 3, "#191a19");
        rect(x - 1, y - 1, 2, 2, "#73736a");
        rect(x - 1, y - 1, 1, 1, "#beb7a5");
    };
    const stain = (intensity = 1, wear = 1) => {
        let im = c.getImageData(0, 0, N, N),
            d = im.data,
            t = ri(120);
        for (let y = 0; y < N; y++)
            for (let x = 0; x < N; x++) {
                const i = 4 * (y * N + x);
                if (!d[i + 3]) continue;
                let broad = noise(x / 20, y / 30, t),
                    fine = noise(x / 4, y / 5, t + 2),
                    drip = noise(x / 1.7, y / 26, t + 1);
                let f =
                    (broad * 0.46 + fine * 0.34 + drip * 0.22 + (rand() - 0.5) * 0.37) * intensity;
                let rust =
                    Math.max(
                        0,
                        noise(x / 8, y / 12, t + 7) * 1.6 +
                            fine * 0.6 +
                            drip * 0.4 +
                            (rand() - 0.5) * 0.4 -
                            0.44,
                    ) * wear;
                if (rand() < 0.013 * wear) f -= rand() * 0.55;
                for (let ch = 0; ch < 3; ch++)
                    d[i + ch] = clamp(
                        d[i + ch] * (1 + f) * (1 - rust * 0.9) + rust * [57, 22, 5][ch],
                        0,
                        255,
                    );
            }
        c.putImageData(im, 0, 0);
    };
    function crack(x, y, n) {
        for (let i = 0; i < n; i++) {
            let xx = x + ri(7) - 3,
                yy = y + ri(5);
            line(x, y, xx, yy, "#16171795", 0.86);
            line(x + 1, y, xx + 1, yy, "#eee2ce31", 0.72);
            x = xx;
            y = yy;
        }
    }
    function scuffs(n = 75) {
        for (let k = 0; k < n; k++) {
            let x = ri(128),
                y = ri(128);
            rect(x, y, 1 + ri(3), 1 + ri(2), rand() < 0.6 ? "#231f1a6b" : "#ded5b940");
        }
    }
    paint({ c, rect, poly, line, stain, scuffs, bolt, crack });
    M[name] = pixels.length;
    pixels.push(c.getImageData(0, 0, N, N).data);
}
function concrete({ rect, bolt, crack, stain, scuffs, line }, k) {
    rect(0, 0, 128, 128, ["#a09c8e", "#a4a293", "#8b8c82", "#958f84"][k]);
    for (let x = 0; x < 128; x += 32) {
        rect(x, 0, 1, 108, "#34342d66");
        rect(x + 1, 0, 1, 96, "#fffbe22f");
        for (let y = 14; y < 90; y += 34)
            for (let i of [6, 26]) {
                rect(x + i, y, 2, 2, "#33332e");
                rect(x + i, y + 2, 2, 1, "#e3dac4a0");
            }
    }
    for (let i = 0; i < 130; i++) rect(ri(128), ri(90) - 30, 1 + ri(4), ri(48), "#462f1910");
    for (let i = 0; i < 3; i++) crack(ri(128), ri(72) - 10, 5 + ri(14));
    rect(0, 70, 128, 58, "#444650");
    for (let y = 72; y < 128; y += 8)
        for (let x = -8 * ((y / 8) % 2); x < 128; x += 16) {
            rect(x, y, 16, 8, "#23242b");
            rect(
                x + 1,
                y + 1,
                15,
                7,
                ["#4c5666", "#5e6372", "#535b67", "#5b606c", "#666b74"][ri(5)],
            );
            rect(x + 1, y + 1, 15, 1, "#abb0c153");
            rect(x + 2, y + 2, 2 + ri(6), 1, "#fffde315");
            if (rand() < 0.12) rect(x + 1, y + 1, 4, 3, "#151d1c80");
        }
    rect(0, 68, 128, 3, "#202b29");
    rect(0, 63, 128, 5, "#bd6736");
    rect(0, 62, 128, 1, "#e6b36c");
    rect(0, 57, 128, 2, "#a85a34");
    for (let i = 0; i < 62; i++) rect(ri(128), 58 + ri(10), 1 + ri(4), 1 + ri(2), "#554b396e");
    rect(0, 119, 128, 2, "#15191a");
    rect(0, 121, 128, 1, "#73746b");
    rect(0, 122, 128, 6, "#303430");
    for (let i = 0; i < 65; i++) rect(ri(128), 0, ri(4) + 1, ri(57), "#14100c19");
    for (let i = 0; i < 14; i++) {
        rect(0, i, 128, 1, "rgba(18,15,14," + 0.6 * (1 - i / 14) + ")");
        rect(0, 127 - i, 128, 1, "rgba(14,10,8," + 0.6 * (1 - i / 14) + ")");
    }
    scuffs(195);
    stain(1.08, 1.25);
}
for (let i = 0; i < 4; i++) material("wall" + i, (s) => concrete(s, i));
for (let i = 0; i < 3; i++)
    material("stone" + i, ({ rect, crack, stain, scuffs }) => {
        rect(0, 0, 128, 128, "#232426");
        for (let y = 0; y < 128; y += 32)
            for (let x = 0; x < 128; x += 32) {
                rect(x + 1, y + 1, 31, 31, ["#6d6c65", "#77736a", "#736e65", "#646462"][ri(4)]);
                rect(x + 2, y + 1, 29, 1, "#a5a69b");
                rect(x + 1, y + 2, 1, 28, "#8a8c81");
                rect(x + 1, y + 31, 30, 1, "#454338");
                for (let i = 0; i < 15; i++)
                    rect(x + ri(32), y + ri(32), 1 + ri(2), 1, "#19181569");
                if (rand() < 0.33) crack(x + ri(31), y, 4 + ri(13));
            }
        scuffs(150);
        stain(1.15, 1);
    });
material("roof", ({ rect, bolt, stain }) => {
    rect(0, 0, 128, 128, "#5d5b53");
    for (let x = 0; x < 128; x += 16) {
        rect(x, 0, 2, 128, "#282826");
        rect(x + 2, 0, 1, 128, "#78766b");
        rect(x + 3, 0, 2, 128, "#4c4b42");
    }
    for (let y = 0; y < 128; y += 64) {
        rect(0, y, 128, 3, "#1c1d1b");
        rect(0, y + 3, 128, 3, "#494c49");
        rect(0, y + 6, 128, 1, "#929283");
        for (let x = 6; x < 128; x += 16) bolt(x, y + 4);
    }
    stain(1.28, 1.4);
});
for (let [key, base] of Object.entries({
    iron: "#434849",
    rust: "#a14a27",
    cream: "#ada999",
    steel: "#7e817c",
    black: "#1c1f1f",
    rubber: "#262425",
    yellow: "#e6a340",
    green: "#45685d",
    red: "#a83119",
})) {
    material(key, ({ rect, stain, scuffs }) => {
        rect(0, 0, 128, 128, base);
        stain(0.9, 1.3);
        scuffs(50);
    });
}
material("grate", ({ rect, bolt, stain }) => {
    rect(0, 0, 128, 128, "#101111");
    for (let x = 0; x < 128; x += 4) {
        rect(x, 0, 2, 128, "#4b4e48");
        rect(x, 0, 1, 128, "#76796d");
    }
    for (let y = 0; y < 128; y += 16) {
        rect(0, y, 128, 2, "#434541");
        rect(0, y, 128, 1, "#797e6e");
    }
    for (let x of [0, 123]) {
        rect(x, 0, 5, 128, "#53564e");
        for (let y = 8; y < 128; y += 16) bolt(x + 2, y);
    }
    stain(1.05, 1.3);
});
material("cabinet", ({ rect, bolt, line, stain, scuffs, poly }) => {
    rect(0, 0, 128, 128, "#181d1a");
    for (let x of [2, 65]) {
        rect(x, 1, 61, 125, "#706f75");
        rect(x + 1, 2, 59, 1, "#c5c3aa");
        for (let z of [6, 108])
            for (let i = 0; i < 4; i++) {
                rect(x + 8, z + i * 4, 46, 2, "#1a201e");
                rect(x + 8, z + i * 4 + 2, 46, 1, "#92978b");
            }
        for (let y of [8, 116]) bolt(x + 3, y);
        rect(x + 50, 52, 5, 19, "#222924");
        rect(x + 50, 53, 2, 17, "#b2ad99");
        rect(x + 13, 33, 26, 13, "#222423");
        rect(x + 15, 34, 22, 9, "#c7bea3");
        line(x + 25, 43, x + 30, 35, "#342a23", 2);
        poly(
            [
                [x + 17, 78],
                [x + 37, 78],
                [x + 27, 58],
            ],
            "#211e19",
        );
        poly(
            [
                [x + 20, 76],
                [x + 34, 76],
                [x + 27, 62],
            ],
            "#e4a636",
        );
        poly(
            [
                [x + 28, 65],
                [x + 24, 71],
                [x + 27, 71],
                [x + 26, 75],
                [x + 31, 69],
                [x + 28, 69],
            ],
            "#131512",
        );
    }
    scuffs();
    stain(0.88, 1.25);
});
material("bulk", ({ rect, bolt, stain, scuffs, line }) => {
    rect(0, 0, 128, 128, "#121514");
    for (let x of [2, 65]) {
        rect(x, 1, 61, 127, "#515f5b");
        rect(x, 1, 2, 127, "#8c9183");
        for (let i = 0; i < 4; i++) {
            let u = x + 6 + i * 13;
            rect(u, 9, 10, 108, "#303836");
            rect(u + 1, 11, 9, 106, "#45504c");
            rect(u + 1, 116, 9, 2, "#7a8479");
        }
        for (let y of [3, 86, 119]) {
            rect(x, y, 61, 6, "#383c39");
            rect(x, y, 61, 1, "#868876");
            bolt(x + 6, y + 3);
            bolt(x + 55, y + 3);
        }
    }
    for (let x = 0; x < 128; x += 16) {
        rect(x, 81, 16, 5, "#232420");
        line(x, 87, x + 6, 80, "#c78a3b", 6);
    }
    rect(62, 0, 4, 128, "#131814");
    scuffs(100);
    stain(0.9, 1);
});
material("stripe", ({ rect, poly, stain, scuffs }) => {
    rect(0, 0, 128, 128, "#191b19");
    for (let y = 0; y <= 144; y += 32)
        poly(
            [
                [0, y],
                [128, y - 17],
                [128, y - 1],
                [0, y + 16],
            ],
            "#df9735",
        );
    scuffs(320);
    stain(0.76, 1.1);
});
material("mark", ({ rect, c, scuffs, stain, poly }) => {
    rect(0, 0, 128, 128, "#ad4824");
    rect(3, 2, 122, 124, "#bd562c");
    let col = "#ffe7b5";
    pixelText(c, "SECTOR", 9, 7, 2, col, 5);
    // Two stencil halves leave a bridge through the centre of the letter.
    poly(
        [
            [16, 104],
            [45, 28],
            [48, 25],
            [62, 25],
            [62, 50],
            [51, 78],
            [62, 78],
            [62, 91],
            [46, 91],
            [41, 104],
        ],
        col,
    );
    poly(
        [
            [112, 104],
            [83, 28],
            [80, 25],
            [66, 25],
            [66, 50],
            [77, 78],
            [66, 78],
            [66, 91],
            [82, 91],
            [87, 104],
        ],
        col,
    );
    rect(10, 114, 96, 3, col);
    poly(
        [
            [103, 108],
            [120, 116],
            [103, 123],
        ],
        col,
    );
    for (let j = 0; j < 400; j++) rect(ri(128), ri(128), ri(3) + 1, ri(2) + 1, "#442e1d4e");
    for (let j = 0; j < 85; j++) rect(ri(128), ri(128), 1, ri(20), "#3a322413");
    scuffs(120);
    stain(0.72, 1);
});
function label(key, text, base, ink, scale, bar = false) {
    material(key, ({ rect, c, stain, bolt }) => {
        rect(0, 0, 128, 128, base);
        let w = (text.length * 6 - 1) * scale;
        let y = bar ? 21 : 43;
        c.save();
        c.scale(1, bar ? 1.5 : 2);
        pixelText(c, text, Math.round((128 - w) / 2), Math.floor(y / (bar ? 1.5 : 2)), scale, ink);
        c.restore();
        if (bar) {
            rect(10, 85, 108, 4, ink);
            if (key === "danger") pixelText(c, "KEEP OUT", 17, 99, 2, ink);
            else pixelText(c, "ACCESS", 29, 99, 2, ink);
        }
        for (let x of [5, 122]) for (let y1 of [7, 120]) bolt(x, y1);
        stain(0.44, 0.5);
    });
}
label("lift", "LIFT", "#1b2844", "#ffefd3", 4, true);
label("danger", "DANGER", "#851d12", "#fce4bb", 3, true);
label("power", "POWER", "#252823", "#eeb555", 4, true);
label("end", "EXIT", "#172038", "#ffead2", 4, true);
for (let n of ["A", "B", "C", "D"]) label("zone" + n, "ZONE " + n, "#182221", "#e0c991", 3, true);
for (let left of [false, true])
    material(left ? "left" : "right", ({ rect, poly, stain }) => {
        rect(0, 0, 128, 128, "#212925");
        let pts = [
            [14, 53],
            [77, 53],
            [52, 23],
            [77, 23],
            [115, 64],
            [77, 105],
            [52, 105],
            [77, 75],
            [14, 75],
        ];
        poly(
            pts.map(([x, y]) => [left ? 128 - x : x, y]),
            "#e8bb64",
        );
        stain(0.6, 0.8);
    });
material("film", ({ rect }) => {
    for (let y = 0; y < N; y++)
        for (let x = 0; x < N; x++) {
            let v = Math.floor(
                130 +
                    noise(x / 14, y / 11, 4) * 119 +
                    noise(x / 3, y / 4, 12) * 80 +
                    (rand() - 0.5) * 52,
            );
            rect(x, y, 1, 1, "rgb(" + v + "," + v + "," + v + ")");
        }
});
material("white", ({ rect }) => rect(0, 0, 128, 128, "#ffffff"));
