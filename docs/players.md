# Players

ReelCabin has a player of its own, the built-in player, which plays a film inside its window. It also detects MPC-HC,
MPC-BE, mpv, mpv.net, VLC, PotPlayer, Kodi, Media Player and Movies & TV, and tracks progress and resumes in all of
them. You can also browse to any `.exe` to launch files without progress tracking.

| Player | Play from ReelCabin | Resume | Progress saved while you watch | Followed when you open it yourself | Watch together | Tested with |
| --- | --- | --- | --- | --- | --- | --- |
| Built-in player | Yes | Yes | Yes | No | Yes | libmpv 0.42.0-303, 2026-12-26 |
| MPC-HC | Yes | Yes | Yes | With its web interface on | Yes | 2.8.5, 2026-12-03 |
| MPC-BE | Yes | Yes | Yes | With its web interface on | Yes | 1.9.3, 2026-12-03 |
| mpv | Yes | Yes | Yes | With `input-ipc-server` set | Yes | 0.42.0, 2026-12-03 |
| mpv.net | Yes | Yes | Yes | With `input-ipc-server` set | Yes | 7.1.2, 2026-12-03 |
| VLC | Yes | Yes | Yes | With its web interface and password set | Yes | 3.0.24, 2026-12-03 |
| PotPlayer | Yes | Yes | Yes | Yes | Yes | 26.10.21, 2026-12-03 |
| Kodi | Yes | Yes | Yes | Yes | Yes | 21.3, 2026-12-03 |
| Kodi from the Microsoft Store | Yes | Yes | Yes | Yes | Yes | 21.90.952.0, 2026-12-04 |
| Media Player | Files on this PC | Yes | Yes | Yes | Files on this PC | 11.2609.11.0, 2026-12-03 |
| Movies & TV | Files on this PC | Yes | Yes | Yes | Files on this PC | 10.26091.10011.0, 2026-12-03 |
| Any other program | Yes | No | No | No | No | |

**Tested with** is the newest version the tests have run against the real player, and the day they passed.
[Following a player you opened yourself](#following-a-player-you-opened-yourself) has the setup for
**Followed when you open it yourself**.

How ReelCabin talks to each player it starts:

| Player | Through |
| --- | --- |
| Built-in player | libmpv, inside ReelCabin. Your `mpv.conf` is not read. |
| MPC-HC | Its remote-control messages (slave mode). Default settings work. |
| MPC-BE | The same messages as MPC-HC, which it is a fork of |
| mpv | JSON IPC over a named pipe |
| mpv.net | The same JSON IPC as mpv |
| VLC | Its web interface on localhost |
| PotPlayer | Messages to its window. Default settings work. |
| Kodi | JSON-RPC on port 9090 of this PC. Default settings work. |
| Media Player, Movies & TV | Windows media controls, on Windows 10 1809 and later |

Players are found in the standard install folders, the registry's uninstall entries and `PATH`; Media Player, Movies
& TV and Kodi from the Microsoft Store are found among the installed Microsoft Store apps. You install those players
yourself.

The built-in player plays until you pick another one in **Settings**. A player picked there stays picked. A build from
source has the built-in player once [libmpv is fetched](development.md#windows-release). When no player is found, **Settings** and
the status panel say so.

Position is saved every few seconds, on pause, at the end of the stream and when the player closes. A file counts as
watched at 90% of its duration. A file stopped before that point stays in progress.

A player that opens the file and never reports back has no position to save. When it closes, the status panel says
that it reported no progress, and ReelCabin asks whether you finished.

## What each player does differently

- **The built-in player** offers the subtitle files beside a film as tracks, also when the film comes from someone
  else's library.
- **mpv.net** opens the other files of the folder as a playlist and plays the next one when a file ends.
- **PotPlayer** moves to the keyframe before the position you seek to, so it can land a few seconds early.
- **Kodi** runs once per PC. A Kodi that is open takes the file, and stays open when ReelCabin stops playing.
- **Kodi** gets the file through its remote control on port 9090. "Couldn't connect to Kodi" a minute after it
  started means the port did not answer: turn on *Allow remote control from applications on this system* under
  *Settings › Services › Control*, and close any other program that uses port 9090.
- **Kodi from the Microsoft Store** is used when the Kodi from kodi.tv is not installed.
- **Media Player and Movies & TV** play files that are on this PC. A file from someone else's
  [shared library](sharing.md) is a stream, and these two fail with "Media Player can only play files on this PC".
  An app that is open takes the file, and is left open and paused when ReelCabin stops playing.
- **Media Player and Movies & TV** tell Windows their position every five seconds. ReelCabin counts the time in
  between, so a position it saves can be half a second off.
- **PotPlayer, Kodi, Media Player and Movies & TV** start a file playing. When
  [watch together](sharing.md#watch-together) opens a file paused, they play for a moment first.

## Following a player you opened yourself

Start the player the way you always do, and ReelCabin notices, attaches and records progress for any library file
you play. With **Follow players I open myself** on (the default), it looks every few seconds for a player started outside ReelCabin.
Some players have to be set up to listen:

- **mpv and mpv.net:** add this line to `mpv.conf` and restart the player.

  ```
  input-ipc-server=\\.\pipe\reelcabin-mpv
  ```

- **MPC-HC and MPC-BE:** turn on the web interface under *Options › Player* and enter its port in Settings (default 13579).
- **VLC:** turn on *Web* under *Interface › Main interfaces* (show all settings), set its Lua password, and enter the port
  (default 8080) and password in Settings.
- **PotPlayer and Kodi:** no setup. Kodi answers while *Allow remote control from applications on this system* is on
  under *Settings › Services › Control*, which is its default.
- **Media Player and Movies & TV:** no setup. The app tells Windows the name of the file without its folder, so the
  file is recorded when exactly one file in your library has that name. For a file with a title tag, Media Player
  gives the tag in place of the name, and that file is recorded only when the two are the same.

Only files in your library are recorded.
