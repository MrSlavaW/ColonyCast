# RimConnect Fork

Reworked fork of [Better-Scenes/RimConnect-mod](https://github.com/Better-Scenes/RimConnect-mod) (GPL-3.0), targeting RimWorld 1.7 only. New `packageId`: `mrslavav.rimconnectfork` (can coexist with the original mod).

## Fork quickstart

Requirements: RimWorld 1.7, .NET 10 SDK.

```powershell
# Build the mod into the repo layout (1.7/Assemblies + About/Defs/Languages at root)
dotnet build Source\RimConnection\RimConnection.csproj -c Debug

# Deploy a copy into RimWorld/Mods/RimConnectFork
.\Deploy.ps1 -Configuration Debug

# Run the dev backend (implements the mod contract in-memory)
dotnet run --project Server\RimConnect.Server --urls http://localhost:18080
```

In the mod settings set **Server URL** to the backend address and the channel **Secret** (dev default: `dev-secret-change-me`, override with env `RIMCONNECT_MOD_SECRET`), then Connect. `POST /dev/enqueue` with header `X-Dev-Key: dev` injects a test command (`{actionHash, amount, boughtBy}`); `GET /dev/state` shows registered commands and queue.

Notes:
- Debug builds default to `http://localhost:8080/`; Release builds default to a placeholder URL — always set Server URL in mod settings for now.
- Upstream Workshop `PublishedFileId.txt` was removed; this fork needs its own Workshop item before publishing.

Roadmap: Twitch extension "ColonyCast" (panel/config/live front-end in `Extension/`, EBS JWT verification done; polls/loyalty/PubSub next), then Channel Points via EventSub, localization en/ru, public release. See `Extension/README.md` for local testing on your own channel.

---

# RimConnect mod for RimWorld (upstream)

This repository is the Mod portion of RimConnect. It contains the code that handles events and what is available for streamers to use in their game. If you want to know more about how it works as a streamer or viewer, you can check out the attached wiki articles [over here](https://github.com/Better-Scenes/RimConnect-mod/wiki)

# Contributing

Read the following if you're interested in adding functionality to RimConnect. If you just want to use it as a streamer or viewer, check out the wiki [over here](https://github.com/Better-Scenes/RimConnect-mod/wiki)

## Setup

- Install Visual Studio (your choice which version, or other IDE if you know how to setup)
- Clone project
- Create a environment variable called `RIMWORLD_BASE_PATH` and give it a value of your RimWorld install path. i.e `D:\games\Steam\steamapps\common\RimWorld`
- Open the project from `source/RimConnection/RimConnection.sln`
- Build using VS by hitting `f6` or using `build -> build Solution`
- Start RimWorld normally
- Navigate to the Mods menu
- Enable the mod by ticking the red X (should become a green tick)

## Running

To run RimWorld quickly, there is a quicktest parameter you can pass to the executable from a command line or through steam launch options.

- run `./RimWorldWin64 -quicktest` from a console in your RimWorld folder, OR
- add `-quicktest` to steam launch options, instructions [here](https://support.steampowered.com/kb_article.php?ref=1040-JWMT-2947)

## Project structure and how things hook up

There are 3 major component that make RimConnect work. The server and extension are currently private repositories.

### Overview of classes

- Actions: These are the things that are actually run to make things happen in the game
- API: Functions and data classes that interact with the RimConnect server
- IncidentWorkers: New events that are custom made should go in here before being turned into an action


## Useful tools and links

- https://marketplace.visualstudio.com/items?itemName=pragmatrix.BuildOnSave
  - Build the project every time you save
- Original modding tutorial setup from RimWorld wiki
  - https://rimworldwiki.com/wiki/Modding_Tutorials/Setting_up_a_solution
