# Nightfall

A real first-person view for Among Us.

The moment the Werewolf from **Unknown's Collection** transforms, every living player leaves the
top-down view and stands in the middle of the map: the map as a 3D model with baked light, fellow
players as figures in the room, a torch in hand. The Werewolf gets the opposite deal: no light, red
predator vision, and his own claws in frame.

Nightfall is a standalone BepInEx plugin. It modifies neither The Other Roles nor Unknown's
Collection, it only reads their state via reflection. If UC is missing, Nightfall still loads and
stays quiet.

This mod is not affiliated with Among Us or Innersloth LLC, and the content contained therein is
not endorsed or otherwise sponsored by Innersloth LLC. Portions of the materials contained herein
are property of Innersloth LLC. © Innersloth LLC.

## Installation

1. [The Other Roles](https://github.com/TheOtherRolesAU/TheOtherRoles) must be installed.
   [Unknown's Collection](https://github.com/DaUnknown-0/UnknownsCollection) is optional, but it is
   what supplies the Werewolf whose transformation triggers Nightfall.
2. Download the latest `Nightfall.dll` from the
   [Releases page](https://github.com/DaUnknown-0/Nightfall/releases/latest).
3. Drop it into `<Among Us>/BepInEx/plugins/`.
4. Start the game.

The built-in updater then checks this repo's GitHub releases on the main menu on its own. On the
first start the mod also downloads the map packages (see "Maps and packages"), about 370 MB in
total, in the background.

---

## Maps and packages

The first-person view exists on eleven maps. Each one is a package, a single file
`BepInEx\nightfall-models\<key>.nf2`:

| Key | Map |
|---|---|
| `skeld`, `mira`, `polus`, `airship`, `fungle` | the five maps of the base game |
| `museum`, `wald`, `park`, `graveyard`, `villa`, `train` | maps added by other mods, used when that map is played |

- **Download:** the packages are published as release files of
  [Nightfall-Models](https://github.com/DaUnknown-0/Nightfall-Models). On every start the mod checks
  each file against the size and SHA-256 built into this version (`Render\Nf2Catalog.g.cs`) and
  fetches what is missing or different, one after the other, streamed straight to disk
  (`Render\Nf2Fetch.cs`). A package that does not match is never opened.
- **Own artwork only:** every package is built by a script from the map's measured floor plan. All
  textures are generated; no sprite, texture or photograph of the game is inside.
- **Fairness:** the handshake carries the key and the start of the SHA-256 of the package a player
  would use. The view only switches on when every player in the lobby reports the same package, so
  nobody plays on a different world. Without a package the view stays off on that map; there is no
  second, worse way of drawing it.
- **Limits per package:** 350,000 triangles, 120 draw calls, 6 colour textures and 4 glow textures,
  40 MB. A package beyond them is refused instead of being allowed to take the frame rate down for
  the whole lobby.

### What a package contains

A `.nf2` file is a ZIP archive:

| Entry | Contents |
|---|---|
| `meta.json` | rooms (name, indoor or outdoor, outline), lamps, doors, animations, fog, ambient light, sky |
| `scene.glb` | the geometry with its materials. The prefix of a material name decides how it is drawn: `lit_` takes the light of the scene, `self_` is always at full brightness (screens, signs), `add_` is added on top (glow, flames) |
| `height.bin` | the height of the walkable floor in a 0.1 unit grid |
| `tex\<n>.dds` | the textures, block compressed, so they go to the graphics card without being unpacked in memory |

Named nodes move: `door_<id>` slides with the game's door, `spin_<id>` and `bob_<id>` are
animations from `meta.json`, `ride_platform` follows the Airship's moving platform.

The light of the lamps is baked into the colour textures, and what glows in the dark (windows,
screens, lanterns, fire) is baked into a second set of textures that is added on top when the
lights are out. A player figure is 1.0 high, the eye sits at 0.72.

## Controls

| Key | Effect |
|---|---|
| **Mouse** | turns the view and tilts it: up 55 degrees, down 30 |
| **WASD** | walks relative to the view (`Nightfall / RelativeMovement`) |
| **Alt** (held) | releases the cursor, for clicking a button |
| **F9** | forces the first-person view for testing. It bypasses the handshake, but not the four locks below |

With a task, a meeting, the chat or the map open (the sabotage map too) the view freezes and the
cursor is released, so that a click on a console does not yank the player around.

## Settings

`BepInEx\config\com.tormod.nightfall.cfg`:

| Key | Default | Meaning |
|---|---|---|
| `Nightfall / Enabled` | `true` | first-person view at all. Off: this player counts as a player without Nightfall |
| `Nightfall / Mode` | `WerewolfOnly` | only the fallback when TOR is missing. With TOR the host option "Nightfall: 3D Mode" decides |
| `Nightfall / RequireEveryone` | `true` | only if everyone in the lobby has the mod and the same package |
| `Nightfall / RelativeMovement` | `true` | W walks forward instead of north |
| `Look / HorizontalFieldOfView` | `105` | horizontal field of view in degrees (60 to 110) |
| `Look / TorchRange` | `13` | torch range in world units |
| `Look / MouseSensitivity` | `3.2` | how far the view turns per unit of mouse movement |
| `Look / InvertY` | `false` | mouse up looks down |
| `Look / Antialiasing` | `4` | edge smoothing (1 = off, 2, 4 or 8 samples). Changes sharpness only |
| `Keys / ShowKeyOnButton` | `true` | print the key in the top right corner of every ability button |
| `Keys / AlwaysOn` | `true` | assign and label keys outside the view as well |

`Look / RenderWidth` and `Look / GpuWorld` are still read from old config files and have no effect:
the picture is always drawn at screen resolution on the graphics card.

### The 3D mode

With The Other Roles installed, the host option **Nightfall: 3D Mode** in the General tab decides
for the whole lobby:

| Mode | Effect |
|---|---|
| **Werewolf Only** | the view comes up while the Werewolf is transformed and goes away when it reverts |
| **Always** | the whole round is played in first person |
| **Never** | the feature is off |

### Flares and visible torches

Two more host options in the General tab, both **Off** by default:

| Option | Effect |
|---|---|
| **Nightfall: Flares Per Player** (Off / 1 / 2 / 3) | the middle mouse button (config `Flares / Key`) throws a flare a few steps ahead, stopped by the first wall. It burns for 30 seconds and lights floor and walls for everyone. A player next to a burning flare can be seen like a player next to a lamp of the map. The transformed wolf cannot throw |
| **Nightfall: Visible Torches** (Off / On) | the torches of the other living players light pools on the walls and floor where they point, plus a small point at the hand while the torch faces you. Picture only: who can be seen is still decided by your own torch, the lamps and the sight radius |
| **Nightfall: Torch Glow Beyond Sight** (Off / On) | also shows the point at the hand and soft pools of players out in the dark, so a torch gives its bearer away from afar |

### Where the view stays off on principle

Four locks stand before everything else, before the debug key and before the 3D mode:

| Lock | Why |
|---|---|
| **Ghost** | a ghost's remaining game is tasks and watching, neither survives a corridor |
| **Meeting, voting, exile** | the head must not follow the cursor that is voting |
| **End of round** | between the win condition and the scene change the end screen is already drawn |
| **Map without a shared package** | without a package that everyone has there is no world to show |

Inside a vent the game's own top-down view is shown, outside it the first-person view returns.

## How the picture is made

A mod cannot compile shaders, so the renderer works with the three shaders the game ships and does
everything else with geometry and blend modes (`Render\NfRenderer.cs`).

- **Own render target.** A command buffer draws the package into a render texture at screen
  resolution, and one quad shows it. The game's own world is only hidden, never changed, and is
  back the moment the view goes off.
- **Light as a buffer.** Darkness is collected in a half-resolution buffer: ambient light, the
  torch as a cone of spherical shells, a soft spill around the player, and the lamps of the map as
  volumes. The picture is the baked colour times that light, plus the baked glow in the dark.
- **Torch.** A bright core, a wide soft penumbra and a falloff with distance, without a hard edge.
- **Fog** in depth, from spherical shells, in the colour the package sets.
- **Sky** behind everything in outdoor rooms.
- **Figures** are billboards made from snapshots of the real player figures, with hat, skin, visor
  and pet.
- **Predator vision** maps the light onto a cold-to-hot ramp for the transformed Werewolf.

**A better machine draws sharper, never further or brighter.** Who can be seen is decided on the
CPU by rules that are the same for everyone (`Render\NfLight.cs`): distance against the light
radius, a free line through the game's own colliders, and enough light at the other player's spot.
The graphics card only decides how good it looks.

### Measured

Radeon RX 6700 XT, 1920x1080, VSync off, Freeplay: frame time of the whole game per frame while
standing in ten rooms of the map and looking two ways in each, once the view has settled. The first
spot after switching on is slower (5 to 10 ms on average), because shaders and player pictures are
created there for the first time.

| Map | 0.4.1 | this version | peak memory |
|---|---|---|---|
| `skeld` | 11 to 25 ms | 2.2 to 2.7 ms | 1,378 MB |
| `mira` | not measured | 2.1 to 3.3 ms | 1,364 MB |
| `polus` | not measured | 2.2 to 2.7 ms | 1,427 MB |
| `airship` | not measured | 2.1 to 2.9 ms | 1,471 MB |
| `fungle` | not measured | 2.3 to 3.5 ms | 1,602 MB |
| `museum` | 12.5 to 43 ms | 2.1 to 3.5 ms | 1,559 MB |
| `wald` | not measured | 2.2 to 3.0 ms | 1,688 MB |
| `park` | not measured | 2.2 to 3.2 ms | 1,590 MB |
| `graveyard` | not measured | 2.1 to 2.8 ms | 1,444 MB |
| `villa` | not measured | 2.4 to 3.1 ms | 1,614 MB |
| `train` | not measured | 2.3 to 2.9 ms | 1,588 MB |

0.4.1 was measured on `skeld` and `museum` only, each with its 3D model on the graphics card.
Among Us is a 32-bit process, so memory is the tighter limit. The last column is the peak
private memory of the game with the view on; with 0.4.1 it was 1,686 MB on `skeld` and 1,672 MB on
`museum`. Single values vary by about 100 MB between runs. A package loads in 0.7 to 1.1 seconds.

## The roles of the three mods in first person

The Other Roles, Unknown's Collection and TOR - Forgotten Fixes bring over sixty roles between them.
Two mechanisms carry them into this view without knowing any single role.

**The world relay (`WorldRelay.cs`).** Every world object of these mods is a bare game object at
the root of the scene with sprite renderers under it: a trap, a portal, a relic, a trace. Twice a
second the relay walks the sprite renderers of the scene, skips what Nightfall draws itself (ship,
players, pets, bodies) and the HUD, and shows everything else as billboards at its place in the
world. A new role shows up in first person on the day it shows up in the game. The relay reads the
live renderers, so it cannot show anything the game has hidden from this player.

**The keys (`NightfallKeys.cs`).** In first person the mouse turns the head instead of pointing, so
a key is the only way to fire an ability. Nightfall gives every ability button of the three mods a
key of its own, keeps the keys the mods already use (Q for kill, F for the ability), resolves
collisions between buttons that can meet in one round, and prints the key in the top right corner
of the button.

**Rides (`NightfallRides.cs`).** On the Airship's moving platform, on ladders and on the Fungle's
zipline the eye follows the ride and not the ground underneath.

**Cameras (`SurveillanceGuard.cs`).** The camera minigame keeps its feed when the player stands in
the view of a camera himself.

## Layout

| Part | Job |
|---|---|
| `Render\Nf2Package.cs` | finds, checks and reads a map package, on a worker thread |
| `Render\Nf2Catalog.g.cs`, `Render\Nf2Fetch.cs` | the published packages and their download |
| `Render\NfWorld.cs` | meshes, textures, doors, animations, floor height |
| `Render\NfLight.cs` | the light rules shared by picture and visibility |
| `Render\NfRenderer.cs` | builds the frame: culling, light buffer, fog, sky, hand, markers |
| `NightfallView.cs` | owns the screen: the frame's parameters, figures, the hidden game world |
| `AvatarCapture.cs` | snapshots of the player figures for the billboards |
| `NightfallControls.cs` | turns the head with the mouse, converts movement into view-relative motion |
| `NightfallState.cs` | decides when the world flips, handshake included |
| `NightfallOptions.cs` | the 3D mode as a host-synced TOR option |
| `NfExtraOption.cs`, `NightfallFlares.cs`, `NightfallTorches.cs` | the flare and the visible torches with their host options |
| `WorldRelay.cs` | brings the world objects of the roles into frame |
| `NightfallKeys.cs` | gives every ability a key and writes it onto the button |
| `NightfallRides.cs` | platform, ladders, zipline |
| `NightfallUpdater.cs`, `ReleaseFeed.cs` | the updater |
| `NightfallDiag.cs` | the automatic test, only with the environment variable below |

**Automatic test:** with the environment variable `NIGHTFALL_DIAG` (never set in a normal game) a
freeplay switches the view on by itself. `gpu` stands the player in up to ten rooms and measures
every frame, `bilder` saves pictures of a fixed set of views and of a tour through the rooms of the
package, `features` runs doors, vents, light sabotage, ghost and meeting. Results go to
`BepInEx\nightfall-diag`. `NF_EXTRAS_DIAG=flare` or `torches` runs the self test of the flare or of the visible torches (pictures in `BepInEx\nf-extras`). `NIGHTFALL_MODELS_DIR` points the mod at another package folder; that
folder is then used as it is, without catalogue check and without download.

## State

Version 0.4.1.1 is a rebuild from the ground up: the renderer, the package format and all eleven
maps are new. The software renderer of the earlier versions and its hand-built worlds are gone;
their development log is in the history of this repository up to tag `v0.4.1`.

Checked in the game, in freeplay: loading and drawing of all eleven packages, doors, vents, light
sabotage, the ghost and meeting locks, figures with hat, skin, visor and pet, the world relay.

Not checked yet:

- an online round with several players: handshake with `RequireEveryone`, a Werewolf night
- the rides on the Airship and the Fungle, and the animated rides of `park`
- the three name tag abilities (Maniac's bomb carrier, Silencer's marking, Witness' red killer
  name) are missing outside the meeting, because there are no names above heads in first person
- Security Guard's cameras hang under the ship instead of at root level and fall through the relay

## License

GPL-3.0-or-later, see `LICENSE`.
