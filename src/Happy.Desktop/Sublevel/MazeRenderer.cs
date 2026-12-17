using System.Numerics;
using System.Runtime.CompilerServices;
using static System.MathF;

namespace Happy.Desktop;

// CPU rasterizer for the low-resolution scene. Depth and perspective-correct
// texture coordinates are resolved first, so only visible pixels need lighting.
internal sealed partial class MazeRenderer
{
    readonly MazeLevel level;
    readonly List<(float Distance, int Index)> visible = [];
    readonly uint[][] atlas;
    readonly uint[][][] mipmaps;
    readonly float[] density;
    readonly uint[] watching = new uint[128 * 128];
    readonly Surface main,
        mirror;
    public int Width => main.Width;
    public int Height => main.Height;
    public int[] Pixels => main.Colors;
    int lastSecond = -1;
    int tracked = -1;
    float pulse,
        hum;
    MazeCamera camera;
    readonly ParallelOptions workers = new()
    {
        MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 4),
    };

    struct Hit
    {
        public float Inverse;
        public int Face;
        public Vector2 UV;
    }

    sealed class Surface(int width, int height)
    {
        public readonly int Width = width,
            Height = height;
        public readonly Hit[] Hits = new Hit[width * height];
        public readonly int[] Colors = new int[width * height];
        public readonly Vector2 Half = new(width * .5f, height * .5f);
    }

    public MazeRenderer(MazeLevel level, int width, int height)
    {
        this.level = level;
        main = new(width, height);
        mirror = new((width + 1) / 2, (height + 1) / 2);
        atlas = (uint[][])level.Textures.Clone();
        mipmaps = atlas
            .Select(image =>
            {
                uint[][] levels = new uint[8][];
                levels[0] = image;
                for (int mip = 1; mip < levels.Length; mip++)
                {
                    int size = 128 >> mip;
                    var smaller = levels[mip] = new uint[size * size];
                    var previous = levels[mip - 1];
                    for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        int i = (y * size * 2 + x) * 2;
                        smaller[y * size + x] = Pack(
                            (
                                Unpack(previous[i])
                                + Unpack(previous[i + 1])
                                + Unpack(previous[i + 2 * size])
                                + Unpack(previous[i + 2 * size + 1])
                            ) * .25f
                        );
                    }
                }
                return levels;
            })
            .ToArray();
        foreach (int layer in level.Dials)
            atlas[layer] = new uint[128 * 128];
        density = new float[level.Faces.Length];
        for (int i = 0; i < density.Length; i++)
        {
            ref readonly var q = ref level.Faces[i];
            // Estimate texels per world unit along the material axes.
            density[i] =
                128
                * Max(
                    Abs(q.Repeat.X) / Max(.001f, Vector3.Distance(q.A, q.B)),
                    Abs(q.Repeat.Y) / Max(.001f, Vector3.Distance(q.A, q.D))
                );
        }
    }

    public void Draw(MazePlay game, DateTime localTime)
    {
        camera = game.Camera;
        UpdateDials(localTime);
        UpdatePoster(game.Watcher);
        double t = game.Time % 16.7;
        pulse = t is > 6.3 and < 6.39 or > 6.46 and < 6.72 or > 13.12 and < 13.23 ? .14f : .99f;
        hum = .991f + .009f * Sin(5 * (float)game.Time);
        visible.Clear();
        for (int i = 0; i < level.Chunks.Length; i++)
        {
            var chunk = level.Chunks[i];
            var offset = chunk.Center - new Vector2(camera.Position.X, camera.Position.Z);
            float d = offset.LengthSquared();
            if (game.Hidden[i] || d > 36 * 36)
                continue;
            float side = offset.X * camera.Right.X + offset.Y * camera.Right.Z;
            float front = offset.X * camera.Right.Z - offset.Y * camera.Right.X;
            if (front >= -3.3f && Abs(side) < (Max(front, 0) + 4) * 2.35f)
                visible.Add((d, i));
        }
        visible.Sort();
        Render(mirror, -1);
        Render(main, 1);
    }

    void Render(Surface surface, float sign)
    {
        Array.Clear(surface.Hits);
        foreach (var (_, index) in visible)
        {
            var c = level.Chunks[index];
            for (int i = c.First; i < c.First + c.Count; i++)
            {
                ref readonly var face = ref level.Faces[i];
                if (sign < 0 && IsGround(face))
                    continue;
                DrawFace(surface, i, in face, sign);
            }
        }
        Parallel.For(0, (surface.Height + 15) / 16, workers, band =>
            Shade(surface, band * 16, sign)
        );
        foreach (var glow in level.Flares)
            Glow(surface, glow, sign);
    }

    static bool IsGround(in MazeLevel.Quad q) =>
        q.A.Y < .011f && q.B.Y < .011f && q.C.Y < .011f && q.D.Y < .011f;

    const float Near = .041f;

    static int Outcode(Vector3 p) =>
        (p.X < -p.Z ? 1 : 0)
        | (p.X > p.Z ? 2 : 0)
        | (p.Y < -p.Z ? 4 : 0)
        | (p.Y > p.Z ? 8 : 0)
        | (p.Z < Near ? 16 : 0);

    readonly record struct Vertex(Vector3 Point, Vector2 UV);

    readonly record struct Pixel(Vector2 Point, Vector3 Values)
    {
        public static Pixel Project(Vertex v, Vector2 half)
        {
            float inv = 1 / v.Point.Z;
            var pos = new Vector2(v.Point.X, -v.Point.Y);
            return new(half + (half * inv) * pos, new Vector3(v.UV * (128 * inv), inv));
        }
    }

    void DrawFace(Surface s, int id, in MazeLevel.Quad q, float sign)
    {
        var a = camera.Project(q.A, sign);
        var b = camera.Project(q.B, sign);
        var c = camera.Project(q.C, sign);
        var d = camera.Project(q.D, sign);
        if ((Outcode(a) & Outcode(b) & Outcode(c) & Outcode(d)) != 0)
            return;
        Span<Vertex> source = stackalloc Vertex[4];
        source[0] = new(a, default);
        source[1] = new(b, new(q.Repeat.X, 0));
        source[2] = new(c, q.Repeat);
        source[3] = new(d, new(0, q.Repeat.Y));
        Span<Pixel> corners = stackalloc Pixel[6];
        int count = 0;
        var prev = source[3];
        foreach (var v in source)
        {
            if ((v.Point.Z >= Near) != (prev.Point.Z >= Near))
            {
                float t = (Near - prev.Point.Z) / (v.Point.Z - prev.Point.Z);
                var cut = Vector3.Lerp(prev.Point, v.Point, t);
                cut.Z = Near;
                corners[count++] = Pixel.Project(new(cut, Vector2.Lerp(prev.UV, v.UV, t)), s.Half);
            }
            if (v.Point.Z >= Near)
                corners[count++] = Pixel.Project(v, s.Half);
            prev = v;
        }
        for (int i = 2; i < count; i++)
            Triangle(s, id, corners[0], corners[i - 1], corners[i]);
    }

    // Interpolate (u/z,v/z,1/z) across a scan line. Half-open edges give
    // neighboring triangles the same pixel boundary, including near clips.
    static void Triangle(Surface s, int id, Pixel a, Pixel b, Pixel c)
    {
        if (a.Point.Y > b.Point.Y)
            (a, b) = (b, a);
        if (b.Point.Y > c.Point.Y)
            (b, c) = (c, b);
        if (a.Point.Y > b.Point.Y)
            (a, b) = (b, a);
        int top = Math.Max(0, (int)Ceiling(a.Point.Y - .5f));
        int bottom = Math.Min(s.Height, (int)Ceiling(c.Point.Y - .5f));
        if (top >= bottom)
            return;
        var ab = b.Point - a.Point;
        var ac = c.Point - a.Point;
        var bc = c.Point - b.Point;
        float area = ab.X * ac.Y - ac.X * ab.Y;
        if (Abs(area) < .0001f)
            return;
        var dx = ((b.Values - a.Values) * ac.Y - (c.Values - a.Values) * ab.Y) / area;
        var dy = (c.Values - a.Values) / ac.Y;
        float slope = ac.X / ac.Y,
            upper = ab.Y > 0 ? ab.X / ab.Y : 0,
            lower = bc.Y > 0 ? bc.X / bc.Y : 0;
        for (int y = top; y < bottom; y++)
        {
            float row = y + .5f;
            float left = a.Point.X + (row - a.Point.Y) * slope;
            float right =
                row < b.Point.Y
                    ? a.Point.X + (row - a.Point.Y) * upper
                    : b.Point.X + (row - b.Point.Y) * lower;
            int from = Math.Max(0, (int)Ceiling(Min(left, right) - .5f));
            int to = Math.Min(s.Width, (int)Ceiling(Max(left, right) - .5f));
            if (from >= to)
                continue;
            var v = a.Values + dy * (row - a.Point.Y) + dx * (from + .5f - left);
            int stop = y * s.Width + to;
            for (int j = y * s.Width + from; j < stop; j++, v += dx)
            {
                ref var hit = ref s.Hits[j];
                if (v.Z <= hit.Inverse)
                    continue;
                hit.Inverse = v.Z;
                hit.Face = id;
                hit.UV = new Vector2(v.X, v.Y);
            }
        }
    }

    static readonly Vector3 Mist = new(18.87f, 17.85f, 29.325f);
    static readonly Vector3 Torch = new(.205f, .19f, .228f);
    static readonly Vector3 Flash = new(34, 3.2f, 50);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector3 Unpack(uint v) => new(v & 255, (v >> 8) & 255, (v >> 16) & 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Bgr(Vector3 c)
    {
        c = Vector3.Clamp(c, Vector3.Zero, new(255));
        return (int)c.X << 16 | (int)c.Y << 8 | (int)c.Z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector3 Rgb(int value) => new((value >> 16) & 255, (value >> 8) & 255, value & 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Smooth(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    Vector3 Light(Vector3 point)
    {
        int w = level.LightWidth,
            plane = w * level.LightDepth;
        var pos =
            point
                * new Vector3(
                    w / (level.Width * level.Tile),
                    level.LightHeight / level.Height,
                    level.LightDepth / (level.Depth * level.Tile)
                )
            - new Vector3(.5f);
        pos = Vector3.Clamp(
            pos,
            Vector3.Zero,
            new(w - 1.001f, level.LightHeight - 1.001f, level.LightDepth - 1.001f)
        );
        int i = (int)pos.X,
            j = (int)pos.Y,
            k = (int)pos.Z;
        var f = pos - new Vector3(i, j, k);
        int idx = i + j * plane + k * w;
        var v = level.Volume;
        Vector3 Slice(int n) =>
            Vector3.Lerp(
                Vector3.Lerp(Unpack(v[n]), Unpack(v[n + 1]), f.X),
                Vector3.Lerp(Unpack(v[n + w]), Unpack(v[n + w + 1]), f.X),
                f.Z
            );
        return Vector3.Lerp(Slice(idx), Slice(idx + plane), f.Y) * (1f / 80);
    }

    void Shade(Surface s, int first, float sign)
    {
        float size = 1 / (s.Half.X * camera.Scale.X);
        var film = atlas[level.Film];
        var axisX = camera.Right / (s.Half.X * camera.Scale.X);
        var axisY = camera.Up / (s.Half.Y * camera.Scale.Y);
        for (int y = first; y < Math.Min(s.Height, first + 16); y++)
        {
            var row = camera.Forward + (s.Half.Y - y - .5f) * axisY;
            for (int x = 0; x < s.Width; x++)
            {
                int n = y * s.Width + x;
                ref readonly var hit = ref s.Hits[n];
                if (hit.Inverse <= 0)
                {
                    s.Colors[n] = 0x0e0c17;
                    continue;
                }
                float depth = 1 / hit.Inverse;
                var delta = (row + axisX * (x + .5f - s.Half.X)) * depth;
                var p = camera.Position + delta;
                p.Y *= sign;
                delta.Y = p.Y - camera.Position.Y;
                float distance = delta.Length();
                float fog = Exp(-.022f * distance - .0013f * distance * distance);
                ref readonly var face = ref level.Faces[hit.Face];
                Vector2 uv = hit.UV * depth;
                int layer = (int)face.Layer;
                int u = (int)Floor(uv.X) & 127,
                    v = (int)Floor(uv.Y) & 127;
                float footprint = density[hit.Face] * depth * size;
                Vector3 paint;
                if (tracked == hit.Face)
                    paint = Unpack(watching[u + (v << 7)]);
                else if (footprint < 1 || atlas[layer] != level.Textures[layer])
                    paint = Unpack(atlas[layer][u + (v << 7)]);
                else
                {
                    float lod = Min(6.99f, Log2(footprint));
                    int a = (int)lod,
                        b = a + 1;
                    var maps = mipmaps[layer];
                    paint = Vector3.Lerp(
                        Unpack(maps[a][(u >> a) + ((v >> a) << (7 - a))]),
                        Unpack(maps[b][(u >> b) + ((v >> b) << (7 - b))]),
                        lod - a
                    );
                }
                var baseColor = paint * face.Tint;
                bool ground = p.Y < .011f;
                float shift = .11f / Max(distance, .01f);
                var light = Light(new(p.X - delta.X * shift, p.Y, p.Z - delta.Z * shift));
                float flash = 1 - (1 - pulse) * Max(0, 1 - Vector3.Distance(p, Flash) * .172f);
                light = light * (flash * hum) + Torch / (1 + distance * distance * .21f);
                if (!ground)
                    light *= .74f + .26f * Smooth(p.Y / .45f) * Smooth((level.Height - p.Y) / .64f);
                var col =
                    baseColor
                    * Vector3.Lerp(
                        light,
                        new(face.Emission > 1.5f ? pulse : 1),
                        Min(face.Emission, 1)
                    );
                if (ground && sign > 0)
                {
                    float rough = Film(film, p, .243f),
                        coarse = Film(film, p, .112f);
                    float wet = Smooth((coarse * .69f + rough * .31f - .29f) / .41f);
                    int rx = Math.Clamp(
                        (int)((x + .5f) * .5f + (rough - .5f) * .013f * mirror.Width),
                        0,
                        mirror.Width - 1
                    );
                    int ry = Math.Clamp(
                        (int)(
                            (y + .5f) * .5f
                            - ((rough - .5f) * 1.75f + coarse - .5f) * .022f * mirror.Height
                        ),
                        0,
                        mirror.Height - 1
                    );
                    var reflected = Rgb(mirror.Colors[rx + mirror.Width * ry]);
                    col =
                        col * (.94f - .18f * wet)
                        + reflected * ((.052f + .39f * wet) * (1.22f - Abs(delta.Y) / distance));
                }
                s.Colors[n] = Bgr(Vector3.Lerp(Mist, col, fog) * 1.07f - new Vector3(5.1f));
            }
        }
    }

    static float Film(uint[] map, Vector3 p, float scale) =>
        (map[((int)(p.X * 128 * scale) & 127) + (((int)(p.Z * 128 * scale) & 127) << 7)] & 255)
        / 255f;

    void Glow(Surface s, MazeLevel.Flare glow, float sign)
    {
        var p = camera.Project(glow.Position, sign);
        if (p.Z <= Near || p.Z > 36)
            return;
        float inv = 1 / p.Z;
        var center = s.Half + new Vector2(p.X, -p.Y) * inv * s.Half;
        float radius = glow.Size * inv * s.Half.X * camera.Scale.X;
        float dist = Vector3.Distance(glow.Position, camera.Position);
        var color =
            glow.Color
            * (255 * Exp(-.022f * dist - .0013f * dist * dist) * (glow.Flicker ? pulse : 1));
        int x0 = Math.Max(0, (int)(center.X - radius)),
            x1 = Math.Min(s.Width, (int)(center.X + radius + 1));
        int y0 = Math.Max(0, (int)(center.Y - radius)),
            y1 = Math.Min(s.Height, (int)(center.Y + radius + 1));
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            int n = x + y * s.Width;
            if (s.Hits[n].Inverse >= inv)
                continue;
            float k = 1 - Vector2.Distance(new(x + .5f, y + .5f), center) / radius;
            if (k > 0)
                s.Colors[n] = Bgr(Rgb(s.Colors[n]) + color * (k * k * k + .12f * k));
        }
    }
}
