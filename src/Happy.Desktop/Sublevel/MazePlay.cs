using System.Numerics;

namespace Happy.Desktop;

[Flags]
internal enum MazeKeys
{
    None = 0,
    Forward = 1,
    Back = 2,
    Left = 4,
    Right = 8,
    TurnLeft = 16,
    TurnRight = 32,
    Sprint = 64,
}

internal readonly record struct MazeCamera(
    Vector3 Position,
    Vector3 Right,
    Vector3 Up,
    Vector3 Forward,
    Vector2 Scale
)
{
    public static MazeCamera Create(Vector3 position, float yaw, float pitch, float aspect)
    {
        var (sn, cs) = MathF.SinCos(yaw);
        var (sp, cp) = MathF.SinCos(pitch);
        var f = Math.Clamp(.569f * aspect, .67f, 1.36f);
        return new(
            position,
            new(cs, 0, sn),
            new(-sn * sp, cp, cs * sp),
            new(sn * cp, sp, -cs * cp),
            new(1 / f, aspect / f)
        );
    }

    public Vector3 Project(Vector3 pt, float mirror = 1)
    {
        pt.Y *= mirror;
        var v = pt - Position;
        return new(
            Vector3.Dot(v, Right) * Scale.X,
            Vector3.Dot(v, Up) * Scale.Y,
            Vector3.Dot(v, Forward)
        );
    }

    // Only discard a whole poster if it lies outside a common view plane.
    // Allow for edges of the frame and distortion of the floor reflection.
    public bool InView(MazeLevel.Poster poster)
    {
        for (int pass = 0; pass <= 1; pass++)
        {
            int outside = 15;
            foreach (var corner in poster.Corners)
            {
                var q = Project(corner, pass == 0 ? 1 : -1);
                float z = q.Z * (pass == 0 ? 1.01f : 1.08f);
                outside &=
                    (q.X < -z ? 1 : 0) | (q.X > z ? 2 : 0) | (q.Y < -z ? 4 : 0) | (q.Y > z ? 8 : 0);
            }
            if (outside == 0)
                return true;
        }
        return false;
    }
}

internal sealed class MazePlay
{
    readonly Random random;
    readonly bool[] enabled = new bool[5];
    readonly MazeLevel.Poster?[] targets = new MazeLevel.Poster?[5];
    public readonly MazeLevel Level;
    public readonly bool[] Hidden;
    public Vector2 Position { get; private set; }
    public int Hall { get; private set; }
    public MazeLevel.Poster? Watcher { get; private set; }
    public float Steps { get; private set; }
    public double Time { get; private set; }
    public int Seconds => Math.Max(0, (int)Math.Ceiling(600 - Time));
    public float Fade => finished is double end ? Math.Min(1, (float)(Time - end) * 1.53f) : 0;
    public bool Done => finished is double end && Time - end > 2.77;
    public bool Finished => finished != null;
    double? finished;
    double entered;
    float bob;
    Vector2 angles,
        velocity;
    public MazeCamera Camera { get; private set; }

    public MazePlay(MazeLevel level, Random? rng = null)
    {
        Level = level;
        random = rng ?? Random.Shared;
        Position = level.Start;
        angles = level.Angles;
        Hidden = level.Chunks.Select(c => c.Sign && random.NextDouble() < .6).ToArray();
        for (int i = 1; i < enabled.Length; i++)
            enabled[i] = random.NextDouble() < .5;
        Advance(0, MazeKeys.None, default, 1.6f);
    }

    public void Advance(
        double seconds,
        MazeKeys keys,
        Vector2 look,
        float aspect,
        Vector2 movement = default
    )
    {
        Time += seconds;
        if (!Finished)
        {
            angles += look;
            angles.Y = Math.Clamp(angles.Y, -1.21f, 1.18f);
            // Bound catch-up after a suspended window. Small steps prevent tunneling.
            float dt = (float)Math.Min(.098, seconds);
            int count = Math.Max(1, (int)MathF.Ceiling(dt / .016f));
            for (int i = 0; dt > 0 && i < count && !Finished; i++)
                Move(keys, dt / count, movement);
        }
        float h =
            1.57f
            + MathF.Sin(Steps * MathF.Tau) * bob * .035f
            + MathF.Sin((float)Time * 1.35f) * .004f;
        Camera = MazeCamera.Create(
            new(Position.X, h, Position.Y),
            angles.X,
            angles.Y + .003f * bob * MathF.Sin(MathF.PI * Steps),
            aspect
        );
        Observe();
    }

    void Move(MazeKeys keys, float dt, Vector2 movement)
    {
        float Down(MazeKeys k) => (keys & k) == 0 ? 0 : 1;
        angles.X += (Down(MazeKeys.TurnRight) - Down(MazeKeys.TurnLeft)) * dt * 2.05f;
        var axis =
            movement
            + new Vector2(
                Down(MazeKeys.Right) - Down(MazeKeys.Left),
                Down(MazeKeys.Forward) - Down(MazeKeys.Back)
            );
        float speed = 3.06f * (1 + .8f * Down(MazeKeys.Sprint)) / Math.Max(1, axis.Length());
        var (sn, cs) = MathF.SinCos(angles.X);
        float response = 1 - MathF.Exp(-dt * 17.5f);
        var desired = new Vector2(cs * axis.X + sn * axis.Y, sn * axis.X - cs * axis.Y) * speed;
        velocity = Vector2.Lerp(velocity, desired, response);
        var before = Position;
        var next = Position + new Vector2(dt * velocity.X, 0);
        if (Level.Fits(next))
            Position = next;
        else
            velocity.X = 0;
        next = Position + new Vector2(0, dt * velocity.Y);
        if (Level.Fits(next))
            Position = next;
        else
            velocity.Y = 0;
        float traveled = Vector2.Distance(Position, before);
        Steps += traveled / 1.54f;
        bob += (Math.Min(1, traveled / (dt * 3)) - bob) * response;
        var diff = Position - Level.Lift;
        if (Math.Abs(diff.X) < 1.18f && diff.Y >= 0 && diff.Y < 1.36f)
            finished = Time;
    }

    void Observe()
    {
        int area = Level.Area(Position);
        if (area != Hall)
        {
            Hall = area;
            entered = Time;
            Watcher = null;
        }
        if (Hall == 0 || Watcher != null || Time - entered <= 20 || !enabled[Hall])
            return;
        var target = targets[Hall];
        if (target == null)
        {
            int count = 0;
            foreach (var p in Level.Posters)
                if (p.Hall == Hall && !Camera.InView(p) && random.Next(++count) == 0)
                    target = p;
            targets[Hall] = target;
        }
        if (target != null && !Camera.InView(target))
            Watcher = target;
    }
}
