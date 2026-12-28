# How SimCity Societies works inside

Notes from making SCS Mod Manager, December 2026.

Marks:
- **[V]** verified: seen in the game, or checked on files and bytes
- **[G]** stated in the official modding guide that came with the game's community (`custom_en.pdf`)
- **[C]** read from the game's code, not confirmed in the game
- **[?]** assumption

Everything was tested with the Russian version and Destinations (`SCSDestinations.exe`) on Windows 11.

## 1. The game

A 32-bit Direct3D 9 engine that can address up to 4 GB. Almost everything is stored as ordinary files.

| What | Where |
|---|---|
| Objects, prices, rules | `Data\XMLDb\**\*.xml` |
| Expansion | `DataXP1\`, same subfolders, wins over `Data` in Destinations |
| Engine constants | `Data\XMLDb\Constants\Constants.xml`, `EngineConstants.xml` |
| Behaviour, disasters | `Data\Scripts\*.cs`, `DataXP1\scripts\*.cs` |
| Textures | `Data\Graphics\Textures\{Buildings,Props,Environment,Clothing,Figures,Vehicles,interface}` |
| Models | `Data\Graphics\Models\*.xac` (EMotion FX); `_LOD` distant view, `_FLP` building plan |
| Shaders | `Data\Graphics\DXEffects\*.fx`, plain text compiled at startup |

- **[V]** The developers left about 80 help files in `Data\XMLDb` (`XML *.txt`, `info.txt`), for example `Game\Objects\BUILDINGS\XML Building.txt`.
- **[V]** Scripts are compiled by `ScriptCompiler.dll` with an old C# compiler; the libraries are `SCSLib.dll` and `SCSLibxp1.dll`.
- **[C]** The environment variable `SC5_ScriptPath` replaces the script folder.
- **[V]** In the expansion, building files are in `DataXP1\Graphics\Buildings\Models` and `DataXP1\Graphics\Buildings\Textures`.
- **[V]** A building's XML in `DataXP1` often holds only the differences; the model and icon come from `Data`. Some XML files have spaces before the declaration, which breaks a strict parser.
- **[V]** Building names: `Localization\<language>\ObjectText\BuildingText.xml`, and the same file in `DataXP1`.

### Textures
- **[V]** Suffixes: none is colour, `_bump` normals, `_spec` shine, `_ems` night glow, `_amb` or `_am` shading, `_trans` transparency. Letter case varies.
- **[V]** The `Low_` prefix is a small copy for the farthest view. Recreate it together with the main picture.
- **[V]** The texture name cannot be guessed from the building name. Read it from the `.xac`, ignoring case. The model often says `.dds` while the file is `.png`.
- **[V]** One texture may serve several models.
- **[V]** Building `_bump` maps are in DirectX format (136 checked).
- **[V]** Textures larger than the original are accepted: 1024 instead of 512 for a building and for roads.
- `interface` textures are tied to coordinates, so do not change their size or layout.

## 2. Mods

- **[V]** Files in `%PROGRAMDATA%\SimCity Societies\` win over files in the game folder. Replacing textures does not require touching the game folder.
- **[V]** Mods take effect after a restart of the game.
- **[V]** Installing: the game unpacks `Import\<mod>.SCSPack` at startup, writes the list `Import\<mod>.xml` and deletes the pack.
- **[V]** Switching off: files move to `Import\Disabled\` with the same subfolders, the list moves to `Import\Disabled\<mod>.xml`, and an empty `Import\<mod>.xml` of 0 bytes stays in place.
- **[V]** Removing in the game's own manager deletes the files with no copy left.
- **[V]** The game builds packs itself: put a list in the `Export` folder of its documents folder and start the game. `Localization` files are included.
- **[V]** A city saved with a brush surface loads without the mod, with a warning, and the painted area shows normal ground. The paint returns with the mod. **[?]** Saving the city without the mod may lose the paint for good.
- **[V]** `.SCSPack` is not registered in Windows by the game.

A list looks like this:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Package>
  <FileAdd name="Data\Graphics\Textures\Buildings\Example.png" />
</Package>
```

