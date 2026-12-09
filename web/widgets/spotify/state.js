// Gemeinsamer Zustand des Spotify-Widgets; die Module lesen und schreiben ihn direkt.
export var S = {
  codeRaw: null, conn: null, rt: null, token: null, exp: 0, refreshing: null, authFailed: false,
  me: null, playlists: [], playlistsAt: 0, loadingLists: false,
  pb: null, itemUri: null, coverUrl: null, coverIdx: 0,
  base: 0, baseAt: 0, duration: 0, playing: false,
  liked: false, likeApi: null,
  pollTimer: null, pollGen: 0, backoffUntil: 0, lastErrToast: 0, dragging: false
};
// Darstellung aus den Einstellungen (widget.js)
export var cfg = { dyn: true, bgArt: true, accent: '#1ed760' };
