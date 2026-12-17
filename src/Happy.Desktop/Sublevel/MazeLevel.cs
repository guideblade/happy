using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Happy.Desktop;

// scripts/Sublevel exports the original procedural art. Only this data is in the app.
internal sealed class MazeLevel
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Quad
    {
        public Vector3 A,
            B,
            C,
            D;
        public Vector2 Repeat;
        public float Layer;
        public Vector3 Tint;
        public float Emission;
    }

    internal readonly record struct Chunk(Vector2 Center, int First, int Count, bool Sign);

    internal readonly record struct Bench(Vector2 Center, Vector2 Half);

    internal sealed record Poster(
        int First,
        int Hall,
        Vector3 Eyes,
        Vector2 Normal,
        float Radius,
        float Pupil,
        Vector3[] Corners
    );

    internal readonly record struct Flare(
        Vector3 Position,
        float Size,
        Vector3 Color,
        bool Flicker
    );

    public readonly int Width,
        Depth,
        LightWidth,
        LightDepth,
        LightHeight,
        Film;
    public readonly float Tile,
        Height;
    public readonly Vector2 Start,
        Lift,
        Angles;
    public readonly byte[] Cells;
    public readonly Dictionary<char, byte[]> Font = [];
    public readonly int[] Dials;
    public readonly uint[][] Textures;
    public readonly uint[] Volume;
    public readonly Quad[] Faces;
    public readonly Chunk[] Chunks;
    public readonly Bench[] Benches;
    public readonly Poster[] Posters;
    public readonly Flare[] Flares;
    public readonly Vector2[] Lamps;

    public static MazeLevel Load()
    {
        using var resource = typeof(MazeLevel).Assembly.GetManifestResourceStream(
            "Sublevel.Level.gz"
        ) ?? throw new InvalidDataException("Missing level");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var reader = new BinaryReader(gzip);
        return new MazeLevel(reader);
    }

    MazeLevel(BinaryReader reader)
    {
        int I() => reader.ReadInt32();
        float F() => reader.ReadSingle();
        Vector2 Pair() => new(F(), F());
        Vector3 Triple() => new(F(), F(), F());
        T[] Data<T>(int count)
            where T : unmanaged
        {
            var items = new T[count];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(items.AsSpan()));
            return items;
        }
        T[] ListOf<T>(Func<T> item)
        {
            var items = new T[I()];
            for (int i = 0; i < items.Length; i++)
                items[i] = item();
            return items;
        }

        if (I() != 1)
            throw new InvalidDataException("Unknown level format");
        Width = I();
        Depth = I();
        Tile = F();
        Height = F();
        Start = Pair();
        Angles = Pair();
        Lift = Pair();
        Cells = Data<byte>(Width * Depth);
        int glyphs = I();
        for (int i = 0; i < glyphs; i++)
            Font.Add((char)I(), Data<byte>(7));
        int layers = I();
        Film = I();
        Dials = Data<int>(4);
        Textures = new uint[layers][];
        for (int i = 0; i < layers; i++)
            Textures[i] = Data<uint>(128 * 128);
        LightWidth = I();
        LightDepth = I();
        LightHeight = I();
        Volume = Data<uint>(LightWidth * LightDepth * LightHeight);
        Faces = Data<Quad>(I());
        Chunks = ListOf(() => new Chunk(Pair(), I(), I(), I() != 0));
        Benches = ListOf(() => new Bench(Pair(), Pair()));
        Posters = ListOf(() => new Poster(I(), I(), Triple(), Pair(), F(), F(), Data<Vector3>(4)));
        Flares = ListOf(() => new Flare(Triple(), F(), Triple(), F() != 0));
        Lamps = ListOf(Pair);
        if (reader.BaseStream.ReadByte() != -1)
            throw new InvalidDataException("Unexpected level data");
    }

    public int Area(Vector2 pos)
    {
        int x = (int)MathF.Floor(pos.X / Tile),
            z = (int)MathF.Floor(pos.Y / Tile);
        return (uint)x < Width && (uint)z < Depth ? Cells[x + z * Width] : 255;
    }

    public bool Fits(Vector2 pos)
    {
        const float r = .355f;
        if (
            Area(pos + new Vector2(r, r)) == 255
            || Area(pos + new Vector2(-r, r)) == 255
            || Area(pos + new Vector2(r, -r)) == 255
            || Area(pos - new Vector2(r, r)) == 255
        )
            return false;
        foreach (var b in Benches)
        {
            var d = Vector2.Abs(pos - b.Center) - b.Half;
            if (d.X < r && d.Y < r)
                return false;
        }
        return true;
    }
}
