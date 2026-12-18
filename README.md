# Supermarket Together Trainer

Little quick trainer I made for **Supermarket Together**. Run it while the game is open and you get an
in-game menu with tabs for money, tokens, employees, customers, time, and more.

Press **F8** in game to open or hide the menu.

> **Note:** this is an unofficial fan mod. It is not made by or affiliated with the game's developers.
> Use it in your own games or with friends who agree to it. Back up your saves before trying it.

---

## Features

| Tab | What you can do |
|---|---|
| **Money** | Add money (+1K / +10K / +100K / +1M) or set an exact amount. Add franchise XP and franchise points. |
| **Player** | Walk/run speed x1–x10, jump height x1–x10, fly / noclip (**F9**) with adjustable fly speed. |
| **Employees** | Employee walk speed and work speed, cashier income multiplier, max employees, rerolls, prevent strikes. **Hire a "superman" employee** (level 100 in every job, works for free), max out the whole team, make everyone work for free, give today's applicants top skills, and a roster with per-employee Max / Free / Fire buttons. |
| **Customers** | Override how many customers can be in the store (1–80) and how many items each one buys (1–40). Self-checkout speed. |
| **Store** | **One-click shelf filling** (click a shelf once and the whole box goes in), **auto-clean sledgehammer debris**, keep shelves full, clean all trash, repair all broken furniture, unlock all product licenses, unlock all perks. |
| **Time** | Freeze time, day speed x0.25–x10, jump to 08:00 / 12:00 / 18:00 / 22:00, open the store, end the day. |
| **Tokens** | Add or remove each event token (Star, Moon, Alien, Candy, Snow, Egg, Sour candy) and unlock all gachapon cosmetics. |
| **Misc** | Session info, hotkeys, open the log folder, unload the helper. |

### Host vs. client
Most store features (money, employees, customers, store, time) change shared store data, so they only
work when **you are hosting**. They sync to every player. Player movement, one-click shelf filling,
debris cleanup, tokens and cosmetics work as a client too.

### Things to know
- **Permanent changes:** unlocking licenses, perks and cosmetics, and changing tokens, is saved and can't be undone.
- **Steam achievements:** changing tokens or cosmetics runs the game's own achievement check, which can unlock them.
- **Other players can see it:** they will see you move fast or fly.
- **Frame rate:** very high customer limits can lower it.
- **Stamina:** there is no stamina system in this game. Sprinting is already unlimited.

---

## Download and use

1. Download `STInjector.exe` from the [Releases](../../releases) page.
2. Start Supermarket Together and load into a store (or the main menu).
3. Run `STInjector.exe`. It finds the game, loads the helper, and closes itself after 3 seconds.
4. Press **F8** in game.

Requirements: Windows 10/11 (64-bit), the game installed through Steam, and the
[.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (the plain ".NET Runtime", x64).

To load a fresh version of the helper, restart the game first. Injecting twice into the same game
session is ignored on purpose.

**Antivirus warning:** injectors work by writing code into another program's memory, which is also
something malware does, so some antivirus programs flag this tool. The full source is in this
repository if you want to check it or build it yourself.

---

## Building from source

Requirements:
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Supermarket Together installed. The mod is compiled against the game's own libraries, which are read
  from your install folder and are **not** included in this repository.

```powershell
powershell -ExecutionPolicy Bypass -File .\STInjector\build.ps1
```

If the game is not in the default Steam folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\STInjector\build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Supermarket Together"
```

The result is a single file, `STInjector\release\STInjector.exe`, with the mod built in.

---

## How it works

- The game is built with **Unity (Mono)**, so its game code is ordinary .NET.
- `STInjector.exe` finds the game process and starts a small thread inside it. That thread uses Mono's
  own API to attach to the runtime, load the helper DLL from memory, call
  `STHelper.Loader.Load()`, and then detach cleanly.
- The helper does all Unity work on the game's main thread and draws its window with Unity's IMGUI.
- Changes go through the game's own functions and networked values (Mirror `Network*` SyncVar setters
  and the server-side bodies of `Cmd*` commands). That way the game's UI, saving and multiplayer sync
  keep working normally.

### Logs
Both parts write a log to `%USERPROFILE%\AppData\LocalLow\DDTNL\Supermarket Together\`:
- `STInjector.log`: what the injector did.
- `STHelper.log`: what the helper did, including every action and any errors.

---

## Project layout

```
STInjector/
  build.ps1                 builds the mod, then the injector with the mod embedded
  Injector/
    Program.cs              process lookup, Mono injection, logging
    STInjector.csproj
  Mod/
    STHelper.cs             loader, logging, reflection helpers, window, theme, Money/Player/Tokens/Misc tabs
    STFeatures.cs           Employees (speed/work), Customers, Store, Time tabs
    STEmployees.cs          superman hire, max stats, free staff, roster, applicants
    STBuild.cs              one-click shelf filling, sledgehammer debris cleanup
SupermarketTogether.CT      Cheat Engine table (stable addresses through Mono)
Supermarket_Together_analysis.md   notes on the game's architecture and values
game_values.tsv             list of the game's value fields
```

---

## Disclaimer

Provided as is, for personal use. Supermarket Together and all of its assets belong to their
respective owners. This repository contains no game files.
