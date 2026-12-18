# Supermarket Together: Binary and Architecture Analysis

Everything here comes from static analysis only. Nothing was run, patched or modified.

## 1. The EXE is only a launcher

`Supermarket Together.exe` (652 KB, x64 PE32+, SHA-256 `7cfc69b4…e68b`)

| Import DLL | Functions |
|---|---|
| `UnityPlayer.dll` | **`UnityMain2`**, the only engine entry point |
| `KERNEL32.dll` | 71 CRT/startup functions (heap, TLS/FLS, SEH unwinding, `GetCommandLineW`, `LoadLibraryExW`/`GetProcAddress`, `IsDebuggerPresent` from the CRT security cookie, `QueryPerformanceCounter`) |

- Hardening: ASLR + high-entropy VA + NX are on. The CFG instrumented flag is set, but `GUARD_CF` is off in DllCharacteristics. There is **no Authenticode signature**, and a debug directory is present.
- This is Unity's stock `WinMain` stub. It just calls `UnityMain2(hInstance, …, cmdline, nShow)`. All real logic is in `UnityPlayer.dll` (30.8 MB, the native engine) and the managed assemblies.

## 2. Runtime stack

```
Supermarket Together.exe ──► UnityPlayer.dll (native engine, D3D11/D3D12 via D3D12Core.dll)
                                 │
                                 ├─► MonoBleedingEdge/mono-2.0-bdwgc.dll  (Mono JIT, scripting backend = Mono, NOT IL2CPP)
                                 │       └─► Managed/*.dll  (C# / .NET Standard 2.1 assemblies)
                                 │             ├─ Assembly-CSharp.dll           ← game code (4.3 MB)
                                 │             └─ Assembly-CSharp-firstpass.dll ← Plugins-folder scripts (Easy Save 3, Bad Word Filter)
                                 └─► Plugins/x86_64/*.dll (native plugins, loaded via P/Invoke)
```

Because it uses **Mono**, the game code is ordinary IL with full type, method and field names. Tools like dnSpy or ILSpy decompile it almost back to the original source. No obfuscation was found.

`boot.config`: `gfx-threading-mode=6` (graphics jobs, split render thread), `gfx-enable-gfx-jobs=1`.

## 3. Modules and middleware

### Native plugins (`Supermarket Together_Data/Plugins/x86_64`)
| DLL | Purpose |
|---|---|
| `steam_api64.dll` | Steamworks (lobbies, P2P, achievements, stats) |
| `opus.dll`, `AudioPluginDissonance.dll` | Voice-chat codec and DSP for Dissonance VoIP |
| `onnxruntime.dll`, `piper_phonemize.dll`, `espeak-ng.dll`, `sgs.dll`, `tbb.dll` | **Local neural text-to-speech** (Piper voice models via ONNX, used for in-store PA announcements; `StreamingAssets/SGS` holds the `.onnx` voices) |
| `VuplexWebViewWindows.dll` + `VuplexWebViewChromium/` | **Embedded Chromium browser** (an in-game web/computer screen) |
| `libwebp*.dll`, `libsharpyuv.dll` | WebP image decoding (for the webview) |
| `Rewired_DirectInput.dll`, `Rewired_WindowsGamingInput.dll` | Gamepad input |
| `UmodelerInstantMeshesDLL.dll` | UModeler X mesh remeshing (editor-time leftover) |
| `lib_burst_generated.dll` | Burst-compiled jobs |

