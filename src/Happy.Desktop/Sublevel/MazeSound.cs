using System.Numerics;
using System.Runtime.InteropServices;

namespace Happy.Desktop;

// A small PCM mixer. All signals are generated locally. Losing audio output
// must never prevent the editor or the renderer from working.
internal sealed class MazeSound : IDisposable
{
    const int Rate = 24000,
        Frames = 600;
    volatile bool disposed;
    public volatile bool Muted,
        Paused;
    volatile int steps,
        hall;
    volatile bool finished;
    volatile float lighting;
    bool started;

    internal void Update(MazePlay game)
    {
        Paused = false;
        steps = (int)(game.Steps + .62f);
        hall = game.Hall;
        finished = game.Finished;
        float distance = float.MaxValue;
        foreach (var lamp in game.Level.Lamps)
            distance = Math.Min(distance, Vector2.DistanceSquared(lamp, game.Position));
        lighting = .002f + .022f / (1 + .44f * distance);
        if (started)
            return;
        started = true;
        _ = Task.Run(Play);
    }

    public void Dispose() => disposed = true;

    readonly record struct Note(
        double Start,
        double Frequency,
        double Volume,
        double Duration,
        double Pan
    );

    readonly List<Note> notes = [];
    readonly double[] delays = new double[(int)(Rate * .71)];
    int tap,
        foot,
        room;
    long sample;
    double distant = 4,
        stepTime = -1,
        gain,
        noise;
    bool chimed;

    void Events(double t)
    {
        if (steps != foot)
        {
            foot = steps;
            stepTime = t;
        }
        if (hall is >= 1 and <= 4 && room != hall)
        {
            room = hall;
            int[] tones = room switch
            {
                1 => [330, 415, 494],
                2 => [330, 415, 487],
                3 => [330, 392, 482],
                _ => [330, 389],
            };
            for (int i = 0; i < tones.Length; i++)
            {
                double time = t + .48 + .56 * i;
                notes.Add(new(time, tones[i], .055, 2.35, room % 2 == 1 ? .35 : -.35));
                notes.Add(new(time + .04, tones[i] * 2 + room - 1, .019, 1.38, 0));
            }
        }
        if (finished && !chimed)
        {
            chimed = true;
            notes.Add(new(t, 659.26, .075, 2.4, 0));
            notes.Add(new(t + .48, 493.88, .061, 2.93, 0));
        }
        if (t >= distant)
        {
            var r = Random.Shared;
            double pan = r.NextDouble() * 1.6 - .8;
            if (r.NextDouble() < .6)
            {
                double f = 465 + r.NextDouble() * 170;
                notes.Add(new(t, f, .047, .21, pan));
                notes.Add(new(t + .135, f * 1.8, .021, .33, pan));
            }
            else
            {
                double[] tones = [103.82, 116.54, 138.59, 164.81];
                double f = tones[r.Next(tones.Length)];
                foreach (double m in new[] { 1, 2.034, 3.24, 4.01 })
                    notes.Add(new(t, f * m, .063 / m, 4.8 / m, pan));
            }
            distant = t + 7 + r.NextDouble() * 14;
        }
        for (int i = notes.Count - 1; i >= 0; i--)
            if (t > notes[i].Start + notes[i].Duration)
                notes.RemoveAt(i);
    }

