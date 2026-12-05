using System;
using Windows.Media.Control;

namespace WinIsland
{
    internal static class MediaSessionSelection
    {
        internal static bool IsMusicPlayer(string appId) => appId != null &&
            (appId.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0 ||
             appId.IndexOf("AppleMusic", StringComparison.OrdinalIgnoreCase) >= 0 ||
             appId.IndexOf("iTunes", StringComparison.OrdinalIgnoreCase) >= 0);

        // Playing always beats paused, so an open, paused Apple Music window
        // cannot capture Spotify's controls. Music players take precedence over
        // incidental browser media; ties follow Windows, then retain our choice.
        internal static int Priority(string appId,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus status,
            bool isCurrent, bool isSelected)
        {
            if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed) return -1;
            int priority = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? 1000 : 0;
            if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused) priority += 500;
            if (IsMusicPlayer(appId)) priority += 200;
            if (isCurrent) priority += 20;
            if (isSelected) priority += 10;
            return priority;
        }
    }
}
