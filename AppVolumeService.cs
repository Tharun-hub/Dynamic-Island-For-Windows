using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace WinIsland
{
    internal readonly record struct AppVolumeState(bool Available, float Level, bool Muted);

    internal interface IAppVolumeService
    {
        Task<AppVolumeState> ReadAsync(string appId);
        Task<AppVolumeState> SetAsync(string appId, float level);
    }

    // ISimpleAudioVolume controls an application's session, NOT the output
    // device. No endpoint-volume setters or media volume keys exist in this path.
    internal sealed class AppVolumeService : IAppVolumeService
    {
        static readonly Guid EventContext = new Guid("6AE74EAD-A5B5-4A37-B947-072F465383CB");
        static readonly string[] DesktopPlayers = { "Spotify", "AppleMusic", "iTunes" };

        public Task<AppVolumeState> ReadAsync(string appId) => Task.Run(() => Execute(appId, null));
        public Task<AppVolumeState> SetAsync(string appId, float level) => Task.Run(() => Execute(appId, level));

        AppVolumeState Execute(string appId, float? level)
        {
            if (string.IsNullOrWhiteSpace(appId)) return default;
            var matches = new Dictionary<uint, bool>();
            return ForProcesses(pid =>
            {
                if (matches.TryGetValue(pid, out bool match)) return match;
                try
                {
                    using var process = Process.GetProcessById((int)pid);
                    match = Matches(appId, process.ProcessName, GetAppId(pid));
                }
                catch { match = false; }
                matches[pid] = match;
                return match;
            }, level);
        }

        internal static bool Matches(string appId, string processName, string processAppId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return false;
            // Packaged apps must match their complete identity, not a substring.
            if (appId.Contains('!')) return string.Equals(appId, processAppId, StringComparison.OrdinalIgnoreCase);
            // Only explicit desktop player aliases are safe to map by name.
            // A browser's media tab cannot be isolated via its process volume.
            foreach (string player in DesktopPlayers)
                if ((string.Equals(appId, player, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(appId, player + ".exe", StringComparison.OrdinalIgnoreCase)) &&
                    string.Equals(processName, player, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static AppVolumeState ForProcesses(Func<uint, bool> matches, float? requested)
        {
            if (requested.HasValue && !float.IsFinite(requested.Value)) return default;
            float? level = requested.HasValue ? Math.Clamp(requested.Value, 0, 1) : null;
            int found = 0;
            float maximum = 0;
            bool allMuted = true, failed = false;
            try
            {
                CoreAudio.VisitSessions((control, volume) =>
                {
                    // S_FALSE is also rejected: cross-process audio sessions
                    // cannot be confidently attributed to one application.
                    if (control.GetProcessId(out uint pid) != 0 || pid == 0 ||
                        control.IsSystemSoundsSession() != 1 || !matches(pid)) return;
                    if (control.GetState(out int state) != 0 || state == 2) return; // expired
                    if (level.HasValue)
                    {
                        Guid context = EventContext;
                        if (volume.SetMasterVolume(level.Value, ref context) < 0) { failed = true; return; }
                    }
                    if (volume.GetMasterVolume(out float actual) < 0 || volume.GetMute(out bool muted) < 0)
                    { failed = true; return; }
                    found++;
                    maximum = Math.Max(maximum, actual);
                    allMuted &= muted;
                });
            }
            catch (Exception ex) { Trace.TraceWarning("App volume unavailable: {0}", ex.Message); return default; }
            return new AppVolumeState(found > 0 && !failed, maximum, allMuted);
        }

        static string GetAppId(uint pid)
        {
            using var handle = OpenProcess(0x1000, false, pid); // QUERY_LIMITED_INFORMATION
            if (handle.IsInvalid) return null;
            uint length = 0;
            if (GetApplicationUserModelId(handle, ref length, null) != 122 || length > 1024) return null;
            var value = new StringBuilder((int)length);
            return GetApplicationUserModelId(handle, ref length, value) == 0 ? value.ToString() : null;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder value);
    }
}
