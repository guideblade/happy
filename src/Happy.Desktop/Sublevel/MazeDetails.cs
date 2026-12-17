using System.Numerics;
using static System.MathF;

namespace Happy.Desktop;

internal sealed partial class MazeRenderer
{
    static uint Pack(Vector3 rgb) =>
        0xff000000u | (uint)rgb.X | ((uint)rgb.Y << 8) | ((uint)rgb.Z << 16);

    void UpdatePoster(MazeLevel.Poster? poster)
    {
        tracked = poster?.First ?? -1;
        if (poster == null)
            return;
        int layer = (int)level.Faces[tracked].Layer;
        level.Textures[layer].CopyTo(watching, 0);
        var diff = camera.Position - poster.Eyes;
        var direction = new Vector2(diff.X * poster.Normal.Y - diff.Z * poster.Normal.X, -diff.Y);
        var delta = direction * ((poster.Radius - poster.Pupil - .5f) / Max(.01f, diff.Length()));
        for (int y = 32; y < 62; y++)
        for (int x = 34; x < 94; x++)
        {
            var offset = new Vector2(x + .5f - (x < 64 ? 49 : 79), y + .5f - 47);
            var rim = offset.Length() - poster.Radius;
            if (rim >= 1.25f)
                continue;
            float pupil = (offset - delta).Length() - poster.Pupil;
            float white = (1 - Smooth((rim + .45f) / .9f)) * Smooth((pupil + .45f) / .9f);
            watching[x + 128 * y] = Pack(Vector3.Lerp(new(31, 29, 43), new(255, 241, 203), white));
        }
    }

    static Vector2 Direction(float turn) => new(Sin(turn * Tau), -Cos(turn * Tau));

    static float Hand(Vector2 p, Vector2 dir, float reach, float width)
    {
        float along = Math.Clamp(Vector2.Dot(p, dir), 0, reach);
        return 1 - Smooth(((p - dir * along).Length() - width + .55f) / 1.1f);
    }

    void UpdateDials(DateTime time)
    {
        int stamp = (int)time.TimeOfDay.TotalSeconds;
        if (lastSecond == stamp)
            return;
        lastSecond = stamp;
        var hour = Direction(stamp / 43200f);
        var minute = Direction(stamp % 3600 / 3600f);
        var second = Direction(time.Second / 60f);
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            var p = new Vector2(x - 63.5f, y - 63.5f);
            float ink = Max(Hand(p, hour, 29, 3), Hand(p, minute, 44, 2));
            float hand = Max(Hand(p, second, 47, 1), 1 - Smooth((p.Length() - 3.6f) / .8f));
            int n = x + y * 128;
            foreach (int layer in level.Dials)
            {
                var baseColor = Unpack(level.Textures[layer][n]);
                var face = Vector3.Lerp(baseColor, new(31, 25, 36), ink);
                atlas[layer][n] = Pack(Vector3.Lerp(face, new(176, 43, 33), hand));
            }
        }
    }
}
