English | [한국어](README.ko.md) | [日本語](README.ja.md)

# VRDMX

**A virtual arcade cabinet for playing Dance Maniax in VR**

YouTube: [\[VR Dance Maniax\] VRDMX Project Released](https://www.youtube.com/watch?v=DwTYuw1Actc)

<img src="docs/images/cabinet.jpg" width="480" alt="The cabinet in the virtual arcade">

A Unity project made for playing Dance Maniax with a VR headset and controllers. It works together with an emulator (MAME) running on the same PC. You can record your play, and in the replay a VRM avatar recreates your movements.

This is an unofficial fan project, not affiliated with or endorsed by the original game's maker. The app and the repository contain no emulator or game data; you need an emulator and your own legally obtained copy of the game.

## Contents

- [Requirements](#requirements)
- [Getting started](#getting-started)
- [Controls](#controls)
- [Settings menu](#settings-menu)
- [How it works](#how-it-works)
- [Recording and replay](#recording-and-replay)
- [MAME plugin](#mame-plugin)
- [Opening the Unity project](#opening-the-unity-project)
- [Other notes](#other-notes)
- [Repository layout](#repository-layout)
- [Credits](#credits)
- [License](#license)

## Requirements

- PC with Windows 10 or later
- A PC VR headset and its two controllers
  - Tested with Meta Quest 3 over Steam Link and Air Link. The app uses OpenXR, so other headsets may work too, but they have not been tested.
  - The buttons are set up for Meta (Oculus) Touch controllers; others may need a controller binding in SteamVR.
- A recent MAME (0.275 or newer, the latest is best)
  - Tested with official MAME 0.289 and arcade64 0.289.7.
- Your own game data
- For rendering replay videos only: [ffmpeg](https://ffmpeg.org/) (see [Installing ffmpeg](#installing-ffmpeg))

## Getting started

1. Download the zip from the [Releases](../../releases) page and extract it anywhere.
2. Copy the `plugins/vrdmx` folder from the extracted files into MAME's `plugins` folder (see [MAME plugin](#mame-plugin)). You only need to do this once, and it turns on by itself.
3. Start the game in MAME.
4. Connect the headset to the PC (Steam Link, Air Link or the like), then run `VRDMX.exe`. We recommend starting it after Dance Maniax has finished booting in MAME. They still connect on their own if started in the other order.
5. The first time in VR, the app offers to measure your arm length: stretch both arms forward and hold both triggers for a second. You can also do it later from the settings menu.
6. Play the game with the cabinet's controls. The SELECT, START and TEST buttons and the coin slot work by putting your hand on them and pulling the trigger.

Windows may show a warning when you start the app, because it is not code-signed.

If the game screen does not show, look at the `MAME:` status on the Basic tab of the settings menu. `not connected` means the plugin is missing or off, or the game is not running.

### If the headset is not found

The app uses the OpenXR runtime that Windows has set as the default, like most PC VR apps. If the app starts in desktop mode although the headset is connected, the default is probably another runtime than the one your headset runs on (for example Meta's while you play through SteamVR).

- SteamVR: **SteamVR > Settings > OpenXR > Set SteamVR as OpenXR Runtime**
- Meta Horizon Link: **Meta Horizon Link app > Settings > General > OpenXR Runtime > Set Meta Horizon Link as active**

Then start the app again.

## Controls

### VR

| Control | Action |
|---|---|
| Put a hand under a sensor | Press the sensor. Your arms, estimated from where the controllers are, press it too |
| Index finger on a cabinet button, pull the trigger | Press the button (SELECT, START, TEST, coin) |
| B on the right controller | Open / close the settings menu (point and pull the trigger to click) |
| Hold X on the left controller (1 s) | Stand in front of the cabinet |
| Hold the left stick pressed in (1 s) | Start / stop recording (see [Recording and replay](#recording-and-replay)) |

### Desktop

Without a headset the app runs in desktop mode, where you can check the connection to the emulator or watch replays. You can also press the sensors and buttons from the keyboard.

**Game controls**

| | Player 1 | Player 2 |
|---|---|---|
| Upper sensors (left, right) | Q W | E R |
| Lower sensors (left, right) | A S | D F |
| SELECT (left, right) | Z X | C V |
| START | 1 | 2 |
| Coin | 3 |  |
| TEST | 4 |  |

**App controls**

| Control | Action |
|---|---|
| F1 | Open / close the settings menu |
| F2 | Switch between first and third person |
| F3 | Hide / show the status display at the top left |
| F7 | Open the recordings |
| F9 | Start / stop recording |
| Drag with the right mouse button | Look around |

To use desktop mode while a headset is connected, start `VRDMX (desktop).bat` instead of `VRDMX.exe`.

## Settings menu

Open it with B on the right controller, or F1. Changes are saved automatically. Next to its title it shows the frame rate and, in VR, the headset's refresh rate; it turns orange when the frame rate falls below the headset's. A setting you have changed (except arm length and language) gets a ↺ button, which puts just that one back to its default.

<img src="docs/images/settings-en.png" width="720" alt="The Basic and Advanced tabs of the settings menu">

| Tab | Setting | What it does |
|---|---|---|
| Basic | Stand in front of the cabinet | Moves and turns you to the play position |
| Basic | Cabinet height | Raises or lowers the cabinet together with its sensors. 0 is the real machine; change it if the sensors feel too high or low |
| Basic | Show sensor ranges while playing | When off, they show only while the menu is open |
| Basic | Sensor range width | Width of the sensor columns (5 cm by default). Raise it if the sensors feel too narrow, lower it if they go off when you did not mean them to |
| Basic | Cabinet lights | Turns the cabinet's lights on or off |
| Advanced | Arms cover the sensors too | Lets your arms set off the sensors as well as your hands |
| Advanced | Arm length | Shoulder to wrist. Measure it by stretching, take it from your height, or use the slider. Until you set it, it is estimated from your height |
| Advanced | Hand judgment width, Arm judgment thickness | How large the hands and arms count as. Shown in orange while the Advanced tab is open |
| Advanced | Arm look | **Glowing blue** (default) or **Flat blue** |
| Advanced | Language | System, English, Korean or Japanese |
| Advanced | Graphics quality | **Low**, **Medium** or **High**. VR and desktop mode each keep their own. The first start picks one by itself from the graphics card's memory. Lower it if the frame rate drops |

## How it works

```
controllers → app (sensor judgment) → vrdmx plugin → the game in MAME
cabinet screen, lamps ← app ← vrdmx plugin ← the game in MAME
```

- **Sensors**: each player has four sensors, two overhead and two at waist height. A sensor reacts to anything below it, so its hit area is a column under it. A hand or arm entering the column presses the sensor, and leaving it releases it. The sensors are placed from measurements of a real machine.
- **Input and lamps**: the app sends sensor presses to the MAME plugin on the same PC, so they arrive even when the MAME window is not focused. The plugin sends the game's lamp outputs back, and the cabinet's sensor and button lights follow them.
- **Screen and sound**: the plugin sends the game's finished frames straight to the app. The MAME window may be covered or minimized. The sound does not pass through the app; it plays straight from MAME.
- **Arms**: the hands follow the controllers and the fingers bend with grip and trigger; the shoulders and elbows are estimated from the headset and the controllers. For judgment, a hand is a round disc along the palm.
- **Cabinet buttons**: the button a hand is on gets an outline, so you can tell which one you are aiming at. Aim between a player's SELECT left and right buttons to press both at once (for commands that hold both while pressing START). The TEST button and the coin slot on the coin door show a label while a hand is on them.

## Recording and replay

You can record your play and watch it later on the desktop, with an avatar doing your moves in front of the cabinet, and turn it into a video. Three default avatars are included, and you can add VRM avatars of your own.

<img src="docs/images/replay.jpg" width="720" alt="A replay and its menu">

### Recording

Hold the left stick pressed in for 1 second to start, and again to stop (F9 in desktop mode). The app records the headset and controller movement, the sensor and button inputs, and the game's picture and sound, which it gets through the MAME plugin. Each recording is a folder in `Recordings` next to `VRDMX.exe`. The recording status shows above the cabinet's monitor.

A recording takes about 40 MB per minute. Ones you no longer need can be removed with **Delete** in the replay menu.

### Watching

Replays play in desktop mode: start `VRDMX (desktop).bat` (or the app without a headset), then click **Watch recordings** at the top right or press F7. F1 shows or hides the replay menu.

| Key | Action |
|---|---|
| Space | Play / pause |
| ← → | 1 second back / forward (Shift: 5 seconds) |
| , . | One frame back / forward |
| Home | To the start |
| Page Up / Page Down | Older / newer recording |
| 1-9 | Camera angles (Shift+1-9 stores the current view there); right-drag turns, the wheel zooms |
| F | First person: through the avatar's eyes; the wheel tilts the view |
| Tab | Free camera: hold the right mouse button to look, W A S D and Q E to move (Shift: faster) |
| 0 | Back to the normal view |
| H | Show only the buttons and sensors of the cabinet, to film from the front |
| F10 | Save a screenshot |
| F11 | Render a video (F11 or Esc while rendering cancels) |
| F7 | End the replay |

The main items in the replay menu:

- **Name**: a name for the recording, shown in the list. Click it, type, and press Enter.
- **Delete**: sends the open recording to the Windows recycle bin, after asking. The videos and screenshots made from it are in its folder and go with it.
- **Your hands**: shows your real hands in blue where the controllers were: **Off**, **Hands**, or **Hands and arms** (as you saw them while playing).
- **Show the avatar**: turn it off to see only the cabinet and your hands.
- **Avatar**: one of the three default avatars, or a `.vrm` file of your own put in the `Avatars` folder next to `VRDMX.exe`. Check the avatar's license before you publish a video made with it.
- **Cabinet lights**, **Sensor ranges**, **Speed**, **Volume**.
- **Video and screenshots**: the size (up to 4K) and shape (wide or tall), and for videos also the frame rate, motion blur and which part of the recording to render. Videos are made frame by frame with the game's sound and saved in the recording's `renders` folder, screenshots in `screenshots`. Motion blur makes rendering take several times longer. Videos need ffmpeg (see [Installing ffmpeg](#installing-ffmpeg)).

The avatar, the cabinet lights and the sensor ranges, and the avatar settings under **Advanced** are kept per recording.

### Installing ffmpeg

Only rendering videos needs it. The replay menu shows the same steps with buttons while ffmpeg is missing.

1. Download [ffmpeg-release-essentials.zip](https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip).
2. Open the zip and go into its `bin` folder.
3. Copy `ffmpeg.exe` next to `VRDMX.exe`. The app finds it by itself a few seconds later.

If ffmpeg is already installed on your PC, there is nothing to do.

### Good to know

The avatar's build differs from yours, so parts of its body may not be exactly where yours were. The app corrects for this by itself to make the result look natural, and you can adjust the correction under **Advanced** in the replay menu.

## MAME plugin

The `vrdmx` plugin connects MAME and the app. It presses the game's sensor inputs and sends the cabinet lamps and the game screen to the app. For recordings it also has MAME write the game's sound to a file. It is in `plugins/vrdmx` in the app's folder, and in `tools/mame/plugins/vrdmx` in the repository.

### Install

1. Copy the `vrdmx` folder into the `plugins` folder next to your MAME executable, so that the MAME folder has `plugins/vrdmx/init.lua` and `plugins/vrdmx/plugin.json`.
2. Start the game in MAME. The plugin turns on by itself once it is in the folder. The app connects on its own and its status text shows `MAME: connected`.

If you copied or changed the plugin while MAME was running, restart MAME for it to take effect.

If the app does not connect, check that the plugin is on. It does not turn on by itself if you turned it off before, or if plugins are disabled in MAME altogether.

- Official MAME: turn on **VRDMX input link** in **General Settings > Plugins**.
- ARCADE / arcade64: in **Default Game Options > Miscellaneous II**, tick **Enable internal LUA plugins**, and if `vrdmx` is not in the **Enabled plugins** list, add it with **Select a plugin**.
- Command line: `mame dmx2majp -plugins -plugin vrdmx` (the game's set name may differ in your MAME).

The plugin only talks to the same PC (127.0.0.1): port 25731 for input and lamps, 25732 for the screen.

### When it runs, and turning it off

The plugin works only in the Dance Maniax games (`dmx`, `dmxa`, `dncfrks`, `dmx2m`, `dmx2majp`), which it knows by their sensor inputs. In any other game it opens no port, presses nothing and does no work per frame.

To turn it off for Dance Maniax as well:

- for one run: `mame dmx2majp -noplugin vrdmx`
- for good: turn it off on the plugin settings screen above (in ARCADE, take `vrdmx` out of **Enabled plugins**), or set `vrdmx` to `0` in MAME's `plugin.ini`

The change takes effect the next time MAME starts.

### Compatibility

- Use **MAME 0.275 or newer, preferably the latest**. The game itself is marked as not working in every MAME version, and its sound was reported fixed only in 0.275. Tested with official MAME 0.289 and arcade64 (0.289.7).
- Other MAME builds of 0.275 or newer that support Lua plugins may work, but have not been tested. Builds that do not load plugins, such as RetroArch's MAME cores, do not work.
- On a MAME version the plugin does not support, it shows an error and stays off.

## Opening the Unity project

From here on, this page is about opening the repository in Unity. You do not need any of it just to play.

1. Open the `Unity` folder in Unity 6.3 LTS (6000.3).
2. Run **VRDanceManiax > Setup > Enable OpenXR (Windows)** once.
3. Open the `Assets/Scenes/Play` scene and enter play mode. The MAME side is the same as for the app.

**VRDanceManiax > Build App (Windows)** builds the app into `Builds/Windows`.

In the editor, recordings go to `Recordings` and your avatars are read from `Avatars`, both at the top of the repository (git-ignored).

## Other notes

YouTube: [I Made Dance Maniax in VR.](https://www.youtube.com/watch?v=mTdvzMpOCk0)

The YouTube video above was made with this app's replay feature, with extra trackers connected to follow the body's movement. Connecting extra trackers is not finished yet, so this version supports tracking with the headset and two controllers only.

## Repository layout

- `Unity/`: the Unity project. Play scripts are in `Assets/Scripts/Core`, recording and replay in `Assets/Scripts/Studio`, editor tools in `Assets/Editor/Setup`.
- `tools/mame/plugins/vrdmx/`: the MAME plugin.

## Credits

This project was inspired by the video [\[VR DanceManiax\] Titan Course \[Test\]](https://www.youtube.com/watch?v=-tT7i3TTLMw) by sys573.

The app uses these three avatars by VRoid Project (pixiv), from VRoid Hub, as its default avatars (their names inside the app in brackets):

- "β Ver AvatarSample_1" (ダークネス渋)
- "β Ver AvatarSample_2" (ビビ_WSU)
- "千駄ヶ谷 篠" / Sendagaya Shino (千駄ヶ谷篠)

All three are released under [CC0](https://creativecommons.org/publicdomain/zero/1.0/): free to edit and use.

This project was developed with the help of Anthropic's Claude Code.

## License

VRDMX is released under the [MIT License](LICENSE). The licenses of the libraries it uses are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

The rights to the Dance Maniax name and game belong to KONAMI and any other respective owners, and are not covered by this project's license.
