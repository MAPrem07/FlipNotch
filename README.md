<p align="center">
  <img src="docs/demo.gif" width="880" alt="FlipNotch slides down from the top of the screen, flips the monitor from the PC to the Mac and back, then hides again">
</p>

<p align="center">
  <b>Flip one screen between your Windows PC and your Mac.</b><br>
  No reaching for the monitor's buttons. No internet, no account, no tracking.
</p>

<p align="center">
  <a href="https://github.com/MAPrem07/FlipNotch/releases/latest/download/FlipNotch.exe"><img src="assets/b-windows.svg" width="280" alt="Download for Windows"></a>
  <a href="https://github.com/MAPrem07/FlipNotch/releases/latest/download/FlipNotch.dmg"><img src="assets/b-mac.svg" width="280" alt="Download for Mac"></a>
  <a href="https://github.com/MAPrem07/FlipNotch/releases/latest/download/FlipNotch-Guide.pdf"><img src="assets/b-guide.svg" width="280" alt="Download the picture guide"></a>
</p>

FlipNotch hides at the top edge of your Windows screen. Move the mouse there, a tiny retro screen slides down, and one click sends the monitor to the other computer. The command travels through the video cable.

## <img src="assets/h-need.svg" width="880" alt="What you need">

- **Both computers plugged into one monitor**, each with its own cable (see [which cables work](#which-cables-work)).
- **DDC/CI turned on** in the monitor's own menu. It is usually already on.
- **Windows 10 or 11.** For the Mac app: an M1 chip or newer and macOS 12 or newer.

### Which cables work

| Connection | Works? |
|---|---|
| HDMI, DisplayPort, DVI, VGA, USB-C straight to the monitor | Yes, if the monitor supports DDC/CI |
| Simple adapters, such as HDMI to DVI or USB-C to HDMI | Usually |
| VGA adapters, docks, KVM switches | Depends on the model: some pass the command on, some block it |
| Wireless displays, USB docks that use DisplayLink | Usually not |

If one computer's cable blocks the command, install FlipNotch on the other one: on most monitors, one working cable is enough to switch both ways. FlipNotch lists the inputs your monitor reports, repeats messages that get lost, and says in its menu when a cable blocks it.

## <img src="assets/h-windows.svg" width="880" alt="Set up Windows">

1. Put `FlipNotch.exe` in a folder where it can stay, such as Documents, and double-click it.
2. The app has no paid certificate, so Windows may show "Windows protected your PC". Click **More info**, then **Run anyway**.
3. Right-click the orange icon by the clock. Under **PC is plugged into** and **Mac is plugged into**, tick the sockets you use.
4. In the same menu, click **Start with Windows**.

## <img src="assets/h-mac.svg" width="880" alt="Set up Mac">

You may not need this: on most monitors, the PC can switch both ways.

> [!NOTE]
> The Mac app has not been tested on a real Mac yet. If you try it, please [open an issue](https://github.com/MAPrem07/FlipNotch/issues) and say how it went.

1. Open `FlipNotch.dmg` and drag FlipNotch onto Applications.
2. Install the free helper [m1ddc](https://github.com/waydabber/m1ddc). With [Homebrew](https://brew.sh), run `brew install m1ddc` in Terminal.
3. Open FlipNotch. macOS blocks it the first time: go to **System Settings > Privacy & Security** and click **Open Anyway**. Before macOS 15, right-click the app and choose **Open**.
4. Choose the socket the PC uses, then click **PC** or **Mac**.

The Mac version is a small window with PC and Mac buttons. The notch, brightness and themes are Windows only.

## <img src="assets/h-use.svg" width="880" alt="How to use it">

| Do this | What happens |
|---|---|
| Push the mouse to the top middle of the main screen | FlipNotch slides down |
| Click **PC** or **MAC** | The monitor switches |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>M</kbd> | Show the Mac |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>P</kbd> on the PC's keyboard | Show the PC |
| Click the gear | Brightness, contrast, theme and night mode |

<p align="center"><img src="docs/settings-amber.png" width="480" alt="Settings page with brightness and contrast bars"></p>

**Night mode is on at first.** It dims the monitor to 30% from 21:00 to 07:00. To stop it, untick **Dim at night** in the menu by the clock.

## <img src="assets/h-themes.svg" width="880" alt="Four themes">

| Amber LCD | Green phosphor |
|:---:|:---:|
| ![Amber theme](docs/notch-amber.png) | ![Green theme](docs/notch-green.png) |
| **Game Boy** | **IBM paper white** |
| ![Game Boy theme](docs/notch-gameboy.png) | ![Paper white theme](docs/notch-paper.png) |

## <img src="assets/h-uninstall.svg" width="880" alt="Uninstall">

**Windows:** in the menu by the clock, untick **Dim at night** and **Start with Windows**, then click **Exit**. Delete `FlipNotch.exe` and the folder `%APPDATA%\FlipNotch`.

**Mac:** move FlipNotch to the Bin, then run `rm ~/.flipnotch-inputs` in Terminal. `brew uninstall m1ddc` removes the helper.

## <img src="assets/h-build.svg" width="880" alt="Build it">

On Windows there is nothing to install:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File tests\run.ps1
```

The tests use a fake monitor, so your screen is not switched. For the Mac disk image, run `pip install pycdlib`, then `python mac/build_dmg.py`. The logo and the pixel headings are drawn by the scripts in `assets`.

## <img src="assets/h-credits.svg" width="880" alt="Credits">

Made by **mahimazadprem** ([github.com/MAPrem07](https://github.com/MAPrem07)). Free to use and change under the [MIT licence](LICENSE).

The PC and Mac pictures in the app are pixel-art tributes to the classic Windows and Apple logos, which are trademarks of their owners. FlipNotch is not affiliated with Microsoft, Apple, Nintendo or IBM.