    void Mix(short[] pcm)
    {
        if ((Paused || Muted) && gain < .00001)
        {
            Array.Clear(pcm);
            return;
        }
        Events(sample / (double)Rate);
        double target = Muted || Paused ? 0 : .55;
        for (int i = 0; i < pcm.Length; )
        {
            double t = sample++ / (double)Rate;
            double phase = t * Math.Tau;
            gain += (target - gain) * .002;
            double hiss = Random.Shared.NextDouble() * 2 - 1;
            noise += (hiss - noise) * .043;
            double dry =
                .077 * Math.Sin(46.25 * phase) * (1 + .6 * Math.Sin(.078 * phase))
                + .041 * Math.Sin(46.59 * phase)
                + .026 * Math.Sin(92.5 * phase)
                + .017 * Math.Sin(138.58 * phase)
                + .006 * Math.Sin(207.65 * phase)
                + lighting * (Math.Sin(100 * phase) + Math.Sin(201 * phase))
                + .13 * noise;
            double pan = 0;
            double age = t - stepTime;
            if (age < .28)
            {
                double f = age * (113 - 368 * Math.Min(age, .085));
                double beat =
                    .17 * Math.Sin(Math.Tau * f) * Math.Exp(-age * 36)
                    + noise * .85 * Math.Exp(-age * 27)
                    + hiss * .046 * Math.Exp(-Math.Abs(age - .042) * 62);
                beat *= Math.Min(1, age * 200);
                dry += beat;
                pan += beat * (foot % 2 == 1 ? .19 : -.19);
            }
            foreach (var n in notes)
            {
                double elapsed = t - n.Start;
                if (elapsed < 0)
                    continue;
                double voice =
                    n.Volume
                    * Math.Sin(Math.Tau * n.Frequency * elapsed)
                    * Math.Min(1, elapsed * 125)
                    * Math.Exp(-8 * elapsed / n.Duration);
                dry += voice;
                pan += voice * n.Pan;
            }
            double early = delays[(tap + delays.Length - 2903) % delays.Length];
            double late = delays[(tap + delays.Length - 7901) % delays.Length];
            delays[tap] = dry + .27 * early + .35 * late;
            tap = (tap + 1) % delays.Length;
            pcm[i++] = (short)
                Math.Clamp((dry - pan + .23 * early + .11 * late) * gain * 32767, -32767, 32767);
            pcm[i++] = (short)
                Math.Clamp((dry + pan + .13 * early + .24 * late) * gain * 32767, -32767, 32767);
        }
    }

    // Four short buffers keep the mixer independent of WPF frame timing.
    async Task Play()
    {
        nint output = 0;
        var headers = new List<nint>();
        var data = new short[Frames * 2];
        const int bytes = Frames * 4;
        var format = new Format
        {
            Tag = 1,
            Channels = 2,
            Samples = Rate,
            Bytes = Rate * 4,
            Block = 4,
            Bits = 16,
        };
        int size = Marshal.SizeOf<Header>();
        int flags = Marshal.OffsetOf<Header>(nameof(Header.Flags)).ToInt32();
        try
        {
            if (waveOutOpen(out output, -1, ref format, 0, 0, 0) != 0)
                return;
            for (int i = 0; i < 4; i++)
            {
                nint ptr = Marshal.AllocHGlobal(size + bytes);
                Marshal.StructureToPtr(
                    new Header { Data = ptr + size, Length = bytes },
                    ptr,
                    false
                );
                if (waveOutPrepareHeader(output, ptr, size) != 0)
                {
                    Marshal.FreeHGlobal(ptr);
                    return;
                }
                headers.Add(ptr);
            }
            int next = 0;
            while (!disposed)
            {
                nint ptr = headers[next];
                const int queued = 16;
                if ((Marshal.ReadInt32(ptr, flags) & queued) != 0)
                {
                    await Task.Delay(8).ConfigureAwait(false);
                    continue;
                }
                Mix(data);
                Marshal.Copy(data, 0, ptr + size, data.Length);
                if (waveOutWrite(output, ptr, size) != 0)
                    return;
                next = (next + 1) % headers.Count;
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        finally
        {
            if (output != 0)
            {
                waveOutReset(output);
                foreach (var ptr in headers)
                    if (waveOutUnprepareHeader(output, ptr, size) == 0)
                        Marshal.FreeHGlobal(ptr);
                waveOutClose(output);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format
    {
        public ushort Tag,
            Channels;
        public uint Samples,
            Bytes;
        public ushort Block,
            Bits,
            Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public nint Data;
        public uint Length,
            Recorded;
        public nint User;
        public uint Flags,
            Loops;
        public nint Next,
            Reserved;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")]
    static extern int waveOutOpen(
        out nint handle,
        int device,
        ref Format format,
        nint callback,
        nint instance,
        int flags
    );

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")]
    static extern int waveOutPrepareHeader(nint handle, nint header, int bytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")]
    static extern int waveOutWrite(nint handle, nint header, int bytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")]
    static extern int waveOutReset(nint handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")]
    static extern int waveOutUnprepareHeader(nint handle, nint header, int bytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll")]
    static extern int waveOutClose(nint handle);
}
