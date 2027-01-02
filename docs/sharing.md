# Sharing

You can let family watch your library from their own PC or [Android phone](#android). Sharing is off until you turn it
on in the **Sharing** page, and the app must stay running, in the tray at least, for people to connect. It works
through ReelCabin on both sides.

<p align="center">
  <img src="screenshots/sharing-network.png" alt="Your PC and a family PC connect through the router inside your home network. A friend's PC connects through the internet and TCP port 47880, forwarded on the router. Every connection is encrypted." width="600">
</p>

**Sharing security** on the Sharing page opens the app's guide at this picture, drawn with your port.

## Set it up

1. Turn sharing on. It listens on port `47880` over HTTPS, and on UDP `47880` for devices looking for it. It refuses
   what arrives over a network Windows calls Public. The first time, Windows asks to let ReelCabin add a firewall rule
   for Private networks. Choose **Yes**. When the firewall blocks ReelCabin, or lets it in on Public networks too, the
   Sharing page says so and offers **Allow** or **Private only**. **Open firewall settings**, under **Connection**,
   opens Windows' list of allowed apps.
2. Choose **Add person** and pick the folders they may see.
3. They install ReelCabin from the [latest release](https://github.com/feluminais/ReelCabin/releases). Windows
   SmartScreen warns once, because the installer is unsigned.

Then connect their PC in one of two ways.

## On your own network

This needs a router and no internet. Without internet, copy the installer over on a USB drive.

1. On the Sharing page, choose **Add nearby device** on their row, or in the dialog that shows their invite. A 6-digit
   code appears. It lasts 10 minutes, works once and stops working after 3 wrong tries.
2. On their PC, choose **Join a shared library** (in Sharing, **Connect**), then **Find on this network**.
3. They pick your library, type the code and choose a password.

If the list stays empty, check that both PCs are on the same network (a guest Wi-Fi keeps them apart), that Windows
calls that network Private on your PC and that the code is still showing. **Enter address** connects by this PC's address,
which the Sharing page shows under **Connection**. A VPN that Windows calls Public needs **Allow connections on Public
networks**, in the same place.

## From anywhere else

1. Under **Connection**, enter your public address (a name or IP that reaches this PC) and save. Forward TCP port `47880`
   to this PC on your router.
2. Create an invite and send it. It lasts 24 hours and works once.
3. They choose **Join a shared library** (in Sharing, **Connect**), paste the invite and choose a password.

Invites carry this PC's addresses on your network and the public one, plus a home address if you typed one.

## What they get

They browse, search and play from your library, and their progress and collections are their own. A device unused for 90
days is signed out, and signing back in takes the password. If your router gives this PC a new address, their PC finds
it again on the same network.

Each person's row on the Sharing page has a **Can download** switch under their folders. It starts on, and lets their
devices save a copy of a file to watch later. With it off they can still play everything they see. A download shows in
**Watching now** as "Downloading" and counts as one of the person's streams.

An [addon](features.md#addons) can let their devices play your files at a lower quality, for a connection too slow for
the original. This PC converts the video while they watch, at most two at a time, and keeps nothing on its disk.
**Watching now** shows the quality after the position. Players outside the app always get the original file.

A download can be smaller too, for people who may download. This PC first makes the smaller copy, one at a time, in a
temporary file that goes away after the download, and at the latest half an hour after the device last asked for it.

Without internet they can still browse, play and keep their progress. This PC fetches posters and episode pictures ahead
of time, for the seasons it already knows. Searching outside your library needs internet.
Files that a symbolic link or junction brings into a folder are skipped, and the Sharing page counts them. Replacing your
certificate means everyone needs a new invite. If this PC connects to someone else's server for a while, sharing comes back
on when you switch back to your own library.

## Android

A phone or tablet with Android 10 or newer can join your library with the ReelCabin app. It browses, plays and
downloads from your library and keeps its own progress, like a PC that joins.

### Install the app

The app comes as an APK file on GitHub, outside Google Play. It has its own version numbers and its own releases,
tagged `android-v…`, apart from the desktop app's. Each of those releases has two APKs:

- `reelcabin-<version>.apk` for most phones and tablets, the ones with a 64-bit processor (arm64-v8a).
- `reelcabin-<version>-armeabi-v7a.apk` for older devices with a 32-bit processor. Use it when Android refuses to
  install the other one.

1. Open the [Releases page](https://github.com/feluminais/ReelCabin/releases) on the phone and pick the newest release
   tagged `android-v…`. Download its APK.
2. Open the downloaded file. Android asks whether the browser or file manager you opened it from may install apps.
   Allow it in the screen that opens, then go back and choose **Install**.

Google Play Protect may warn about the app, because it hasn't seen it before. A newer APK installs over the old one and
keeps the sign-in and downloads. You can turn the install permission off again afterwards in the phone's settings,
under the apps that may install unknown apps.

### Pair the phone

Choose **Add person** on the Sharing page first, as for a PC. The phone then joins in one of two ways.

On your own network, with the phone on the same Wi-Fi as this PC:

1. On the Sharing page, choose **Add nearby device** on their row. A 6-digit code appears.
2. Open ReelCabin on the phone. **Join a shared library** lists your library under **Nearby**. Tap it.
3. Type the code and choose a password. Someone who already set a password on another device enters that one instead.

If **Nearby** stays empty, check that the phone isn't on a guest Wi-Fi, that Windows calls the network Private on this
PC and that its firewall allows ReelCabin on Private networks.

From anywhere else, set up the connection as under [From anywhere else](#from-anywhere-else), then send them an invite.
They paste it into **Paste the invite** on the phone, tap **Continue** and choose a password.

With the phone next to this PC, tap **Scan QR code** instead and point the phone at the code in the invite dialog. The
phone goes straight on to the password. The code works once: when a device has used it, the dialog says so and the
code goes. The scanner comes from Google Play services. On a phone without them, paste the invite.

### On the phone

- Home, Movies and Shows work as on a PC. Tap **Play** on a title's page to watch in the built-in player.
- Search finds titles, people, genres and titles that aren't in the library. A person's page has their photo,
  biography and titles. Names under **Cast and crew** on a title's page open the same page.
- **More like this**, at the bottom of a title's page, lists similar titles from the library. It needs a connection.
- **Director**, **Year** and **Years** under the search box narrow a search. **Browse results** opens everything that
  matches on one page.
- The filter button on Movies, Shows and a page of results narrows the posters by what the person watched, genre, actor,
  director or creator, decade, rating, length and language.
- Press and hold a poster for **Add to collection**, **Reset progress**, **Remove from Continue watching** and **Remove from
  Recently added**.
- **Collections** are at the bottom of Home. They open with no connection too, as they were last loaded. Changing one
  needs a connection.
- **Saved**, on Home, keeps movies and shows for later. Tap a title in Search that isn't in the library and choose
  **Save**. Press and hold a title on Home or the Saved page for **Remove from Saved**. Each person has their own list, and
  yours on the phone is the one on this PC.
- **Reorder**, on the Collections page and inside a collection, puts things in your own order: hold one and drag it, then
  tap **Done**. **Sort** switches between that order and names. **Add titles** inside a collection lists the library.
  Press and hold a collection for **Folder colour**. A collection with **Auto-add** shows its matches on the phone too;
  its filters are set in ReelCabin on a PC.
- **Settings > Player** picks **Built-in**, **Third-party player** or **Ask each time**. **Third-party player** on a title hands
  the file to VLC, mpv-android or another video player on the phone.
  VLC, mpv-android, MX Player, Just Player and Next Player tell the app where you stopped. With any other player the
  app asks "Did you finish?".
- **Ends at**, in the built-in player, is the time the film ends at the playing speed. Where this PC knows when the
  closing credits start, tap it to switch between the end with and without them.
- **Next episode** appears when the closing credits start, or in the last 90 seconds where that isn't known.
- With a quality [addon](features.md#addons) on this PC, the height in the player's bottom row, such as **1080p**, opens
  **Quality**: **Auto**, **Original** or a lower one. **Auto** picks once, when the film starts or when you choose it.
  **Quality** also shows how fast the film arrives, and **Test speed** measures the connection. Downloads and files that
  are already small have no **Quality**.
- **Settings > Playback > Quality and connection** turns **Quality** off. The two rows under it set the quality films start at
  on the home network and away from home.
- **Download** on a movie or episode, or **Download season** on a show, saves a copy on the phone when the person's
  **Can download** switch is on. Turning **Can download** off blocks new downloads. Copies already saved stay on the
  phone. **Downloads** plays those files with no connection, and the progress reaches this PC
  the next time the phone connects. Signing out on the phone asks first, then deletes the downloads.
  With a quality addon and **Quality and connection** on, **Download quality** asks for the quality first. For a lower one
  the phone shows "Preparing on the PC" until this PC has made the copy, then downloads it.
- **Episode ratings** on a show's page opens a page with every episode's rating. Tap one for its votes, air date and
  description.
- The three-dot menu of a title, an episode or a file has **Media info** and **Set audio & subtitles**. The second picks
  what the built-in player starts that title with, instead of the languages in **Settings**. The choice stays on the
  phone.
- [Watch together](#watch-together) works in the built-in player: **Join** on Home, or **Watch together** on a file
  on a title's page. A room always opens the built-in player, whatever **Settings > Player** says.

## Watch together

You and the people who watch your library can watch one file together, each in their own player on their own PC.
Sharing must be on, and anyone connected can open a room. Each person's progress saves as it does when they watch
alone.

1. Open a title's page and press **Watch together** beside Play, or choose **Watch together** in an episode's right-click
   menu. The file opens paused in your player, where you last stopped, and you are the host.
2. The built-in player shows the participants over the film. With any other player the **Watch together** window opens
   with the title, participants and room activity. Close the library window to send it to the tray. Open the room again
   from the tray menu or the shortcut above the library.
3. The others see a line such as "Anna is watching Dune" on Home and press **Join**. Home lists a room to the people
   whose folders hold its file.
4. When the participants are ready, the host presses **Start**. Until then every player stays paused.

Someone who joins later opens the file where the others are.

By default anyone can play, pause or seek for everyone. The host can switch **Playback controls** to **Host only**.
Use the menu beside a participant to restrict their playback controls or block their account from this room. A block
removes all of that account's devices from the room until the host presses **Unblock**. Manage library streaming access
in **Sharing**.

If someone's player runs out of video, the room can pause for them: after about a second when they use the built-in
player, after 3 seconds with any other. Playback resumes when they have caught up, they leave, 30 seconds pass, or the
host presses **Continue**. The room can wait for them again after they've played in sync for 30 seconds.

The built-in player stays in step by playing a little faster or slower for a while. Any other player skips once it is more
than 2 seconds off.

When an episode of a show ends and the next episode is there to play, the host gets **Next episode**. It opens the
next episode for everyone, paused at its start, and the host presses **Start** again. Anyone whose folders don't hold
that episode leaves the room.

A room has a chat. In the built-in player on a PC, press **Chat** in the row of controls, or Enter to write a message. On
the phone, tap the room's status at the top of the player and choose **Chat**. New messages show over the video for a few
seconds: **Settings > Playback > Chat over the video** turns that off. The sharing PC keeps a
room's last 200 lines in memory, never on disk, and they are gone when the room ends. Someone the host blocks can no
longer read or write in it.

To leave, press **Leave**, close the player or play another file. After **Leave** the player stays open and
stops following the others. If the host leaves, the person who has been in the room longest becomes host. Turning
sharing off ends every room.

Watch together works when the player picked in **Settings** is one [ReelCabin detects](players.md). With a program
picked through **Other program…**, **Watch together** and **Join** open nothing and the status panel says "Choose a
player from the list in Settings to watch together." Media Player and Movies & TV play files on this PC only, so they
work for the person whose PC shares the library.
With sharing off it says "Turn sharing on to watch together."

If the connection to the sharing PC drops, the player keeps playing and the room shows "Out of sync. Reconnecting."
ReelCabin rejoins the room when the connection returns. After 15 seconds without contact the others go on without
you, and if you were the host, the role passes on as if you had left.

Away from your home network, your upload speed is the limit. Each person outside it streams the file from this PC on
their own, so a 36 GB remux of a 2 h 20 min movie needs about 34 Mbit/s of upload for each of them.

## What protects you

| Protection | How it works |
| --- | --- |
| Encrypted connection | HTTPS (TLS 1.2 or 1.3) with your PC's own certificate. A PC that joins remembers it and connects only to it, so nobody in between can read the traffic or pose as your PC. |
| Invites | Random, usable once, valid for 24 hours. Only a hash of the code is stored. |
| 6-digit codes | Valid for 10 minutes and 3 tries, and only from your own network. The code itself is never sent (J-PAKE). |
| Passwords | At least 10 characters, stored as salted PBKDF2 hashes. A new one is refused if it's a common password, a common word or the account's name with only digits and symbols around it, a short block repeated, or a run such as `1234567890`. 5 wrong tries lock a name for 15 minutes, and 20 lock an address for an hour. The Sharing page shows addresses with wrong passwords. |
| Devices | Each has its own token, which you can sign out. A device unused for 90 days is signed out, and changing a password signs out the other devices. |
| Phones | The token is kept encrypted under a key in the phone's Android keystore. Another player on the phone gets a local address with a random path. The token and this PC's address stay inside the app. |
| Your files | People see the folders you choose and can't change or delete files. Folder paths and your API keys stay on your PC. Hidden titles, files waiting in **Needs review** and files behind links that lead outside a folder are left out. |
| Discovery | Answers only your own network, and gives the library's name only while a code is showing. |
| Public networks | Connections and discovery over a network Windows calls Public are refused, unless **Connection > Allow connections on Public networks** is on. If Windows won't say what a network is, ReelCabin accepts the connection and the Sharing page says so. |
| New versions | Once a day ReelCabin asks GitHub for the latest release and announces a newer one on the status bar. |

## What can still happen

| Risk | What it means |
| --- | --- |
| Someone else uses an invite first | For a new person, whoever opens the invite chooses the password. The **Sharing log** shows who joined. |
| A stranger gets in the way | Someone who can reach your PC can lock a name's sign-in, or use several addresses to fill every connection for a while. A locked name's signed-in devices keep working. |
| An old version stays installed | A new version may fix a security problem. ReelCabin installs nothing by itself. |
| A library you don't trust | A viewer's player opens the files the server sends. Connect only to someone you trust. |

## Staying safe

- Keep the firewall to Private networks. The Sharing page says when it lets ReelCabin in on Public ones.
- Share only with people you know.
- Send each invite in a private chat, and cancel the ones nobody used.
- Use long passwords that you use nowhere else.
- Forward TCP port `47880` only if someone outside your home needs it. Never forward anything else for ReelCabin.
- Check the **Sharing log** when something seems off.
- Install a new version when the status bar announces one.
- Turn sharing off when nobody needs it.
