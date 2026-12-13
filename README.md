# MAIASAURA Manager

[![Build](../../actions/workflows/build.yml/badge.svg)](../../actions/workflows/build.yml)

[Français](README.fr.md)

A Windows app to manage the memory card of the MAIASAURA (MAÏA) audio player for children: songs, playlists, play order, and spoken intros that say what each folder contains, since the player has no screen.

> Unofficial project, not affiliated with or endorsed by MAIASAURA. The name is used only to say which player the app works with.

![Main window](docs/main.png)

## What it does

- **Songs:** add them with a button or by dropping files, then rename, reorder, listen, hide or remove them. MP3 files are copied as they are; M4A, AAC, WAV, FLAC and WMA are converted to MP3.
- **Playlists:** a playlist is a folder. Create one and copy songs into it.
- **Voice intros:** a first track that says what is in the folder, made with a Windows voice, your own recording or an audio file.
- **Try it like the player:** the four buttons of the player on screen, to check the result before saving.
- **English and French:** follows Windows, or choose with the language button.

![Simulated player](docs/player.png)

## Install

1. Download `MAIASAURA-Manager.exe` from the [latest release](../../releases/latest).
2. Run it. There is nothing to install.

Needs 64-bit Windows 10 (2004) or later. The exe is not signed, so Windows may show a "Windows protected your PC" message. `SHA256SUMS.txt` in the release lets you check the download.

## Use

1. Put the card in its USB adapter and plug it into the PC.
2. Make your changes.
3. Click **Save to card**, then **Eject**.

For intros in French, Windows needs a French voice: Settings > Time & language > Speech > Manage voices.

## How it treats your card

- The player follows the order in which entries were created on the card, not file names. Saving takes the entries out and puts them back in order, without rewriting the songs, then reads the card again to check.
- The first save copies the whole card to `Documents\MAIASAURA backups`. Anything you remove later is copied there too.
- If the card is unplugged during a save, the app finishes the job the next time it sees the card.
- A voice intro is a file named `000 - Voice intro.mp3`. A hidden song has the extension `.mp0`, which the player ignores.
- Nothing is sent over the network.

The card must be FAT32, as it is when sold.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```
dotnet test tests
dotnet publish src/App -c Release -o dist
```

See [CONTRIBUTING.md](CONTRIBUTING.md) to help, including with a translation.

## Licence

[MIT](LICENSE). The released exe also contains .NET and the Windows App SDK, under [their own licences](THIRD-PARTY-NOTICES.md).
