using WinIsland;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

internal static class MediaSessionSelectionTests
{
    internal static void Run(Action<bool, string> check)
    {
        const string apple = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
        const string spotifyStore = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify";
        const string spotifyDesktop = "Spotify.exe";
        const string browser = "MSEdge";

        check(MediaSessionSelection.IsMusicPlayer(spotifyStore) && MediaSessionSelection.IsMusicPlayer(spotifyDesktop),
            "Spotify Store and desktop session IDs are recognized");
        check(MediaSessionSelection.IsMusicPlayer(apple) && MediaSessionSelection.IsMusicPlayer("iTunes.exe"),
            "Apple Music and iTunes remain supported");
        check(MediaSessionSelection.IsMusicPlayer("SPOTIFY.EXE") && !MediaSessionSelection.IsMusicPlayer(browser),
            "Player detection is case-insensitive and distinguishes generic browser sessions");

        check(Score(spotifyStore, Status.Playing) > Score(apple, Status.Paused, true, true),
            "Playing Spotify replaces paused Apple Music, even if Windows still selects Apple");
        check(Score(apple, Status.Playing) > Score(spotifyStore, Status.Paused, true, true),
            "Playing Apple Music replaces paused Spotify");
        check(Score(spotifyDesktop, Status.Playing) > Score(browser, Status.Playing, true, true),
            "Playing Spotify takes precedence over incidental browser playback");
        check(Score(browser, Status.Playing) > Score(spotifyStore, Status.Paused, true, true),
            "Playing browser media remains a fallback when music apps are paused");
        check(Score(spotifyStore, Status.Playing, true) > Score(apple, Status.Playing, false, true),
            "Windows current music player wins when both music apps are playing");
        check(Score(spotifyStore, Status.Playing, false, true) > Score(apple, Status.Playing),
            "Selection stays stable when Windows points to an unrelated player");
        check(Score(apple, Status.Playing) == Score(spotifyDesktop, Status.Playing),
            "Spotify and Apple Music have equal playback priority");
        check(Score(spotifyStore, Status.Paused, true) > Score(apple, Status.Paused, false, true),
            "Windows current music player breaks paused-session ties");
        check(Score(spotifyStore, Status.Closed, true, true) < 0 && Score(browser, Status.Paused) >= 0,
            "Closed music sessions cannot block an available fallback");
        check(Score(browser, Status.Paused) > Score(apple, Status.Stopped, true, true),
            "A stopped music app does not hide a usable paused fallback");
    }

    static int Score(string app, Status status, bool current = false, bool selected = false) =>
        MediaSessionSelection.Priority(app, status, current, selected);
}
