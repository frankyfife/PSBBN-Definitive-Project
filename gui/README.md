# PSBBN Manager (Windows)

A Windows front end for the PSBBN Definitive Project. It replaces the text menus for the
everyday jobs: setting up a drive, adding games by drag and drop, and seeing what is installed.

*Deutsche Kurzfassung weiter unten.*

![Main window](docs/main.png)

## What it does

- **Game library** – every PS2 and PS1 game on the drive with cover, title ID, region, size,
  all downloaded artwork and the game's configuration. Search and filter by system.
- **Add games by drag and drop** – drop ISO/ZSO files (PS2), BIN/CUE files (PS1) or whole
  folders on the window. The app reads the disc to tell PS1 from PS2 and CD from DVD, puts
  each game in the right place, converts PS2 CD games from BIN/CUE to ISO, and shows progress.
- **Apply changes** – one button runs the game installer in the background: artwork and game
  data are downloaded and the games are added to the PSBBN Game Collection / HOSDMenu.
  Choose OPL or Neutrino, widescreen patches, virtual memory cards, the PS1 HDTV fix and
  RetroAchievements in the same dialog.
- **Show or hide single games** in the PSBBN menu (hidden games stay playable from RiptOPL),
  and **delete** games together with their artwork and configuration.
- **Set up a drive** – a guided dialog: PSBBN with HOSDMenu or HOSDMenu only, pick the disk,
  set the sizes for music, movies/photos and the APA reserve, confirm by typing a word.
- **Update the PSBBN system** on the drive.
- **Offline view** – the library, covers included, is remembered on the PC, so you can still
  browse it while the drive sits in the PS2.
- **Music, movies and photos** – drop folders or single files on the three fields of the
  media dialog; they are converted for the PS2 and added to the PSBBN channels. Your own files
  are not changed. The music collection on the drive can be erased from the same dialog.
- **Settings and extras** (*More → Settings and extras*) – swap the ✕ and ○ buttons, change
  the screen size and the language of the PS2 interface, clear the artwork cache, install
  PS2 Linux. The original text menu is still one click away from that dialog.

The window is German on a German Windows and English otherwise.

## How it works

The installer scripts need Linux tools for the PS2's APA/PFS partitions, so the app drives the
same scripts inside WSL that the PowerShell launcher uses. Windows itself can only see the
exFAT games partition (label `OPL`); the app reads and writes that part directly.

- The window runs **without** administrator rights (otherwise drag and drop from Explorer
  would not work).
- For a job that needs the whole disk, the app starts itself a second time with administrator
  rights (one Windows permission prompt). That helper checks that the disk is still the one
  you picked (number, model, serial, exact size) and that it is not a Windows disk, takes it
  offline, attaches it to WSL (`wsl --mount --bare`), runs the scripts and always hands the
  disk back to Windows at the end.
- The scripts run in a headless mode added by this fork: `PSBBN_HEADLESS=1`,
  `PSBBN_ACTION=install|hosdmenu|update|games|media|extras`, answers to the usual questions
  as `PSBBN_ANSWER_<KEY>` variables, and progress as `@@PSBBN:…` lines. `PSBBN_MEDIA`
  (`music,movie,photo,init_music`) and `PSBBN_EXTRAS` (`buttons,screen,language,cache,linux`)
  pick the tasks of the last two actions, `PSBBN_DEVICE` pins the disk. See
  `scripts/helper/headless.sh`. Without these variables the scripts behave exactly as before.
- The scripts are cloned inside the WSL distribution `PSBBN` to
  `/opt/psbbn-gui/PSBBN-Definitive-Project` on first use.
- The game installer writes what it set up to `psbbn-gui/` on the games partition; the app
  writes `psbbn-gui/hidden.list` there (which games to keep out of the menu).

Safety rules of the setup dialog: the disk Windows runs from can never be selected; built-in
disks (NVMe, SATA) are locked until you explicitly allow them; erasing needs a typed word.

## Requirements

- Windows 10 22H2 / Windows 11 with WSL 2 (`wsl --install --no-distribution`, then restart).
  The Debian distribution named `PSBBN` is created on first use if it does not exist.
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
- Internet access for artwork and game data.

## Build

```powershell
cd gui
.\build.ps1          # result: gui\dist\PSBBN-Manager.exe
```

## Network access – what is and is not possible

Reading or writing the drive over the network while it is inside the PS2 is **not** possible
with this project today: PSBBN runs no file server for the internal drive, and the entries of
the Game Collection are small launcher partitions that only the installer scripts can create
with the drive attached to a PC. What the app offers instead is the offline view described
above. Loading games from a PC share (SMB/UDPBD) is something RiptOPL can do on its own, but
those games do not appear in the PSBBN menu.

## Status

Tested on Windows 11 with WSL 2.6, on a virtual disk and on a real 1 TB SSD over USB: headless
install (PSBBN and HOSDMenu only), system update, game installation (PS2 CD/DVD, PS1),
hide/show, music/movie/photo transfer, button layout, screen size, language, cache and the
PS2 Linux installation, the app's background jobs, and the first-run setup of a fresh WSL
distribution.

Not tested yet: the results on a real console for media, extras and PS2 Linux.

This fork also fixes a fault of the PS2 Linux installer: when APA has to split the new Linux
partitions into several pieces, the file system PFS Shell creates is larger than the partition
and cannot be mounted ("Failed to mount __linux.3 partition"). `scripts/Extras.sh` now detects
that case and creates the file system again in the size that fits.

---

## Deutsch (Kurzfassung)

PSBBN Manager ist eine Windows-Oberfläche für das PSBBN Definitive Project.

- **Spiele hinzufügen:** ISO/ZSO (PS2) oder BIN/CUE (PS1) aus dem Explorer ins Fenster ziehen.
  Die App erkennt System und Medium selbst und kopiert an die richtige Stelle.
- **Änderungen übernehmen:** lädt Cover und Spieledaten und trägt die Spiele ins PSBBN-Menü
  ein. Windows fragt dabei einmal nach Administratorrechten.
- **Bibliothek:** zeigt alle Spiele mit Cover, ID, Größe, Artwork und Konfiguration; einzelne
  Spiele lassen sich im PSBBN-Menü ein- und ausblenden oder löschen.
- **Musik, Filme, Fotos:** Ordner oder Dateien auf die drei Felder ziehen; sie werden für
  die PS2 umgewandelt und erscheinen in den PSBBN-Kanälen. Die Originale bleiben unverändert.
- **Einstellungen und Extras:** ✕/○ tauschen, Bildformat, Sprache der PS2-Oberfläche,
  Cover-Cache leeren, PS2 Linux installieren (*Mehr → Einstellungen und Extras*).
- **Festplatte einrichten:** geführter Dialog mit Laufwerksauswahl und Speicheraufteilung.
  Das Windows-Laufwerk ist immer gesperrt, eingebaute Laufwerke standardmäßig auch.
- **Ohne Festplatte:** Die Bibliothek bleibt als gespeicherter Stand sichtbar, solange die
  Festplatte in der PS2 steckt.
- **Netzwerk:** Zugriff auf die Festplatte in der laufenden PS2 ist mit PSBBN derzeit nicht
  möglich (kein Dateiserver, Menüeinträge kann nur der Installer am PC anlegen).
