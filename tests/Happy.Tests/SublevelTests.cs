using System.Numerics;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestSublevel()
    {
        // Measure the first activation, including the exact idle and window
        // boundaries. At 20,001 ms only the oldest click should expire.
        static int FirstActivation(int step, int last, bool reset = false)
        {
            var taps = new LogoClicks();
            for (int i = 0; i < 66; i++)
                if (taps.Record(i * step))
                    return i + 1;
            if (reset)
                taps.Reset();
            bool activated = taps.Record(last);
            if (taps.Record(last + 1))
                return 68;
            return activated ? 67 : 0;
        }
        Expect(FirstActivation(290, 20000) == 67, "the 20-second boundary is inclusive");
        Expect(FirstActivation(290, 20001) == 68, "expire one click outside the window");
        Expect(FirstActivation(100, 7700) == 67, "a 1,200 ms gap preserves the streak");
        Expect(FirstActivation(100, 7701) == 0, "a 1,201 ms gap cancels the streak");
        Expect(FirstActivation(100, 6600, reset: true) == 0, "changing context cancels the streak");

        var level = MazeLevel.Load();
        Expect(level.Fits(level.Start) && !level.Fits(Vector2.Zero), "Start and solid walls");
        Expect(level.Fits(level.Lift + Vector2.UnitY), "Lift clearance");
        Expect(
            level.Posters.Select(p => p.Hall).Distinct().Count() == 4,
            "Every lobby has posters"
        );
        var game = new MazePlay(level, new Random(17));
        var renderer = new MazeRenderer(level, 320, 200);
        var morning = new DateTime(2026, 1, 1, 9, 40, 20, DateTimeKind.Local);
        renderer.Draw(game, morning);
        Expect(
            renderer.Pixels.Distinct().Count() > 500,
            "Draw a textured scene without a GPU or browser"
        );
        int[] first = (int[])renderer.Pixels.Clone();
        game.Advance(.08, MazeKeys.Forward, default, 1.6f);
        var walker = Vector2.Distance(level.Start, game.Position);
        var runner = new MazePlay(level, new Random(17));
        runner.Advance(.08, MazeKeys.Forward | MazeKeys.Sprint, default, 1.6f);
        Expect(
            walker > 0 && Vector2.Distance(level.Start, runner.Position) > walker * 1.6f,
            "Sprint and walk"
        );
        renderer.Draw(game, morning.AddSeconds(1));
        Expect(!renderer.Pixels.SequenceEqual(first), "Scene changes with movement");
        for (int i = 0; i < 260; i++)
            game.Advance(.08, MazeKeys.Forward | MazeKeys.Sprint, default, 1.6f);
        Expect(level.Fits(game.Position), "Sprinting cannot cross a wall");
        game.Advance(610, MazeKeys.None, default, 1.6f);
        Expect(game.Seconds == 0 && !game.Finished, "Timer expires without ending play");
        Expect(
            level.Chunks.Where((_, i) => runner.Hidden[i]).All(c => c.Sign),
            "Only route signs may be hidden"
        );
        ReachLift(level);
    }

    // Walk a path through the baked collision grid using the same acceleration,
    // camera and collision tests as the editor. No teleport or game shortcut.
    static void ReachLift(MazeLevel level)
    {
        var game = new MazePlay(level, new Random(1));
        Vector2 Center(Vector2 p) =>
            (
                new Vector2(MathF.Floor(p.X / level.Tile), MathF.Floor(p.Y / level.Tile))
                + new Vector2(.5f)
            ) * level.Tile;
        Vector2 start = Center(level.Start),
            lift = Center(level.Lift);
        var previous = new Dictionary<Vector2, Vector2> { { start, start } };
        var queue = new Queue<Vector2>();
        queue.Enqueue(start);
        Vector2[] directions = [Vector2.UnitX, -Vector2.UnitX, Vector2.UnitY, -Vector2.UnitY];
        while (!previous.ContainsKey(lift) && queue.TryDequeue(out var p))
        {
            foreach (var dir in directions)
            {
                var next = p + dir * level.Tile;
                if (level.Fits(next) && previous.TryAdd(next, p))
                    queue.Enqueue(next);
            }
        }
        Expect(previous.ContainsKey(lift), "Connected maze");
        var path = new Stack<Vector2>();
        path.Push(level.Lift + Vector2.UnitY);
        for (var p = lift; p != start; p = previous[p])
            path.Push(p);
        path.Push(start);
        var visited = new HashSet<int>();
        foreach (var p in path)
        {
            int remaining = 100;
            while (!game.Finished && Vector2.Distance(p, game.Position) > .2f && remaining-- > 0)
            {
                var delta = Vector2.Normalize(p - game.Position);
                var right = game.Camera.Right;
                var move = new Vector2(
                    delta.X * right.X + delta.Y * right.Z,
                    delta.X * right.Z - delta.Y * right.X
                );
                game.Advance(.05, MazeKeys.None, default, 1.6f, move);
                if (game.Hall != 0 && visited.Add(game.Hall))
                {
                    Expect(game.Watcher == null, "No watcher on arrival");
                    game.Advance(20.1, MazeKeys.None, default, 1.6f);
                    if (game.Watcher != null)
                        Expect(!game.Camera.InView(game.Watcher), "Watcher starts out of view");
                }
            }
            if (remaining < 0 || game.Finished)
                break;
        }
        Expect(visited.Count == 4 && game.Finished, $"Walk all four lobbies and enter the lift, stopped at {game.Position}");
        game.Advance(3, MazeKeys.None, default, 1.6f);
        Expect(game.Done, "Return to the editor after lift fade");
    }
}