- **[V]** Paths in old lists may start with `\`, differ in case, or begin with `DataXP1\` or `Localization\`. Reject `..`, drive letters and `Import`.
- **[V]** In 336 old lists, 376 files are claimed by two or more mods, so a conflict check matters. Only four of those mods contain scripts.

### The .SCSPack format

**[V]** Little-endian int32 numbers. A pack written by our code was accepted by the game.

| Field | Contents |
|---|---|
| Header | `53 43 53 00` (`SCS` and zero), then the number of files |
| Each file | path length in characters; path in UTF-16LE without a final zero; unpacked size; packed size; zlib stream (`78 DA`) |
| Tail | int32: 2 × (sum of unpacked sizes + sum of packed sizes) |

The first file is the list itself, named `Import\<name>.xml`. The others follow in the order of the list. **[?]** Whether the game checks the tail is unknown. A pack made by someone else has not been compared.

### Useful code addresses
**[C]** `SCSDestinations.exe`, base 0x400000, file offset = address − 0x400000:
- `0x46CBB0` looks for `*.SCSPack`; `0x46C360` unpacks one file
- `0x5D97B0` gives the ProgramData root
- `0x6AE7F0`, `0x6AEB40` in-game mod manager; reads `//Package`, `//Description`, `//FileAdd`
- `0x5BE7D0` builds the root list: ProgramData `DataXP1`, ProgramData `Data`, `.\DataXP1`, `.\Data`

## 3. Ground

