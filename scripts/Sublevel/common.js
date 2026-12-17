const PI = Math.PI,
    TAU = 2 * PI,
    clamp = (x, a, b) => Math.min(b, Math.max(a, x)),
    lerp = (a, b, t) => a + (b - a) * t;
let seed = 679831;
function rand() {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return seed / 4294967296;
}
function ri(n) {
    return Math.floor(n * rand());
}
const letters = {
    i: "04000c0404040e",
    n: "00001619111111",
    c: "00000f1010100f",
    o: "00000e1111110e",
    r: "00001619101010",
    p: "00001e1111111e1010",
    a: "00000e010f110f",
    t: "08081e08080906",
    e: "00000e111f100e",
    d: "01010f1111110f",
    A: "0e11111f111111",
    B: "1e11111e11111e",
    C: "0f10101010100f",
    D: "1e11111111111e",
    E: "1f10101e10101f",
    F: "1f10101e101010",
    G: "0f10101311110f",
    H: "1111111f111111",
    I: "0e04040404040e",
    J: "0702020212120c",
    K: "11121418141211",
    L: "1010101010101f",
    M: "111b1515111111",
    N: "11191515131111",
    O: "0e11111111110e",
    P: "1e11111e101010",
    Q: "0e11111115120d",
    R: "1e11111e141211",
    S: "0f10100e01011e",
    T: "1f040404040404",
    U: "1111111111110e",
    V: "11111111110a04",
    W: "11111115151b11",
    X: "11110a040a1111",
    Y: "11110a04040404",
    Z: "1f01020408101f",
    0: "0e11131519110e",
    1: "040c040404040e",
    2: "1e01010e10101f",
    3: "1e01010e01011e",
    4: "02060a121f0202",
    5: "1f10101e01011e",
    6: "0e10101e11110e",
    7: "1f010204040808",
    8: "0e11110e11110e",
    9: "0e11110f01010e",
    "-": "0000001f000000",
    ".": "00000000000c0c",
    "/": "01010204081010",
    "+": "0004041f040400",
    ":": "00040400040400",
};
function pixelText(c, s, x, y, k, color, space = 1) {
    c.fillStyle = color;
    for (let a of s) {
        let h = letters[a];
        if (h)
            for (let row = 0; row < h.length / 2; row++) {
                let m = parseInt(h.slice(2 * row, 2 * row + 2), 16);
                for (let j = 0; j < 5; j++)
                    if (m & (16 >> j)) c.fillRect(x + j * k, y + row * k, k, k);
            }
        x += k * (5 + space);
    }
}
function makeCanvas(n = 128, h = n) {
    let c = document.createElement("canvas");
    c.width = n;
    c.height = h;
    return c.getContext("2d", { willReadFrequently: true });
}
