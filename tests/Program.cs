using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using WinIsland;
using Windows.Media.Control;
using MediaTimeline = WinIsland.MediaTimeline;
using Windows.Media;
using Windows.Media.Core;
using MediaPlayer = Windows.Media.Playback.MediaPlayer;

internal static class Program
{
    static int _checks;
    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    static long T(double seconds) => TimeSpan.FromSeconds(seconds).Ticks;
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
        _checks++;
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--volume-diagnostics")) { Task.Run(VolumeDiagnostics.Run).GetAwaiter().GetResult(); return 0; }
            if (args.Contains("--audio-only")) { VolumeTests.RunAudioAsync(Check).GetAwaiter().GetResult(); return 0; }
            if (args.Contains("--inspect") || args.Contains("--seek-probe") || args.Contains("--playing-probe"))
            {
                InspectMediaAsync(args.Contains("--seek-probe"), args.Contains("--playing-probe")).GetAwaiter().GetResult();
                return 0;
            }
            MediaSessionSelectionTests.Run(Check);
            TestTimeline();
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await CollapseAnimationTests.Run(Check);
                    if (!args.Contains("--collapse-only")) { await TestWindowAsync(); await VolumeTests.RunUiAsync(Check); await TestMediaAsync(); }
                    Console.WriteLine($"All {_checks} checks passed.");
                    application.Shutdown(0);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); application.Shutdown(1); }
            });
            return application.Run();
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static void TestTimeline()
    {
        var standard = new MediaTimeline(0, T(240), T(30), 0, T(240), Now);
        Check(standard.SeekTarget(0.75) == T(180), "Click at 75% seeks to 3:00");
        Check(standard.SeekTarget(-0.5) == 0 && standard.SeekTarget(2) == T(240), "Out-of-track drag clamps to endpoints");
        var offset = new MediaTimeline(T(100), T(340), T(130), T(100), T(340), Now);
        Check(offset.SeekTarget(0.5) == T(220), "Seeking includes the absolute timeline start");
        Check(offset.Fraction(T(220)) == 0.5, "Nonzero timeline renders relative progress");
        var restricted = new MediaTimeline(T(100), T(340), T(130), T(150), T(300), Now);
        Check(restricted.SeekTarget(0) == T(150) && restricted.SeekTarget(1) == T(300), "Player's seekable window is respected");
        var unspecified = new MediaTimeline(0, T(240), T(30), 0, 0, Now);
        Check(unspecified.CanSeek && unspecified.SeekTarget(0.5) == T(120), "Missing seek bounds fall back to duration");
        var empty = new MediaTimeline(T(10), T(5), 0, 0, 0, Now);
        Check(!empty.CanSeek && empty.Duration == 0 && empty.Fraction(T(20)) == 0, "Invalid/live duration is safe");
        var fixedRange = new MediaTimeline(T(100), T(340), T(130), T(150), T(150), Now);
        Check(!fixedRange.CanSeek, "Explicit zero-width seek range is disabled");
        Check(standard.PositionAt(Now.AddSeconds(5), true, 2) == T(40), "Progress accounts for playback speed");
        Check(standard.PositionAt(Now.AddSeconds(5), false, 1) == T(30), "Paused progress stays still");
        Check(standard.PositionAt(Now.AddHours(2), true, 1) == T(30), "Stale timestamps are not extrapolated");
        Check(standard.PositionAt(Now.AddSeconds(-5), true, 1) == T(30), "Future timestamps are not extrapolated");
        Check(standard.PositionAt(Now.AddSeconds(300), true, 1) == T(240), "Progress never passes track end");
        Check(standard.PositionAt(Now, true, double.NaN) == T(30), "Invalid playback rates are ignored");
    }

    static void SetField(IslandWindow window, string name, object value) => typeof(IslandWindow)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    static TField GetField<TField>(IslandWindow window, string name) => (TField)typeof(IslandWindow)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static object? Call(IslandWindow window, string name, params object?[] args) => typeof(IslandWindow)
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);

    static async Task TestWindowAsync()
    {
        var window = new IslandWindow(false) { Title = "WinIsland regression tests" };
        window.Show();
        window.SetExpanded(false, false);
        await Task.Delay(80);
        window.UpdateLayout();
        Check(window.Width == 400 && window.Height == 160 && window.IslandClip.Rect.Width == 190, "Compact pill uses a stable transparent host");
        Check(window.Island.InputHitTest(new Point(110, 17)) != null, "Compact pill accepts pointer input");
        Check(window.Island.InputHitTest(new Point(10, 80)) == null, "Clipped transparent region does not intercept input");
        window.SetExpanded(true);
        await Task.Delay(60);
        Rect before = window.IslandClip.Rect;
        window.SetExpanded(false);
        Rect after = window.IslandClip.Rect;
        Check(Math.Abs(before.Width - after.Width) < 2, "Animation reversal starts at the current shape");
        await Task.Delay(40);
        window.SetExpanded(true);
        await Task.Delay(400);
        Check(window.Width == 400 && window.IslandClip.Rect.Width == 400, "Latest expand wins over earlier collapse");
        Check(window.Expanded.IsHitTestVisible && window.Expanded.Opacity == 1, "Expanded controls are visible and interactive");
        int version = GetField<int>(window, "_transitionVersion");
        window.SetExpanded(true);
        Check(GetField<int>(window, "_transitionVersion") == version, "Repeated expand does not restart animations");
        Check(!window.IslandClip.HasAnimatedProperties, "Completed transition releases animation clocks");

        SetField(window, "_timeline", new MediaTimeline(T(100), T(340), T(220), 0, 0, Now));
        Call(window, "UpdateProgress");
        Check(window.PosText.Text == "2:00" && window.DurText.Text == "4:00" && window.ProgressScale.ScaleX == 0.5,
            "Visible labels and fill use the same relative timeline");
        SetField(window, "_playing", true);
        Call(window, "UpdateActivity");
        Check(GetField<DispatcherTimer>(window, "_tick").IsEnabled && !GetField<bool>(window, "_eqOn"),
            "Expanded playback updates progress without animating hidden bars");
        SetField(window, "_dragging", true);
        Call(window, "UpdateActivity");
        Check(!GetField<DispatcherTimer>(window, "_tick").IsEnabled, "Progress timer stops during a drag preview");
        Call(window, "CancelSeek");
        SetField(window, "_playing", false);
        await (Task)Call(window, "SeekAsync", null, T(200), 0)!;
        Check(GetField<long?>(window, "_pendingPosition") == null && window.SeekArea.ToolTip.ToString()!.Contains("could not"),
            "Rejected seek restores progress and explains failure");
        window.SetExpanded(false, false);
        Check(window.Width == 400 && window.IslandClip.Rect.Width == 190 && window.Expanded.Visibility == Visibility.Hidden, "Immediate collapse clears expanded content without resizing the host");
        Call(window, "HideIsland");
        Check(!GetField<DispatcherTimer>(window, "_tick").IsEnabled && !GetField<bool>(window, "_eqOn"), "Hidden island has no rendering timers");
        window.Close();
        Check(!GetField<DispatcherTimer>(window, "_collapse").IsEnabled && !GetField<DispatcherTimer>(window, "_seekTimeout").IsEnabled,
            "Closing cleans up timers");
        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"Test host memory (includes test code): working set {process.WorkingSet64 / 1048576.0:F1} MiB; private bytes {process.PrivateMemorySize64 / 1048576.0:F1} MiB; managed {GC.GetTotalMemory(false) / 1048576.0:F1} MiB");
    }

    static async Task TestMediaAsync()
    {
        // A private, muted WAV exercises the real Windows transport API without
        // moving the user's Apple Music track or needing external test packages.
        using var wave = new MemoryStream();
        using (var writer = new BinaryWriter(wave, System.Text.Encoding.UTF8, true))
        {
            writer.Write("RIFF"u8); writer.Write(36 + 8000 * 120); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(8000);
            writer.Write(8000); writer.Write((short)1); writer.Write((short)8);
            writer.Write("data"u8); writer.Write(8000 * 120);
            var samples = new byte[8000 * 120]; Array.Fill(samples, (byte)128); writer.Write(samples);
        }
        wave.Position = 0;
        using var stream = wave.AsRandomAccessStream();
        using var source = MediaSource.CreateFromStream(stream, "audio/wav");
        using var player = new MediaPlayer { IsMuted = true, Source = source };
        player.Play();
        await Task.Delay(500);
        player.Pause();
        string title = "WinIsland test " + Guid.NewGuid().ToString("N");
        var updater = player.SystemMediaTransportControls.DisplayUpdater;
        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Title = title;
        updater.Update();
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        GlobalSystemMediaTransportControlsSession? session = null;
        for (int attempt = 0; attempt < 20 && session == null; attempt++)
        {
            foreach (var candidate in manager.GetSessions())
                if ((await candidate.TryGetMediaPropertiesAsync()).Title == title) { session = candidate; break; }
            if (session == null) await Task.Delay(100);
        }
        Check(session != null, "Private media fixture registers with Windows transport controls");
        var window = new IslandWindow(false) { Title = "WinIsland media integration tests" };
        try
        {
            window.BindSession(session);
            window.Show();
            window.SetExpanded(true, false);
            await Task.Delay(200);
            Check(window.TitleText.Text == title, "Session metadata reaches the island");
            Check(GetField<bool>(window, "_canSeek"), "Supported player enables the seek control");
            await (Task)Call(window, "SeekAsync", session, T(50), GetField<int>(window, "_trackVersion"))!;
            for (int attempt = 0; attempt < 20 && Math.Abs(player.PlaybackSession.Position.TotalSeconds - 50) > 1; attempt++)
                await Task.Delay(100);
            Check(Math.Abs(player.PlaybackSession.Position.TotalSeconds - 50) <= 1, "Seek moves the actual player to the requested timestamp");
            await Task.Delay(300);
            Check(window.PosText.Text == "0:50", "Timeline acknowledgement preserves the seek position");
            player.PlaybackSession.Position = TimeSpan.FromSeconds(80);
            // Publish an external seek just as a player's own UI would.
            player.SystemMediaTransportControls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            { StartTime = TimeSpan.Zero, EndTime = TimeSpan.FromSeconds(120), MinSeekTime = TimeSpan.Zero,
              MaxSeekTime = TimeSpan.FromSeconds(120), Position = TimeSpan.FromSeconds(80) });
            for (int attempt = 0; attempt < 30 && window.PosText.Text != "1:20"; attempt++) await Task.Delay(100);
            Console.WriteLine($"External seek: label={window.PosText.Text}; window={GetField<MediaTimeline>(window, "_timeline").Position}; session={session!.GetTimelineProperties().Position.Ticks}; pending={GetField<long?>(window, "_pendingPosition")}");
            Check(window.PosText.Text == "1:20", "External seek updates a paused island through timeline events");
            await VolumeTests.RunAudioAsync(Check);
            window.BindSession(null);
            Check(!window.IsVisible && window.ArtBrush.ImageSource == null, "Disconnecting the player hides and releases media content");
        }
        finally { window.Close(); }
    }

    static async Task InspectMediaAsync(bool seek, bool play)
    {
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        Console.WriteLine($"Media sessions: {manager.GetSessions().Count}");
        foreach (var session in manager.GetSessions())
        {
            var info = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            Console.WriteLine($"App: {session.SourceAppUserModelId}; state: {info.PlaybackStatus}; seek enabled: {info.Controls.IsPlaybackPositionEnabled}; rate: {info.PlaybackRate}");
            Console.WriteLine($"Timeline seconds: start={timeline.StartTime.TotalSeconds}; end={timeline.EndTime.TotalSeconds}; position={timeline.Position.TotalSeconds}; min={timeline.MinSeekTime.TotalSeconds}; max={timeline.MaxSeekTime.TotalSeconds}; updated={timeline.LastUpdatedTime:O}");
            var volume = await new AppVolumeService().ReadAsync(session.SourceAppUserModelId);
            Console.WriteLine($"App volume: available={volume.Available}; level={volume.Level:P0}; muted={volume.Muted}");
            if (play && session.SourceAppUserModelId.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase))
            {
                bool paused = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
                try
                {
                    Console.WriteLine($"Play accepted: {await session.TryPlayAsync()}");
                    await Task.Delay(1500);
                    var playing = session.GetPlaybackInfo();
                    Console.WriteLine($"While playing: state={playing.PlaybackStatus}; seek enabled={playing.Controls.IsPlaybackPositionEnabled}");
                }
                finally { if (paused) Console.WriteLine($"Restore paused state: {await session.TryPauseAsync()}"); }
            }
            if (!seek || !session.SourceAppUserModelId.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase)) continue;
            if (timeline.EndTime <= timeline.StartTime)
                throw new Exception("Apple Music does not currently expose a track duration.");
            long original = timeline.Position.Ticks;
            long target = Math.Clamp(original + T(5), timeline.StartTime.Ticks, timeline.EndTime.Ticks - T(1));
            bool wasPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            try
            {
                if (wasPlaying) await session.TryPauseAsync();
                bool accepted = await session.TryChangePlaybackPositionAsync(target);
                Console.WriteLine($"Seek command accepted: {accepted}; target seconds: {TimeSpan.FromTicks(target).TotalSeconds}");
                bool confirmed = false;
                for (int i = 0; i < 12; i++)
                {
                    await Task.Delay(250);
                    var actual = session.GetTimelineProperties();
                    if (Math.Abs(actual.Position.Ticks - target) < T(1)) { confirmed = true; break; }
                }
                Check(accepted && confirmed, "Apple Music confirms the requested seek in its timeline");
            }
            finally
            {
                Console.WriteLine($"Restore position accepted: {await session.TryChangePlaybackPositionAsync(original)}");
                if (wasPlaying) Console.WriteLine($"Restore playback accepted: {await session.TryPlayAsync()}");
            }
        }
    }
}
