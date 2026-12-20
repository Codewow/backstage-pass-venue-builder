# Backstage Pass Venue Builder

A venue show builder for your own Clone Hero-format songs, as a Backstage Pass mod: lighting palettes, performer
moods, camera cuts (steered by performer focus / avoid), spotlights, sing-alongs and special-effect triggers, on a
timeline. It saves `backstage_venue.json` next to the song's chart; the
[Backstage Pass song loader](https://github.com/Codewow/backstage-pass) plays that file instead of its generated show.
MIT licensed (see `LICENSE`).

## Screenshots

![Editing a show live during a song: lighting, mood and camera cuts on the timeline.](docs/screenshots/venue-builder-live.jpg)
*Editing a show live during a song: lighting, mood and camera cuts on the timeline.*

## Install

1. Install the [Backstage Pass Mod Manager](https://github.com/Codewow/backstage-pass-mod-manager/releases/latest)
   and the [Backstage Pass song loader](https://github.com/Codewow/backstage-pass/releases).
2. Drop the mod zip (`backstagepass.venuebuilder-<version>.zip`), still zipped, into the game's `Mods` folder.
3. Start the game. Press **F9**, or choose **Backstage → Venue Builder** on the Home Screen.

## Two modes

**Menu mode** (F9 or the Backstage menu while no custom song is playing):
- A song picker lists the loader's custom songs. Search by artist / title (every word must match).
  `[venue file]` marks songs that already have `backstage_venue.json`, `[chart venue]` songs whose chart has venue
  cues (a MIDI `VENUE` track or `.chart` lighting events), `[draft]` songs with unsaved edits in this game session.
- Pick a song to edit its show: the timeline, picker, Quick fill, undo/redo, sections, Reload and Save all work as in
  a song. There is no venue and no audio in the menus, so live preview, the venue's camera list, "Rescan venue" and
  "Import game's show" are unavailable ("live preview: start the song"). The lighting picker lists every palette
  recorded in `BepInEx/probe/venue_vocab.json` (marked `*`), since the venue is not known yet.
- The cursor moves freely: click or drag the ruler, Left/Right (Shift = 1 s), Home / End.
- Song length comes from the audio stems (Ogg/Opus), else the chart's last event (+2 s), else `song.ini`
  `song_length`, else 3:00 (shown in the header when it is not the audio length).
- **Change song** returns to the picker; with unsaved edits it asks Save / Discard / Cancel.
- While the overlay is open, the game's menus ignore keyboard/controller input and mouse clicks
  (`BlockGameMouse` setting).

**Song mode** (F9 during a custom song): the same editor against the running song, paused while open
(`PauseOnOpen`), with live preview of your edits through the venue's lights, cameras and effects.

Edits are kept per song for the whole game session: a draft started in the menus is still there when you play that
song and open F9, and vice versa. If the overlay is open in menu mode and a custom song starts, it switches to song
mode for that song; when the song ends with the overlay open, it returns to menu mode on the same song.

## Settings

`BepInEx/config/local.backstagepass.venuebuilder.cfg`:
- `Hotkey` (F9), `PauseOnOpen`, `KeepAnimatingWhilePaused`, `BlockGameMouse`.
- `LivePreview`, `LivePreviewWhenHidden`.
- `Scale`, `PanelHeight`.

Press **H** or **F1** in the builder for the shortcut list.

## Known limitations

- The timeline ignores a song's `song.ini` `delay`, so on songs that set one, the ruler can be off by that delay
  compared with what you hear.

## Build

Requires the .NET 8 SDK and the game with BepInEx installed and started once (so `BepInEx/interop` exists), plus the
song loader built next to this repo (`..\BackstagePass`, or pass `-p:LoaderDll=...`).

1. Copy `local.props.example` to `local.props` and set `GameDir` (`local.props` is not committed).
2. `dotnet build src -c Release`
3. Offline tests (no game needed): `dotnet run --project tests/VenueDocTests`.

The file format is described in the song loader's `docs/venue-sidecar.md`.