### Managed libraries (`Managed/`)
| Category | Assemblies |
|---|---|
| **Networking** | `Mirror.dll` (+Components/Transports/Authenticators), `FizzySteamworks.dll` (Mirror transport over Steam P2P), `kcp2k`, `Telepathy`, `SimpleWebTransport` |
| **Steam** | `com.rlabrecque.steamworks.net.dll` (Steamworks.NET) |
| **Voice** | `DissonanceVoip.dll` + Mirror integration (`Dissonance.Integrations.MirrorIgnorance`) |
| **Visual scripting** | `PlayMaker.dll` (about 1,400 PlayMaker actions compiled into Assembly-CSharp), Unity VisualScripting |
| **Input** | `Rewired_Core`, `Rewired_Windows`, Unity InputSystem |
| **Rendering** | URP (`Unity.RenderPipelines.Universal.*`), Cinemachine, `Enviro3.Runtime` (sky/weather), HighlightPlus (outline highlighting), CFXR (particles), MeshBaker/MeshCombiner |
| **Save** | Easy Save 3 (`ES3*` in firstpass), `MessagePackDLL`, `Newtonsoft.Json` |
| **Misc** | `SpeechGenerationSystem.dll` (TTS wrapper), `BouncyCastle.Cryptography`, `ConditionalExpression`, Crosstales **Bad Word Filter** (lobby/store-name profanity filter), Michsky MUIP (UI kit), Wing.uPainter (painting), `CromulentBisgetti.ContainerPacking` (3D bin packing for boxes and orders) |

### P/Invoke surface in Assembly-CSharp
71 `DllImport`s, **all of them to `VuplexWebViewWindows`** (`WebView_new`, `WebView_loadUrl`, `WebView_executeJavaScript`, `WebView_setCookie`, …). The other native plugins are reached through their own wrapper assemblies (Steamworks.NET, Dissonance, SGS).

## 4. Game code architecture (`Assembly-CSharp.dll`)

- 3,244 types, 18,855 methods. Most of them are third-party code compiled in (PlayMaker 1,384, Rewired-PlayMaker 424, MUIP 122, Vuplex 107…).
- **About 305 types in the global namespace are the actual game.** Nearly every system class is a **`Mirror.NetworkBehaviour`**, so the whole game is written as host-authoritative co-op multiplayer, and single-player is just a local host.

### Networking pattern
Clients never change state directly. Every action follows this pattern:

```
client UI ─► [Command] CmdXxx(...)  ─► host validates/applies ─► [ClientRpc] RpcXxx(...) ─► all clients update visuals
                                                                └─ or [SyncVar] hook (e.g. UpdateUIFunds(old,new))
```
`Mirror.GeneratedNetworkCode.InitReadWriters()` is the weaver-generated serializer registry.

Session flow: `SteamManager` (initializes Steam) → `SteamLobby` (`HostLobby(gameMode, difficulty, layoutFactor, day)`, `OnLobbyCreated`, `OnJoinRequest`, `EncodeLobbyID`) → `CustomNetworkManager : Mirror.NetworkManager` (`OnServerAddPlayer`, `LocalHost`/`LocalJoin`) → FizzySteamworks P2P transport.

### Core manager classes (by size)
| Class | Methods | Role |
|---|---|---|
| **`NPC_Manager`** | 181 | The AI brain for every NPC: customers, employees (cashier, restocker, security, cleaner, manufacturer), thieves, bystanders |
| **`GameData`** | 121 | Global state and day loop: funds, franchise XP and level, day/time, weather, inflation, trash, breakage, autosave, end-of-day report |
| `OrderPackaging` | 112 | Online-order packing station |
| `Data_Container` | 104 | Shelves and storage racks (product slots, rows) |
| `PlayerNetwork` | 100 | Local player: equipment, boxes, pricing gun, poses, pushing |
| `NPC_Info` | 87 | Per-NPC state component |
| `NetworkSpawner` | 81 | Spawns and moves objects for everyone (boxes, furniture, decorations, store name and color) |
| `DebtManager` | 79 | Invoices, rent, electricity, loans, consequences, debt collectors |
| `ManufacturingProduction` / `…Container` / `…Desk` / `…Research` | 78/42/32/24 | Manufacturing and recipe system |
| `MiniTransportRework` / `MiniTransportBehaviour` | 78/57 | Drivable mini vehicle (it even fires salt projectiles: `MiniTransportSaltProjectile`) |
| `UpgradesManager` | 65 | Store and storage expansions |
| `AchievementsManager` | 51 | Steam achievements and stats (`SteamUserStats.SetAchievement/SetStat/StoreStats`) |
| `AnnouncementsDesk` | 51 | Scheduled PA announcements read out by local TTS |
| `DrawTheWordManager` | 47 | Pictionary-style minigame |
| `ProductListing` | 46 | Prices, product tiers, sales and discounts |
| `PlayerPermissions` | 43 | Host moderation (short, terse method names, see §5) |
| `Builder_Main` / `Builder_Decoration` / `Builder_Paintables` | 34/9/11 | Build mode |
| Seasonal: `HalloweenGhost`, `Seasonal_Alien`, `EasterBehaviour`, `MisterGift`, `MisterGrusch`, `PumpkinTargetTracker`, `GachaponCapsule` | | Holiday events |

