# Helicopter Doors

A Wobbly Life mod: close the side doors of the cargo helicopter and the rescue helicopter, so cargo and patients stay in.

Both helicopters have a sliding door, but in the normal game it is always open. With this mod the door slides shut and fits the hull, with a real collider, so crates and people stay inside while you fly.

## Controls

- **Red buttons**, inside and outside each helicopter: press **F** (Y on a controller) while standing at one, or grab it as usual. The game's own prompt says "Open door" or "Close door", and the button gets a yellow outline.
- **Pilot:** press **C** (D-pad Left on a controller) from the pilot's seat. The prompt shows next to the other flying controls. If you've remapped that action, your key applies.

## Install

Install it with [CWAN](https://github.com/Wobbly-CWAN/CWAN), the Wobbly Life mod manager. It brings BepInEx and [ModdingToolkit](https://github.com/Wobbly-CWAN/ModdingToolkit) along.

By hand: install BepInEx 5 and ModdingToolkit 0.4.5 or later, then unzip the release so you get `BepInEx/plugins/HelicopterDoors/HelicopterDoors.dll`.

## Online

Everyone in the game needs the mod. A player without it sees the doorway open but can't walk through it while it's shut, and sees no buttons; anyone with the mod can open it. The host runs the door, and players who join later see its current state.

## Removing the mod

The mod saves nothing. Remove it and the doors are open again, as in the normal game.

## Limits

- Compatible with game 1.1 and 1.2 only. On 1.0.0.3 and 0.9.6.5 the mod switches itself off, says so in the BepInEx log, and the doors stay open.
- Tested on the Steam exe (`Wobbly Life.exe`) on 1.1 and 1.2. Not tested yet on the Crossplay exe or Game Pass.
- If a game update changes the helicopters, the mod switches itself off the same way.
