// Little-endian geometry, texture and lighting data. Keep in sync with MazeLevel.Read.
async function exportLevel() {
    if (new Uint8Array(new Uint32Array([1]).buffer)[0] !== 1) throw Error("Requires little endian");
    const parts = [];
    const ints = (...a) => parts.push(new Int32Array(a));
    const floats = (...a) => parts.push(new Float32Array(a));
    ints(1, W, D);
    floats(S, H, start.x, start.z, start.yaw, start.pitch, liftX, liftZ);
    for (let j = 0; j < D; j++) parts.push(grid[j].map((tile, i) => (tile ? hallAt(i, j) : 255)));
    ints(Object.keys(letters).length);
    for (const [key, bitmap] of Object.entries(letters)) {
        ints(key.charCodeAt(0));
        parts.push(
            new Uint8Array(
                bitmap
                    .match(/../g)
                    .map((hex) => parseInt(hex, 16))
                    .slice(0, 7),
            ),
        );
    }
    ints(pixels.length, M.film, M.dial1, M.dial2, M.dial3, M.dial4);
    parts.push(...pixels);
    const volume = bake();
    ints(volume.w, volume.h, volume.d);
    parts.push(volume.out);
    ints(quads.length);
    parts.push(Float32Array.from(quads.flat()));
    ints(chunks.length);
    for (const c of chunks) {
        floats(c.x, c.z);
        ints(c.first, c.count, c.way ? 1 : 0);
    }
    ints(benches.length);
    for (const b of benches) floats(b.x, b.z, b.w, b.d);
    const faces = lobbyPosters.flat();
    ints(faces.length);
    for (const p of faces) {
        ints(p.first, p.stage);
        floats(
            p.x,
            p.y,
            p.z,
            p.nx,
            p.nz,
            eyeStyle[p.stage].radius,
            eyeStyle[p.stage].pupil,
            ...p.corners.flat(),
        );
    }
    ints(glows.length);
    for (const g of glows) floats(g.x, g.y, g.z, g.r, ...g.col, g.flick);
    const lamps = lights.filter((l) => l.y > 3 && l.color[2] > 1);
    ints(lamps.length);
    for (const l of lamps) floats(l.x, l.z);
    return new Response(new Blob(parts).stream().pipeThrough(new CompressionStream("gzip"))).blob();
}
document.querySelector("button").onclick = async () => {
    const a = document.createElement("a");
    a.href = URL.createObjectURL(await exportLevel());
    a.download = "Level.gz";
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 3000);
};