## 5. Interesting functions

### The two giant AI state machines
- **`NPC_Manager.EmployeeNPCControl(employeeIndex)`**: **13,931 bytes of IL**, the largest method in the game. It is one switch-based state machine for every employee job. Helpers include:
  - `ReturnWeightedRestockerTask`, `ReturnWeightedManufacturerTask`: weighted random task choice using player-set priorities (`CmdChangeEmployeePriority`, `CmdLoadPrioritiesLayout`)
  - `GetFreeStorageContainer` / `GetFreeStorageRow` / `EmployeeMergeBoxContents`: storage logistics
  - `GetThiefTarget`, `RetrieveCorrectPatrolPoint`, `IsFirstSecurityEmployee`: security guard AI
  - `CashierGetAvailableCheckout`, `GetClosestCardboardBaler`, `GetFurnitureToFix`
- **`NPC_Manager.CustomerNPCControl(NPCIndex)`**: 4,111 bytes. Customer shopping loop:
  - `GenerateCompensatedList(NPCID)` builds the shopping list from unlocked products (with `RandomListFallback`, `ExtraProductsOnSaleToAdd`, `AddExtraProductsFromSeason`, `AddExtraProductsFromReverseVending`)
  - `WhichShelfHasItem` → `CheckForAFreeCheckout` / `GetAvailableSelfCheckout` → `GetCheckoutQueueNumber`
  - `ConvertBystanderToCustomer`: street walkers can turn into shoppers
- `PlayerNetwork.Update()` is 4,792 bytes and holds all player input and interaction handling.

### Economy and day loop (`GameData`)
- `CmdAlterFunds(fundsToAdd)` → `RpcAlterFunds`. All money changes go through here, and they also grant franchise XP. `CmdAlterFundsWithoutExperience` is the variant that skips XP.
- `CalculateFranchiseLevel(oldExp, newExp)`, `CmdAcquireFranchise`
- `ServerCalculateNewInflation()` → `RpcUpdateInflationOnClient`: per-product price inflation
- `CalculateTodaysWeather()` → `CalculateTemperatureComfort()`: weather affects customer comfort
- `BreakingManager()` (789 bytes): random furniture breakdowns. `TrashManager()`/`SpawnTrash()` handle litter.
- `RpcEndDay(dCustomers, dBenefits, tRobbed, mLostBecauseRobbing, nFoundProducts, tExpensiveProducts, lCost, rCost, emploCost, mSpentOnProducts, oCosts, complaintsAboutFilth, tFranchiseExperience)`. The signature lists every field of the end-of-day report.
- `AddExpensiveList` / `AddNotFoundList` record customer complaints ("too expensive" / "not found").

### Debt system (`DebtManager`)
`GenerateNewDayInvoices`, `RetrieveRentCost`, `RetrieveTotalElectricCost`, `CalculateAmountToReturn(amount, duration)`, `CmdRequestLoan`, `NewDayConsequencesCheck` → `CreateConsequence(invoiceType)` (for example `ElectricSet(false)`, which cuts the power), and `DebtAgentsSummon()` / `DebtAgentsRetreat()`. `DebtCollector` NPCs can shove players (`PushPlayerFromDebtCollector`).

