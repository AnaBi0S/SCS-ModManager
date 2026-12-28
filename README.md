# SCS Mod Manager

[Русская версия](README.ru.md)

A mod manager for **SimCity Societies** and its expansion **SimCity Societies Destinations** (2007-2008). It installs and switches mods, and lets you make your own: replace pictures of buildings, vehicles, props and bridges, repaint roads and sidewalks, and change the ground, all without editing files by hand.

Author: **AnaBiOS**, [github.com/AnaBi0S](https://github.com/AnaBi0S). License: [free to use and change, keep the author's name](LICENSE).

![Mod list](docs/images/mods.png)

## What it can do

**Mods**
- Installs `.SCSPack` files with a button or by drag and drop. You see the contents before anything is installed.
- Switches a mod off and on, removes it, and keeps a copy so it can be installed again.
- Warns when a mod contains C# scripts, because the game compiles and runs them.
- Finds conflicts: two mods that want to put different files in the same place.
- Shows the pictures inside a mod, even while the mod is off.

**Models**
- Lists buildings, vehicles, props and plants, and bridges, with a 3D preview by day and night.
- Replaces any of their pictures. The size is adjusted and the small copy for the distant view is made automatically.
- Tells you which other models use the same picture.

**Roads**
- Replaces every road piece separately, with a top-down plan to check the joints.
- Experimental: one picture for a whole road and another for its sidewalk. Markings, relief and shine are made for you.

**Ground**
- Makes a new surface for the in-game brush from one picture.
- Rebuilds the ground of all seven map types from your grass, soil, sand and rock.
- Improves ground sharpness and close-up detail.
- Shows the ground a mod has put into the game.

**Sky**
- Replaces the day and night sky for all cities or for one city type.
- Takes a 360° panorama, six cube pictures or a picture already in the game's layout.
- Has a preview with a time-of-day slider, so you can watch the sky change from dawn to night.

The window is available in English and Russian, and follows the light or dark theme of Windows.

![Ground tab](docs/images/ground.png)

## What you need

- 64-bit Windows 10 or 11.
- Your own copy of the game. The program contains no game files.
- Nothing else: .NET is included in the installer.

The program was made and tested on Windows 11 with the Russian version of the game and Destinations installed. Other versions should work for mods, but have not been tried.

## Installation

1. Download `SCS-Mod-Manager-Setup-<version>.exe` from **Releases** on this page.
2. Run it, choose a folder, and keep the desktop shortcut checked if you want one. Administrator rights are not needed.
3. Start SCS Mod Manager. If it does not find the game, click the line under the title and choose the folder that contains `SCSDestinations.exe` or `SimCitySocieties.exe`.

**"Windows protected your PC".** The installer has no paid digital signature, so Windows may show this message. Make sure the file came from this page, then choose **More info** and **Run anyway**.

## How to use it

Close the game before changing anything, and start it again afterwards: it reads mods only at startup.

### Install a mod
Open **Mods** and drop a `.SCSPack` file on the window. If you see a warning about code, install the mod only if you trust its author.

### Replace a picture
1. Open **Models** and find the building, vehicle, prop or bridge.
2. Drop your picture on the row you want to change and check the 3D preview.
3. Enter a mod name and press **Save**.

To repaint an original, save it first with **Save the original…** and open it in any image editor.

### Repaint a road
1. Open **Roads** and choose a road.
2. In the "one picture" card choose a picture for the road, and another for the sidewalk if you like. Pictures that tile without a seam look best.
3. Press **Save**.

The country road is not supported in this mode, because grass is painted into its pictures.

### Change the ground
1. Open **Ground** and choose a grass picture. Everything else is optional.
2. Press **Build the ground** and enter a name in Latin letters.

For relief, a normal map works best (`_nor`, `_normal`, DX or GL); a height map (`_disp`, `_height`) also works, as PNG or JPG. If such a file lies next to the picture, the program finds it; without one, it makes the relief from the picture. The **?** next to "Relief" reminds you what fits. Buildings need normal maps of the DX kind. EXR is not supported. Free textures from Poly Haven and ambientCG work well.

**Ground sharpness** changes the game's exe and four shader files. The originals are saved first, neighbouring bytes are checked, and an unknown game version is left alone. The 4096 setting is experimental and needs about 200 MB more of the game's memory.

### Change the sky
1. Open **Sky** and choose which cities to change.
2. Drop a day picture, a night picture or both. For six cube pictures use the button that assembles them.
3. Move the time slider to check the result, then build the sky.

Choose a dark night picture: the game shows it at full brightness. The preview has no sun, moon or weather.

## Undoing changes

| Change | How to undo it |
|---|---|
| One mod | Switch it off or press **Remove** |
| All mods | **Remove all mods** |
| New ground | **Restore the game's ground** |
| New sky | The button on the **Sky** tab that restores the game's sky |
| Sharpness and shader | **Restore the game files**; the files become byte-for-byte the originals |

Do this **before** uninstalling the program: removing the program does not remove mods from the game. Copies of mods and original game files stay in `%LOCALAPPDATA%\ScsModManager`. Delete that folder yourself only when you no longer need them.

Make a copy of your saves before experimenting. A city painted with a surface from a mod loses that paint while the mod is off.

## Known limits

- People (their clothes and faces) and 3D models themselves cannot be replaced.
- Ground sharpness works only with the exe versions listed in [docs/GAME_NOTES.md](docs/GAME_NOTES.md).
- The 3D preview is close to the game but not identical: it has no shadows and the light is matched by eye.

## Building it yourself

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download). There are no other dependencies.

```powershell
dotnet run --project src\ScsModManager.App
dotnet run --project tests\ScsModManager.Core.Tests
dotnet run --project tests\ScsModManager.App.Tests -- shots Light
powershell -ExecutionPolicy Bypass -File publish.ps1
```

`publish.ps1` creates `dist`, `dist-portable` (with .NET inside) and, if [Inno Setup](https://jrsoftware.org/isinfo.php) is installed, the installer in `release`.

## Changing it with Claude or another AI assistant

You are welcome to adapt the program to your needs. If you publish your version, keep the author's name and link in the "About" window and add your own next to it; the [license](LICENSE) requires this. Two files hold what we learned while making it:

- [CLAUDE.md](CLAUDE.md): how the code is organised, the rules, and how to test. Claude Code reads it automatically.
- [docs/GAME_NOTES.md](docs/GAME_NOTES.md): how the game works inside, file formats, experiments and their results.

Open the folder in Claude Code and describe what you want, for example: "Read CLAUDE.md and docs/GAME_NOTES.md, then add a sidewalk pattern size setting". With another assistant, give it both files first.

## Disclaimer

This is a fan-made project. It is not affiliated with or endorsed by Electronic Arts or Tilted Mill. SimCity is a trademark of its owner. The program is provided as is, without any warranty.