- **[V]** Seven maps: Alpine, Desert, Lush, Savannah, Temperate, TemperateRiver, Tundra. Each has `SC5T_X.png`, `_bump.png` and `_spec.png`, 2048×2048, in `Data\Graphics\Textures\Environment`.
- **[V]** A file is a sheet of 64×64 tiles, 32 pixels each. The layout is in `Data\TileMatching.xml`. A plain photo of grass cannot replace it.
- **[V]** Terrain types: 0 bare soil, 1 main grass, 3 second grass, 6 shrubs, 9 beach, 10 grass by the beach, 11 rock, 14 wet sand, 18 cliff.
- **[V]** Sheets must stay 2048. At 4096 the game still cuts 32-pixel pieces and the picture falls apart.
- **[V]** Normal maps are in DirectX format (Y down). Flip the green channel of OpenGL maps.
- **[V]** Four shaders draw the ground: `Terrain.fx`, `TerrainA.fx`, and near water `BlinnUnderWater.fx`, `BlinnUnderWaterA.fx`. Change all four, or the ground changes in patches.
- **[V]** A height or occlusion map used as a normal map makes dark purple spots. Height maps are converted to normals with steepness 0.28 (the game's own ground has 0.272).
- **[?]** Shaders placed in ProgramData were not tried, so the manager changes them in the game folder.

### Why the ground is blurry
The game glues tiles into patches on the CPU, and the patch size limits the sharpness.

- **[V]** A patch covers 128×128 tiles, so full sharpness needs a patch of 4096. At 2048 each tile gets 16×16 pixels, half of what the file has. This was measured with test sheets with 1, 2 and 4 pixel checks.
- **[V]** The graphics menu does not help: at its maximum the result was the same.
- **[V]** The limit 4096 gave full sharpness in colour and normals.
- **[V]** Memory in a built-up city over 13 minutes, address space in MB:

| Limit | Minute 2 | Minute 13 | Peak |
|---|---|---|---|
| 4096 | 2331 | 2539 | 2660 |
| 2048 | 2148 | 2303 | 2308 |

There were no crashes. **[?]** Whether memory keeps growing over hours is unknown, so 4096 is marked experimental and 2048 is the normal choice. With 2048 the manager averages the picture to 16 pixels per tile in advance.

### Exe changes
Checked together with the neighbouring bytes, which are in `GameTweaks.cs`. Any other file length or bytes means an unknown version, and nothing is changed.

| File | Offset | Game | 2048 |
|---|---|---|---|
| `SimCitySocieties.exe` (35456330 bytes) | 0x2E5051 | 85 C0 | EB 0B |
| | 0x2E505F | 03 | 02 |
| | 0x3CE2EB | 08 | 09 |
| | 0x3CD35D | 0B | 0D |
| `SCSDestinations.exe` (34932258 bytes) | 0x2F9C91 | 85 C0 | EB 0B |
| | 0x2F9C9F | 04 | 03 |
| | 0x3F6A74 | 08 | 09 |
| | 0x3F6C54 | 08 | 09 |
| | 0x3F5A6D | 0B | 0D |

For 4096 in `SCSDestinations.exe`, 0x3F6A74 and 0x3F6C54 become `0A`. The changes in `SimCitySocieties.exe` were not viewed in the game. These changes concern only ground quality and do not touch the copy protection.

### Brush surfaces
- **[V]** Described in `Data\XMLDb\Game\DECORATIVE TERRAIN SETS`, root `DecorativeTerrainTables`. One picture, an optional normal map, an icon, an XML file and a name are enough.
- **[V]** The set name must match the `String id` in `Localization\<language>\…xml` (root `StringTable`). Any file name works.
- **[V]** `tileSpan` sets the size: 8 equals 16 ground tiles. 4 and 8 were seen in the game, 16 was not.
- **[V]** Close up these surfaces are much sharper than the normal ground, because they are not glued on the CPU.

## 4. Models: the .xac format

**[V]** 4932 of 4933 models are read. `XAC `, 4 bytes (version, byte order), then chunks: type, size, version (int32 each), data.

| Type | Contents |
|---|---|
| 0, 11 | one node; all nodes at once |
| 1 | mesh |
| 3, 4 | simple material; its picture |
| 5 | material with an `.fx` shader and pictures by role |
| 7, 8, 13 | information; animation; counters |

- **[V]** Mesh layers: 0 points, 1 normals, 3 texture coordinates. The second set of coordinates is for `_Amb`. Y is up, left-handed.
- The preview uses the formulas from `Blinn.fx` and `Ambient.fx`. Sun, moon and window strength were matched by eye. `Film_8x8` holds 8×8 frames, the first one is shown.

## 5. Vehicles, props, bridges, people

- **[V]** Replacing pictures of vehicles, street props and bridges works.
- **[V]** The model names one paint (`SC5V_Van_Green`), but the game also uses the others (`_Red`, `_Blue`, `_Dirty`), which are found by file name. **[?]** How it chooses a paint, and when a vehicle becomes dirty, is unknown.
- **[C]** People: the model names only the skin. Clothes are layered by `SimWear.fx` from `XMLDb\Art\Clothing\Clothing.xml` and `Art\Model Sets\Model Sets.xml`. Not supported.

## 6. Roads

- **[V]** `XMLDb\Roads\*.xml` in `Data` and `DataXP1` name the pictures of each piece. Pictures are in `Textures\Environment`, 512×512.
- **[V]** Orientation: the straight piece runs from top to bottom, the turn joins top and left, the T piece is closed at the top. Turn lanes stand on the four sides of a four-way crossing, but not at a T.
- **[V]** The sidewalk lies over the edge of the road picture and does not squeeze it. At a crossing it covers only the corners.
- **[C]** Asphalt and concrete (financial centre) share one sidewalk picture.
- **[?]** The country road, the transition to it and the dead end were not seen in the game.

### One picture for the whole road
**[V]** Seen in the game on `SC5A_AsphaltCrackedworn`: no seams at the crossing, markings and relief in place. Other roads passed only the file checks.

- Markings are taken by brightness from `SC5A_Asphalt` and laid over the new surface.
- The soil in the transition to the country road is recovered by comparing two pairs of pictures. The average difference from the original is 0.13-0.24 of 255 on eight roads and three climates.
- All four edges of the tile are made equal and mirrored, so pieces join at any rotation, even if the picture does not tile.
- Colour is 1024×1024, relief comes from the picture, shine is even and equal to the old average.
- **[V]** Sidewalk: colour up to 512×1024 with proportions kept, relief 256×512 from the same picture, even shine. The seams of the game's slabs disappeared.

## 7. Sky

- **[C]** The dome is `Data\Graphics\Models\SC5_Skybox.xac` with the shader `e_SkyDome.fx`. Layers in order: sky colour (stars at night), sun, moon, clouds.
- **[C]** The sky colour is not a picture. It is a gradient of `SkyLow`, `SkyMid`, `SkyHigh` by hour from `XMLDb\Art\LightingSets\*.xml`, which also holds `cloudAlpha`, the visibility of the day picture.
- **[V]** Replacing the pictures through ProgramData works: `SC5S_*_Good Weather` by day, `SC5S_Night` at night. A city without buildings uses the `Default` set.
- **[V]** A picture holds two strips of 180° each and is seen from inside, so it must be mirrored. The bottom of a strip is the horizon, the top is the zenith. Hills hide the lowest part.
- **[V]** The night picture is drawn at full brightness, so paint it dark. The day picture stays faintly visible over it.
- **[V]** The change between day and night is gradual.
- **[?]** Not tried: bad weather, other sets, custom `LightingSets`, sun and moon.

## 8. Distant view

- **[C]** `VideoSettings` in `Constants.xml` has `TextureLODDistance` (25/32/39/50) and `LODDistance` (50/90/160/320), one number per quality level.
- **[V]** Raising them to 1000 in a copy placed in ProgramData did not make distant buildings sharper. **[?]** The path `./Data/XMLDb/Constants` is written directly in the exe, so the game probably reads this file only from its own folder.

## 9. Lessons

- Judge only by the game. An emulator run and our own renders both promised more sharpness than the screen showed.
- When a measurement is odd, check the assumption about scale first. The blur was explained by a patch twice as wide as expected.
- Test one change at a time and write down how to undo it before starting.
- Solid test colours answer "which file is used here" in one screenshot.