### Moderation (`PlayerPermissions`)
The method names are short: `PPlayer`, `MPPlayer`, `CPPlayer`, `RPlayer`, `SPlayer`, `TPlayer`, `JPlayer(times)`, `KPlayer()`, `RemoveAllP()`, plus `RequestGP/MP/CP/RP/SP/TP`. These are host-granted per-player permissions (building, money, checkout, restock, and so on), with `KPlayer` most likely being kick. The names look shortened on purpose, but no real obfuscator was used.

### Save system (`SaveBehaviour` + `GameData.Autosave`)
- Uses **Easy Save 3** (`ES3.Save/Load/CacheFile/StoreCachedFile`). Files go under Unity's `persistentDataPath`:
  - `/StoreFile<N>.es3` (main save), `/Autosaves/`, `/OldBackups/StoreFile…`
  - `/Settings/GameOptions.es3`, `/clayouts.es3` (employee priority layouts), `/buffervalues1.es3`, `/z_altbuffervalues1.es3`, `/NncmtsData.es3`
- `SavePersistentValues()` / `LoadPersistentValues()` split into `LoadUpgradesValues`, `LoadProductValues(pricing, inflation, tiers)`, `LoadEmployeesDataValues`, `LoadDemolishableValues`, `LoadInvoicesValues`, `LoadManufacturingValues`, …
- Autosave runs in 7 logged steps ("Autosave saving step N done. Successful saving should be 7 steps"), with a daily backup (`DoDaySaveBackup`).

### Other notable pieces
- **Local neural TTS**: `UnityText2Speech.USgs.ReceiveTextToSpeech(text)` → `SpeechGenerationSystem.SgsApi.Init/GenerateSpeech/PcmData` → Piper ONNX model run on-device. `AnnouncementsDesk.RpcPlayAnnouncement(langIndex, text)` runs it on every client, so nothing is sent to a cloud service.
- **Embedded browser**: `WebHelper.GoToMainURL/GoToCustomURL` drives a Vuplex Chromium webview (strings reference google.com, youtube.com/watch, pinterest.com). This is probably used for picture frames (`PictureFrameBehaviour`, `UnityWebRequestTexture`) and an in-game PC.
- **Voice chat**: Dissonance VoIP over Mirror, using the Opus codec.
- `CromulentBisgetti.ContainerPacking.EB_AFIT.PackLayer` (4,272 bytes) is a 3D bin-packing algorithm used to fit products into order boxes.
- Leftover developer and test code: `ServerAuthorityExamplePlayerController`, `SmoothSyncMirrorExamplePlayerController`, `ContainerTesting`, `Z_FPS_Display`, `rawimagetest`, the Mirror examples DLL, and the Vuplex/TMPro/Rewired demos.

## 6. The money function

The money is `GameData.gameFunds` (a `float` `[SyncVar]`). Only 4 places write it, all through `set_NetworkgameFunds` (token `0x060005EF`).

| Method | Token | File offset | Notes |
|---|---|---|---|
| `CmdAlterFunds(float)` → `UserCode_CmdAlterFunds__Single` | `0x060005AE` / `0x06000600` | `0x25DA4` / `0x27D74` | Main entry point. Adds franchise XP when the amount is above 0 |
| `CmdAlterFundsWithoutExperience(float)` → `UserCode_…` | `0x06000602` | `0x27E98` | Refunds from deleting builds |
| `AlterFundsFromEmployee(float)` (server only, not a Command) | `0x060005B0` | `0x25E1C` | Loans, invoices, upgrades, demolition |
| `RpcAlterFunds(float)` → `UserCode_RpcAlterFunds__Single` | `0x06000604` | `0x27F08` | Visual only: "Kaching" sound and the +$/-$ popup |
| `SaveBehaviour.LoadPersistentValues` | | | Sets funds from the save file |

