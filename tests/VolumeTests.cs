using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinIsland;

internal static class VolumeTests
{
    sealed class FakeVolume : IAppVolumeService
    {
        public readonly List<(string App, float Level)> Writes = new();
        public TaskCompletionSource<AppVolumeState>? PendingWrite;
        public bool FailRead;
        public Task<AppVolumeState> ReadAsync(string appId) => FailRead
            ? Task.FromException<AppVolumeState>(new IOException("Device disconnected"))
            : Task.FromResult(new AppVolumeState(true, appId == "Spotify.exe" ? .6f : .2f, false));
        public Task<AppVolumeState> SetAsync(string appId, float level)
        {
            Writes.Add((appId, level));
            return PendingWrite?.Task ?? Task.FromResult(new AppVolumeState(true, level, false));
        }
    }

    public static async Task RunUiAsync(Action<bool, string> check)
    {
        const string apple = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
        check(AppVolumeService.Matches(apple, "AppleMusic", apple), "Packaged player matches its exact Windows identity");
        check(!AppVolumeService.Matches(apple, "AppleMusic", "Different.App!App"), "Similar process name cannot redirect packaged player volume");
        check(AppVolumeService.Matches("Spotify.exe", "spotify", null!), "Desktop Spotify process matching is case-insensitive");
        check(!AppVolumeService.Matches("Spotify.exe", "SpotifyHelper", null!), "Unrelated helper names are not guessed as the selected player");
        check(!AppVolumeService.Matches("MSEdge", "msedge", null!) && !AppVolumeService.Matches("", "Spotify", null!),
            "Unmapped players never fall back to browser or system volume");

        var service = new FakeVolume();
        var window = new IslandWindow(false, service) { Title = "WinIsland volume tests", IsHitTestVisible = false };
        try
        {
            window.SetVolumeTarget("Spotify.exe");
            await window.RefreshVolumeAsync();
            check(window.VolumeSlider.IsEnabled && window.VolumeSlider.Value == 60 && service.Writes.Count == 0,
                "Loading an app's volume updates the slider without writing volume");
            window.VolumeSlider.Value = 35;
            window.VolumeSlider.Value = 50;
            window.VolumeSlider.Value = 72;
            await window.RefreshVolumeAsync();
            check(service.Writes.Count == 1 && Math.Abs(service.Writes[0].Level - .72f) < .001,
                "Rapid slider changes combine into the latest requested app volume");
            window.VolumeSlider.Value = 22;
            window.SetVolumeTarget(apple);
            await window.RefreshVolumeAsync();
            check(service.Writes.Count == 1 && window.VolumeSlider.Value == 20,
                "Switching players discards the previous player's queued drag");
            window.SetVolumeTarget("Spotify.exe");
            await window.RefreshVolumeAsync();
            service.PendingWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.VolumeSlider.Value = 42;
            Task write = window.RefreshVolumeAsync();
            window.SetVolumeTarget(apple);
            service.PendingWrite.SetResult(new AppVolumeState(true, .42f, false));
            await write;
            check(!window.VolumeSlider.IsEnabled && service.Writes.All(w => w.App == "Spotify.exe"),
                "In-flight volume completion cannot control or overwrite a new player");
            service.PendingWrite = null;
            await window.RefreshVolumeAsync();
            check(window.VolumeSlider.Value == 20, "New player gets its own volume after an old request completes");
            service.FailRead = true;
            await window.RefreshVolumeAsync();
            check(!window.VolumeSlider.IsEnabled && window.VolumeText.Text == "—", "Missing audio device disables volume gracefully");
            service.FailRead = false;
            window.SetVolumeTarget("Spotify.exe");
            window.Show();
            window.SetExpanded(true, false);
            await window.RefreshVolumeAsync();
            window.TitleText.Text = "Midnight City";
            window.ArtistText.Text = "Volume slider preview";
            window.PosText.Text = "0:50";
            window.DurText.Text = "3:12";
            window.ProgressScale.ScaleX = 50.0 / 192;
            window.UpdateLayout();
            var row = window.VolumeRow.TransformToAncestor(window.Expanded).TransformBounds(new Rect(window.VolumeRow.RenderSize));
            check(row.Top >= 120 && row.Bottom <= 160 && window.VolumeSlider.ActualWidth > 150,
                "Volume slider fits below the seek bar with a usable drag area");
            var bitmap = new RenderTargetBitmap(800, 320, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(window);
            Directory.CreateDirectory("artifacts");
            using var image = File.Create("artifacts/volume-slider-preview.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(image);
            window.SetExpanded(false, false);
            var timer = (System.Windows.Threading.DispatcherTimer)typeof(IslandWindow)
                .GetField("_volumeRefresh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            check(!timer.IsEnabled, "Collapsed island stops volume refresh work");
            window.Close();
            check(!timer.IsEnabled, "Closing the island stops volume timers");
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    record SessionState(uint Pid, float Volume, bool Muted);
    static Dictionary<string, SessionState> ReadSessions()
    {
        var result = new Dictionary<string, SessionState>();
        CoreAudio.VisitSessions((control, volume) =>
        {
            if (control.GetProcessId(out uint pid) != 0 || control.GetSessionInstanceIdentifier(out string id) < 0 ||
                volume.GetMasterVolume(out float level) < 0 || volume.GetMute(out bool muted) < 0) return;
            result[id] = new SessionState(pid, level, muted);
        });
        return result;
    }

    static Dictionary<string, (float Volume, bool Muted)> ReadEndpoints()
    {
        var result = new Dictionary<string, (float Volume, bool Muted)>();
        CoreAudio.VisitDevices(device =>
        {
            object endpointObject = null!;
            try
            {
                Guid iid = typeof(IEndpointReadback).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out endpointObject));
                var endpoint = (IEndpointReadback)endpointObject;
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out float level));
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out bool muted));
                Marshal.ThrowExceptionForHR(device.GetId(out string id));
                result[id] = (level, muted);
            }
            finally { CoreAudio.Release(endpointObject); }
        });
        return result;
    }

    public static Task RunAudioAsync(Action<bool, string> check) => Task.Run(async () =>
    {
        using var silentOutput = new SilentAudioOutput();
        uint testPid = (uint)Environment.ProcessId;
        var before = ReadSessions();
        for (int attempt = 0; attempt < 20 && !before.Values.Any(s => s.Pid == testPid); attempt++)
        {
            await Task.Delay(100);
            before = ReadSessions();
        }
        var endpointsBefore = ReadEndpoints();
        check(endpointsBefore.Count > 0 && before.Values.Any(s => s.Pid == testPid), "Private muted fixture has a real Windows audio session");
        try
        {
            var state = AppVolumeService.ForProcesses(pid => pid == testPid, .37f);
            check(state.Available && Math.Abs(state.Level - .37f) < .001, "App volume sets and reads back 37% through Core Audio");
            var after = ReadSessions();
            var endpointsAfter = ReadEndpoints();
            check(endpointsBefore.Count == endpointsAfter.Count && endpointsBefore.All(pair =>
                endpointsAfter.TryGetValue(pair.Key, out var value) && value == pair.Value),
                "All system output-device volume levels and mute states stay unchanged");
            check(before.Where(pair => pair.Value.Pid != testPid).All(pair =>
                after.TryGetValue(pair.Key, out var value) && value == pair.Value),
                "Other applications' session volumes and mute states stay unchanged");
            check(before.Where(pair => pair.Value.Pid == testPid).All(pair =>
                after.TryGetValue(pair.Key, out var value) && value.Muted == pair.Value.Muted),
                "Adjusting app volume preserves its existing mute state");
            check(!AppVolumeService.ForProcesses(_ => false, .9f).Available,
                "An unmatched app produces no volume control instead of a master-volume fallback");
        }
        finally
        {
            CoreAudio.VisitSessions((control, volume) =>
            {
                if (control.GetProcessId(out uint pid) != 0 || pid != testPid ||
                    control.GetSessionInstanceIdentifier(out string id) < 0 || !before.TryGetValue(id, out var original)) return;
                Guid context = Guid.Empty;
                Marshal.ThrowExceptionForHR(volume.SetMasterVolume(original.Volume, ref context));
            });
        }
    });

    // Readback only, in the test assembly. Reserved slots preserve the native
    // endpoint vtable; the production assembly has no endpoint-volume interface.
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEndpointReadback
    {
        [PreserveSig] int Reserved0(IntPtr pointer);
        [PreserveSig] int Reserved1(IntPtr pointer);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int Reserved3(float value, IntPtr context);
        [PreserveSig] int Reserved4(float value, IntPtr context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int Reserved7(uint channel, float value, IntPtr context);
        [PreserveSig] int Reserved8(uint channel, float value, IntPtr context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int Reserved11([MarshalAs(UnmanagedType.Bool)] bool value, IntPtr context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
