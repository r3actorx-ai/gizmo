// Manual check against real devices. Usage:
//   AudioProbe list | tone <seconds> <volume> | engine "<virtual device>" <wav> | app <pid>
using Gizmo.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

static (float peak, double hz, float step, float rms) Measure(List<float> s)
{
    float peak = 0, step = 0; int cross = 0; double sum = 0;
    for (int i = 2; i < s.Count; i += 2)
    {
        peak = Math.Max(peak, Math.Abs(s[i])); step = Math.Max(step, Math.Abs(s[i] - s[i - 2])); sum += s[i] * s[i];
        if (s[i - 2] < 0 && s[i] >= 0) cross++;
    }
    return (peak, cross / (s.Count / 2.0 / 48000), step, (float)Math.Sqrt(sum / (s.Count / 2.0)));
}

switch (args[0])
{
    case "list":
        Console.WriteLine("Mics:"); DeviceCatalog.Microphones().ForEach(d => Console.WriteLine("  " + d.Name));
        Console.WriteLine("Outputs:"); DeviceCatalog.Outputs().ForEach(d => Console.WriteLine("  " + d.Name));
        Console.WriteLine("Virtual:"); DeviceCatalog.VirtualMics().ForEach(v => Console.WriteLine($"  {v.Input.Name} -> {v.MicName}"));
        Console.WriteLine($"Voicemeeter running: {DeviceCatalog.VoicemeeterRunning()}");
        break;
    case "tone":
    {
        var dev = DeviceCatalog.Outputs().First(d => d.Name.Contains(args[3], StringComparison.OrdinalIgnoreCase));
        using var e = new MMDeviceEnumerator(); using var mm = e.GetDevice(dev.Id);
        using var o = new WasapiOut(mm, AudioClientShareMode.Shared, true, 50);
        o.Init(new SignalGenerator(48000, 2) { Frequency = 440, Gain = 0.25, Type = SignalGeneratorType.Sin });
        o.Play();
        mm.AudioSessionManager.RefreshSessions();
        for (int i = 0; i < mm.AudioSessionManager.Sessions.Count; i++)
        {
            var ses = mm.AudioSessionManager.Sessions[i];
            if (ses.GetProcessID == Environment.ProcessId) ses.SimpleAudioVolume.Volume = float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
        }
        Thread.Sleep(int.Parse(args[1]) * 1000);
        break;
    }
    case "app":
    {
        var buf = new DriftBuffer(1440); using var cap = new ProcessLoopback(int.Parse(args[1]), buf);
        var got = new List<float>(); var b = new float[960]; var sw = System.Diagnostics.Stopwatch.StartNew(); int n = 0;
        while (sw.ElapsedMilliseconds < 3000) { while (n < sw.ElapsedMilliseconds / 10) { n++; buf.Read(b); if (n > 50) got.AddRange(b); } Thread.Sleep(1); }
        Console.WriteLine($"running={cap.Running} error={cap.Error?.Message} underruns={buf.Underruns} {Measure(got)}");
        break;
    }
    case "appvolume": // <process name>: mic level must stay equal while the app gets quieter for you
    {
        using var engine = new AudioEngine();
        engine.Mix.MusicMicVolume = 1;
        engine.CaptureApp(args[1]);
        foreach (var v in new[] { 1f, 0.3f, 0.02f, 0f, 1f })
        {
            engine.CapturedAppVolume = v; Thread.Sleep(1500);
            var mic = await engine.RecordMicAsync(TimeSpan.FromSeconds(1));
            Console.WriteLine($"you hear {v}: app volume {AppVolume.Set(args[1], null)}, mic {Measure(mic.ToList())}");
        }
        break;
    }
    case "clean": // <speech wav>: noise cancellation on speech with added noise
    {
        var (_, p) = AudioDecoder.Open(args[1]); var data = new float[48000 * 2 * 8]; int len = p.Read(data, 0, data.Length) / 960 * 480;
        var rng = new Random(2); var clean = new float[len]; var noisy = new float[len];
        for (int i = 0; i < len; i++) { clean[i] = data[i * 2]; noisy[i] = clean[i] + (float)(rng.NextDouble() * 2 - 1) * 0.03f; }
        var o = noisy.ToArray(); using var c = new NoiseCleaner();
        for (int i = 0; i < len; i += 480) c.Process(o.AsSpan(i, 480));
        double Rms(float[] a, Func<int, bool> w) { double s = 0; int n = 0; for (int i = 0; i < len; i++) if (w(i)) { s += a[i] * a[i]; n++; } return Math.Sqrt(s / Math.Max(1, n)); }
        var speech = new bool[len]; for (int i = 0; i < len; i += 480) { double s = 0; for (int k = 0; k < 480; k++) s += clean[i + k] * clean[i + k]; bool on = Math.Sqrt(s / 480) > 0.02; for (int k = 0; k < 480; k++) speech[i + k] = on; }
        int start = 48000 / 2;
        Console.WriteLine($"pauses: noisy {Rms(noisy, i => i > start && !speech[i]):0.0000} -> cleaned {Rms(o, i => i > start && !speech[i]):0.0000}");
        Console.WriteLine($"speech: original {Rms(clean, i => speech[i]):0.0000} -> cleaned {Rms(o, i => speech[i]):0.0000}");
        break;
    }
    case "decode":
        foreach (var file in args.Skip(1))
            try
            {
                var (r, p) = AudioDecoder.Open(file); var all = new List<float>(); var b = new float[96000]; int n;
                while ((n = p.Read(b, 0, b.Length)) > 0) all.AddRange(b.Take(n));
                Console.WriteLine($"{Path.GetFileName(file)}: header {r.TotalTime}, decoded {all.Count / 96000.0:0.00}s {Measure(all)}");
                r.CurrentTime = TimeSpan.FromSeconds(r.TotalTime.TotalSeconds / 2); n = AudioDecoder.ToInternalFormat(r).Read(b, 0, b.Length); Console.WriteLine($"  after seek: {n} samples at {r.CurrentTime}");
            }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(file)}: {ex.GetType().Name} {ex.Message}"); }
        break;
    case "get":
    {
        var lib = new Gizmo.Core.Library.SoundLibrary(Path.Combine(Gizmo.Core.AppPaths.Data, "probe.json"));
        var dm = new Gizmo.Core.Downloads.DownloadManager(new Gizmo.Core.Downloads.Downloader(new()), lib, () => Gizmo.Core.AppPaths.DefaultMusic);
        dm.JobAdded += j => j.PropertyChanged += (_, e) => { if (e.PropertyName == "Status") Console.WriteLine($"  [{j.Progress:P0}] {j.Status}"); };
        foreach (var link in args.Skip(1))
        {
            var parsed = Gizmo.Core.Downloads.LinkParser.Parse(link); Console.WriteLine(parsed);
            if (parsed!.Kind == Gizmo.Core.Downloads.LinkKind.Playlist)
            {
                var list = await dm.ListAsync(parsed.Url); Console.WriteLine($"{list!.Title}: {list.Entries.Count} songs, first: {list.Entries.FirstOrDefault()}");
                var o = await dm.DownloadPlaylistAsync(list with { Entries = list.Entries.Take(3).ToList() }, parsed.Url, new() { Name = list.Title });
                Console.WriteLine($"saved {o.Saved}, skipped {string.Join(" / ", o.Skipped)}, reason {o.Reason}; order {string.Join(" / ", lib.ItemsOf(o.Playlist).Select(i => i.Title))}");
                continue;
            }
            var job = await dm.DownloadAsync(parsed.Url, "x");
            Console.WriteLine($"{job.State} \"{job.Title}\" by {job.Item?.Artist} {job.Item?.DurationSeconds:0.0}s {job.Item?.File}");
        }
        break;
    }
    case "vm":
    {
        var def = DeviceCatalog.DefaultId(DataFlow.Render); var name = DeviceCatalog.Outputs().FirstOrDefault(o => o.Id == def)?.Name;
        Console.WriteLine($"Windows plays into: {name}");
        foreach (var r in new[] { Role.Communications, Role.Multimedia }) { var m = DeviceCatalog.DefaultId(DataFlow.Capture, r); Console.WriteLine($"Windows mic ({r}): {DeviceCatalog.Microphones().FirstOrDefault(x => x.Id == m)?.Name}"); }
        var all = Voicemeeter.Inputs(); if (all == null) { Console.WriteLine("no answer"); break; }
        foreach (var i in all) Console.WriteLine($"{i.DeviceName}: A={string.Join("", i.A.Select(a => a ? 1 : 0))} B={string.Join("", i.B.Select(a => a ? 1 : 0))} muted={i.Muted}");
        Console.WriteLine($"ready for B1: {Voicemeeter.Ready(all, 1, name)?.DeviceName}; spare: {Voicemeeter.Spare(all, name)?.DeviceName}");
        break;
    }
    case "route": // plays a tone far below hearing (-66 dB) along the route Gizmo picks for a mic
    {
        var mic = DeviceCatalog.Microphones().First(m => m.Name.StartsWith(args[1])); var route = MicRoute.Find(mic.Id); Console.WriteLine(route);
        using var engine = new AudioEngine(); engine.Mix.MusicMicVolume = 1; engine.SetDevices(null, route.OutputId, null); Thread.Sleep(1200);
        var tone = new float[48000 * 2 * 5]; for (int i = 0; i < tone.Length; i++) tone[i] = 0.0005f * MathF.Sin(i / 2 * 2 * MathF.PI * 440 / 48000);
        Console.WriteLine($"mic link: {engine.Status.VirtualMic}"); Console.WriteLine("PLAY"); engine.PlaySample(tone); Thread.Sleep(5000); break;
    }
    case "listen": // <device> <seconds>: level arriving at an output
    {
        using var e = new MMDeviceEnumerator(); using var mm = e.GetDevice(DeviceCatalog.Outputs().First(d => d.Name.StartsWith(args[1])).Id);
        using var loop = new WasapiLoopbackCapture(mm); double sum = 0; long n = 0; float peak = 0;
        loop.DataAvailable += (_, a) => { for (int i = 0; i + 4 <= a.BytesRecorded; i += 4) { var v = BitConverter.ToSingle(a.Buffer, i); sum += v * v; n++; peak = Math.Max(peak, Math.Abs(v)); } };
        loop.StartRecording(); Thread.Sleep(int.Parse(args[2]) * 1000); loop.StopRecording(); Console.WriteLine($"level {20 * Math.Log10(Math.Sqrt(sum / Math.Max(1, n)) + 1e-9):0.0} dB, peak {peak:0.000}"); break;
    }
    case "update": // <source> <app folder> <its version>: updates that folder for real
    {
        var u = new Gizmo.Core.Updates.Updater(new HttpClient(), args[1], args[2], args[2] + "-staging", Version.Parse(args[3]));
        var found = await u.CheckAsync(); if (found == null) { Console.WriteLine("no update"); break; }
        Console.WriteLine($"found {found.Version}, {found.DownloadSize / 1048576.0:0.00} MB, {found.Changed.Count} changed files");
        u.Install(found, await u.DownloadAsync(found, null, default)); Console.WriteLine("installed; files that still differ: " + ((await u.CheckAsync())?.Changed.Count ?? 0)); break;
    }
    case "id": Console.WriteLine(DeviceCatalog.Outputs().First(d => d.Name.StartsWith(args[1])).Id); break;
    case "tools":
    {
        var m = new Gizmo.Core.Downloads.ToolManager(); double last = -1;
        var changed = await m.EnsureAsync(true, new Now(p => { if (p.Fraction - last > 0.25 || p.Fraction < last) { last = p.Fraction; Console.WriteLine(p); } }));
        Console.WriteLine($"installed={changed} ready={m.Ready} due={m.UpdateDue}");
        break;
    }
    case "engine":
    {
        var dev = DeviceCatalog.Outputs().First(d => d.Name.StartsWith(args[1], StringComparison.OrdinalIgnoreCase));
        using var engine = new AudioEngine();
        engine.StatusChanged += s => Console.WriteLine(s);
        engine.Mix.MusicMicVolume = 1;
        engine.SetDevices(null, dev.Id, null);
        Thread.Sleep(1500);
        using var e = new MMDeviceEnumerator(); using var mm = e.GetDevice(dev.Id);
        using var loop = new WasapiLoopbackCapture(mm) ;
        var got = new List<float>(); bool rec = false;
        loop.DataAvailable += (_, a) => { if (rec) lock (got) for (int i = 0; i + 4 <= a.BytesRecorded; i += loop.WaveFormat.BlockAlign) { got.Add(BitConverter.ToSingle(a.Buffer, i)); got.Add(0); } };
        loop.StartRecording();
        var track = new TrackSource(args[2]);
        var t0 = System.Diagnostics.Stopwatch.StartNew(); engine.Mix.Add(track);
        while (track.State == TrackState.Loading) Thread.Sleep(1);
        Console.WriteLine($"state {track.State} after {t0.ElapsedMilliseconds} ms, duration {track.Duration}, error {track.Error}");
        Thread.Sleep(500); rec = true; Thread.Sleep(6000); rec = false;
        lock (got) Console.WriteLine($"endpoint {loop.WaveFormat}: {got.Count / 2} frames {Measure(got)}");
        track.Seek(TimeSpan.FromSeconds(1)); Thread.Sleep(300); Console.WriteLine($"after seek {track.Position} {track.State}");
        track.Pause(); Thread.Sleep(200); Console.WriteLine($"paused {track.State}"); track.Resume(); Thread.Sleep(100); Console.WriteLine($"resumed {track.State}");
        track.Stop(); Thread.Sleep(100); Console.WriteLine($"stopped {track.State}; mixer error: {engine.LastMixerError}");
        break;
    }
}

sealed class Now(Action<Gizmo.Core.Downloads.ToolProgress> a) : IProgress<Gizmo.Core.Downloads.ToolProgress> { public void Report(Gizmo.Core.Downloads.ToolProgress p) => a(p); }