Reconstructed `UserCode_CmdAlterFunds`:
```csharp
float v = Mathf.Clamp(gameFunds + fundsToAdd, 0f, 2.14e9f);
NetworkgameFunds = Mathf.Round(v * 100f) / 100f;          // 2-decimal cents
if (fundsToAdd > 0f) {
    float k = Mathf.Clamp(0.5f - gameFranchiseLevel * 0.004f, 0.05f, 1f);
    NetworkgameFranchiseExperience = gameFranchiseExperience + (int)(fundsToAdd * k);
    todaysFranchiseExperience += (int)(fundsToAdd * k);
    dayBenefits += (int)fundsToAdd;
} else otherCosts += fundsToAdd;
RpcAlterFunds(fundsToAdd);
// then loop: award +1 franchise point per level crossed (level n needs sum(i*100))
```
Income comes in from `Data_Container.AuxReceivePayment` (checkout), `NPC_Info.CustomerSelfCheckout` and the employee cashier inside `NPC_Manager.EmployeeNPCControl`.

## 7. Every value in the game (money, points, XP, keys, tokens…)

The full list (315 fields with type, flags and default) is in `game_values.tsv`. **[SyncVar]** means the host owns the value and it is synced to every client.

### Store-wide (`GameData`, saved in `StoreFile*.es3`)
| Value | Field | Type | Save key |
|---|---|---|---|
| Money | `GameData.gameFunds` [SyncVar] | float, clamped 0–2.14B | `Funds` |
| Franchise XP | `GameData.gameFranchiseExperience` [SyncVar] | int | `FranchiseExperience` |
| Franchise points (skill points) | `GameData.gameFranchisePoints` [SyncVar] | int | `FranchisePoints` |
| Franchise level | `GameData.gameFranchiseLevel`, `lastAwardedFranchiseLevel` | int | derived from XP |
| Today's XP | `GameData.todaysFranchiseExperience` | int | `autosaveTodayFranchiseExperience` |
| Day / time | `GameData.gameDay`, `timeOfDay` [SyncVar] | int / float | `Day`, `autosaveTimeOfDay` |
| Daily accounting | `dayBenefits`, `otherCosts`, `rentCost`, `lightCost`, `employeesCost`, `moneySpentOnProducts`, `moneyLostBecauseRobbing` | float | `autosave*` keys |
| Weather / temperature | `weatherIndex`, `todayTemperatureData` [SyncVar], `currentTemperature` | | |
| Difficulty | — | | `Difficulty` |

### Economy and products
| Value | Field |
|---|---|
| Player prices | `ProductListing.productPlayerPricing` float[] [SyncVar] → save `ProductPlayerPricing` |
| Inflation per tier | `ProductListing.tierInflation` float[] [SyncVar] → `TierInflation` |
| Unlocked product tiers | `ProductListing.unlockedProductTiers` bool[] [SyncVar] → `UnlockedProductTiers` |
| Base price, box size, tier | `ProductListing/ProductData.basePricePerUnit`, `maxItemsPerBox`, `productTier` |
| Sales and discounts | `ProductListing.assembledSalesList` [SyncVar], `SalesDevice.currentDiscount` |
| Skill-tree costs | `InteractableData.franchisePointsCost`, `previousSkillRequirements`, `thisSkillIndex` |
| Build costs | `BuildableInfo.cost`/`energyCost`/`employeeHappiness`, `Data_Container.cost`, `PaintableData.price`, `HedgesPaintables.hedgePrice`, `DemolitionHammer.DemolitionCosts[]` |
| Expansions | `UpgradesManager.spacePrice`, `storagePrice`, `storeSpaceUpgrades[]`/`storageSpaceUpgrades[]`/`addonsBought[]`/`extraUpgrades[]` [SyncVar] → `SpaceBought`, `StorageBought`, `AddonsBought`, `ExtraUpgrades`; `SpaceAcquisitionBoard.departmentsCosts[]` |
| Loans / debts | `DebtManager.loanAmount`, `loanPaymentPerDay`, `currentInvoicesData[]`, `consequencesValues[]` [SyncVar] |
| Multi-store funds | `LogisticsStoreContainer.funds`, `LogisticsDesk.fundsToTransferVar` (reads `Funds` from your *other* save files) |
| Customer cash | `NPC_Info.customerOrderFinalPrice`, `carryingProductsPrice`, `NPC_Manager.extraCheckoutMoney` |

