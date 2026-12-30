# Steam Games Manager

![Steam Games Manager](docs/images/banner.png)

Bring your Epic, GOG, Xbox, Ubisoft, EA, & Battle.net games into Steam as non-Steam shortcuts with proper cover art, banners, logos, and icons.

![Grid view](docs/images/librarygrid.png)

![List view](docs/images/librarylist.png)

## Features

- Adds one game or all of them at once, to every Steam account you pick
- Uses SteamGridDB art first if you add an API key, and lets you pick different art for a game
- Updating a shortcut keeps its play time, collections, launch options & your own artwork
- Battle.net shortcuts start the game directly
- Backs up `shortcuts.vdf` before every change

## Install

Download the setup from [Releases](https://github.com/xHybred/SteamGamesMananger/releases/latest). Windows 10 or 11, 64-bit. Steam has to be closed while you add games.

## Known issues

- Turn on **Keep me logged in** in Battle.net, or you'll have to sign in before the game starts.
- The Steam overlay won't show in a Battle.net game if Battle.net was already open.

## Building

Needs the .NET 10 SDK, plus Inno Setup 6 for the installer.

```console
dotnet build Sgm.slnx -c Release
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
```

There's also a command line version, `sgm`.

## Credits

[DLSS Swapper](https://github.com/beeradmoore/dlss-swapper) (GPL-3.0) for the Ubisoft, EA & Battle.net data formats. Battle.net launch codes from [Battlenet-Launcher](https://github.com/ShizCalev/Battlenet-Launcher), [SteamBattleNetLauncher](https://github.com/jayclassless/SteamBattleNetLauncher), [bnetlauncher](https://github.com/dafzor/bnetlauncher) & [Lutris](https://github.com/lutris/lutris).

## Socials & Donations

[Discord](https://discord.com/invite/dc74er8TJF) - [YouTube](https://www.youtube.com/c/Hybred) - [Twitter/X](https://x.com/TheHybred)

If it saves you time, you can help cover the hardware, tools and games used for testing:

<p align="center">
  <a href="https://www.patreon.com/c/Hybred"><img src="docs/images/donate-patreon.png" alt="Support on Patreon" height="52"></a>
  &nbsp;&nbsp;
  <a href="https://ko-fi.com/hybred"><img src="docs/images/donate-kofi.png" alt="Buy me a Ko-fi" height="52"></a>
</p>