### Employees (`NPC_Info`, per employee, saved inside `hiredEmployeesData` strings)
`salary`; XP and level for **7 skills**: `cashierExperience/Level`, `restockerExperience/Level`, `storageExperience/Level`, `securityExperience/Level`, `technicianExperience/Level`, `orderingExperience/Level`, `manufacturingExperience/Level`. Also `NPC_Manager.currentHappinessLevel`, `rerollTimes` [SyncVar], `numberOfHiredEmployees` [SyncVar], `maxEmployees`.

### Account-wide progress (NOT in the store save)
Stored in **`/buffervalues1.es3`**, which **is encrypted with an ES3 password** that's hard-coded in `NewBufferSystem.AdaptNewBufferValue` (token `0x06000AF7`). A mirror copy is kept in `/z_altbuffervalues1.es3`.
| Save key | Field | Meaning |
|---|---|---|
| `bValues` | `AchievementsManager.bufferValues` int[] | Achievement progress counters (some reset daily via `indexesToResetDaily`) |
| `tValues` | `AchievementsManager.evtsTkns` int[] | **Event tokens** from seasonal events (`HalloweenGhost.chosenToken`, `MisterGift.whichTokenIndex`, `MisterGrusch.tokensArray`, `Seasonal_Alien.tokenRewardOBJs`) |
| `unlValues` | `AchievementsManager.unlockedArray` bool[] | Unlocked cosmetics (gachapon: `unlockablesChanceArray`, `GachaponCapsule.unlockableIndex`) |
Also: `maxMoneyAmount`, and flags `hiddenCatFound`, `enigmaCube`, `madeASuperRecipe`, `repairedADevice`, `grabbedAnExtinguisher`, `hasBeenHitbyADebtCollector`. Steam achievements are set from these through `SteamUserStats.SetAchievement`.

### Statistics (`StatisticsManager`, save keys `stat*`)
`productsSold`, `revenuePerProductSold`, `productsAcquired`, `costPerProductAcquired`, `salesMade`, `onlineOrdersMade`, `moneyMadeByOnlineOrders`, `paidInvoices`, `repairedDevices`, `totalTrashCollected`, `totalBoxesRecycled`, `totalBalesRecycled`, `stolenProductsCollectedFromFloor`, `caughtThievesWhenAnalyzing`, `bystandersConvertedIntoCustomers`, `timesRobbed`, …

### Player (local options, `Settings/GameOptions.es3`)
`PlayerNetwork.characterID`, `hatID`, `equippedItem` [SyncVar], broom skin (`PlayerSyncCharacter.broomSkin`), saved as `localizationhash1/2/3` (names chosen to hide what they store). `PlayerObjectController.PlayerSteamID`, `PlayerName`.

### "Keys"
- No license or product keys exist. Ownership is checked by Steam (`steam_appid.txt` + SteamAPI).
- The only secret is the ES3 encryption password for the buffer file above.
- "key" fields in code are input/timing related (`OrderingTray.keyWaitingTime`) or Rewired controller-mapping PlayerPrefs.

## 8. Where to go next
- Open `Assembly-CSharp.dll` in **dnSpy** or **ILSpy** to read the full C# source of any method above (start with `NPC_Manager`, `GameData`, `SaveBehaviour`).
- For mods, the usual route for a Mono Unity game is **BepInEx 5 + HarmonyX** patching these methods. Since the game is host-authoritative, logic changes only take effect when you are the host.
